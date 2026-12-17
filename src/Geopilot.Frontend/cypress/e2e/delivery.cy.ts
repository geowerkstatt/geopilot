import type {
  BrowserAuthOptions,
  Delivery,
  DeliveryRequest,
  DeliverySummary,
  MandateSummary,
  ProblemDetails,
  ProcessingJobResponse,
  ProcessingSettingsResponse,
} from "@/api/generated";
import type { Interception, StaticResponse } from "cypress/types/net-stubbing";
import { loadWithoutAuth, loginAsNewUser, loginAsUploader } from "./helpers/appHelpers";
import { tickUntil } from "./helpers/clockHelpers";
import {
  addFile,
  deliverableMandate,
  fileNameExists,
  interceptInSequence,
  nonDeliverableMandate,
  processingJob,
  processingStep,
  resultStepCannotExpand,
  resultStepHasIcon,
  resultStepShowsMessage,
  runMockedProcessingJob,
  selectMandate,
  selectStep,
  startProcessing,
  stepHasError,
  stepIsActive,
  stepIsCompleted,
  stepIsLoading,
  stepIsSkipped,
  stepperStepHasIcon,
  stepperStepMissingIcon,
  stepperStepMissingMessage,
  stepperStepShowsMessage,
  uploadAndSelectMandate,
  uploadFile,
  waitForProcessingToFinish,
} from "./helpers/deliveryHelpers";
import { hasError, setChipInput, setDate, setInput, setSelect, toggleCheckbox } from "./helpers/formHelpers";

describe("Delivery tests", () => {
  it("can only upload supported file types", () => {
    // Limit the file types to a few extensions
    cy.intercept("GET", "/api/v2/processing", {
      statusCode: 200,
      body: {
        allowedFileExtensions: [".csv", ".gpkg", ".itf", ".xml", ".xtf", ".zip"],
      } satisfies ProcessingSettingsResponse,
    }).as("fileExtensions");

    loadWithoutAuth();
    cy.dataCy("files-step").should("exist");
    cy.dataCy("mandate-step").should("exist");
    cy.dataCy("processing-step").should("exist");
    cy.dataCy("delivery-step").should("not.exist");
    stepIsActive("files", true);

    cy.wait("@fileExtensions");

    addFile("deliveryFiles/picture-type.png", false);
    stepHasError("files", true, "The file type is not supported");

    const dropFileNamed = (fileName: string) =>
      cy
        .dataCy("file-dropzone")
        .selectFile({ contents: Cypress.Buffer.from("<TRANSFER/>"), fileName }, { action: "drag-drop" });

    dropFileNamed("v1..2.xtf");
    stepHasError("files", true, "The file name contains invalid characters");
    fileNameExists("v1..2.xtf", false);

    addFile("deliveryFiles/ilimodels_valid.xtf", true);
    stepHasError("files", false);

    dropFileNamed("a:b.xtf");
    stepHasError("files", true, "The file name contains invalid characters");
    fileNameExists("a:b.xtf", false);

    addFile(["deliveryFiles/ilimodels_invalid.xml", "deliveryFiles/ilimodels_not_conform.xml"], true);
    stepHasError("files", false);

    cy.dataCy("file-list-item").should("have.length", 3);

    uploadFile();

    stepIsActive("mandate");
  });

  // Runs the real pipeline: the uploaded file carries no XTF, so the validation fails its pre-condition
  it("shows processing error without log files", () => {
    loginAsUploader();
    addFile("deliveryFiles/ilimodels_not_conform.xml", true);
    uploadFile();
    selectMandate(1);
    startProcessing();
    waitForProcessingToFinish();

    // The stepper shows the condition message in the language the app runs in
    stepHasError(
      "processing",
      true,
      /Exactly one XTF file must be uploaded|Es muss genau eine XTF-Datei hochgeladen werden/,
    );
    resultStepHasIcon("validation", "error");
    cy.dataCy("errorLog.log-button").should("not.exist");
    cy.dataCy("xtfLog.xtf-button").should("not.exist");
    stepIsActive("processing");
    stepIsActive("delivery", false); // Should not be active if processing has errors
    cy.dataCy("continue-button").should("be.disabled");
  });

  // Runs the real pipeline: the valid XTF passes the validation and gets delivered
  it("can submit delivery", () => {
    let created: { id: number; authorization: string | string[] };
    cy.intercept("/api/v1/delivery/summary?mandateId=*").as("precursors");

    loginAsUploader();
    addFile("deliveryFiles/ilimodels_valid.xtf", true);
    stepIsActive("files");
    uploadFile();

    stepIsActive("mandate");
    selectMandate(1);
    startProcessing();
    stepIsActive("processing");
    waitForProcessingToFinish();

    // The validation ran, so both log files are offered for download
    resultStepHasIcon("validation", "success");
    cy.dataCy("errorLog.log-button").should("exist");
    cy.dataCy("xtfLog.xtf-button").should("exist");
    stepperStepHasIcon("processing", "success");
    stepperStepHasIcon("delivery", "enabled");

    cy.dataCy("continue-button").should("be.enabled").click();
    stepIsActive("delivery");

    cy.dataCy("delivery-files-empty").should("not.exist");

    // Wait for select values to be present on DOM
    cy.wait("@precursors");
    cy.wait(200);

    setSelect("precursorDeliveryId", 1);
    hasError("precursorDeliveryId", false);
    toggleCheckbox("partialDelivery");

    cy.intercept("POST", "/api/v1/delivery").as("createDelivery");
    cy.dataCy("createDelivery-button").should("be.enabled").click();

    // The entered metadata reaches the API as text.
    cy.wait<DeliveryRequest, Delivery>("@createDelivery").then(({ request, response }) => {
      const body = typeof request.body === "string" ? JSON.parse(request.body) : request.body;
      expect(body.partialDelivery).to.equal(true);
      expect(body.precursorDeliveryId).to.be.a("number");

      created = { id: response!.body.id, authorization: request.headers.authorization };
    });

    cy.dataCy("createDelivery-button").should("not.exist");
    stepIsCompleted("delivery");

    // The delivery is real and would otherwise stay in the database, where the deliveries tests
    // would find an extra row that their assertions do not expect.
    cy.then(() =>
      cy.request({
        method: "DELETE",
        url: `/api/v1/delivery/${created.id}`,
        headers: { authorization: created.authorization },
      }),
    );
  });

  it("marks the step and blocks delivery when a delivery restriction applies", () => {
    const restrictedJob = processingJob("e2e-restricted-job", "deliveryRestriction", [
      processingStep("xtf_matching", "XTF Matching", "success"),
      processingStep("validation", "XTF Validation", "deliveryRestriction", "Validation was not successful."),
      processingStep("topology_check", "Topology Check", "deliveryRestriction", "Topology check failed."),
      processingStep("cleanup", "Cleanup", "success"),
    ]);

    runMockedProcessingJob(restrictedJob);

    resultStepHasIcon("validation", "deliveryRestriction");
    resultStepShowsMessage("validation", "Delivery is not possible");
    resultStepHasIcon("topology_check", "deliveryRestriction");
    resultStepHasIcon("cleanup", "success");

    stepperStepHasIcon("processing", "deliveryRestriction");
    stepperStepShowsMessage("processing", "Validation was not successful");
    stepperStepShowsMessage("processing", "Topology check failed");
    stepIsSkipped("delivery", true, "Blocked by processing");
  });

  it("enables the delivery step as ready and completes it once a delivery is created", () => {
    const successJob = processingJob("e2e-success-job", "success", [
      processingStep("xtf_matching", "XTF Matching", "success"),
      processingStep("validation", "XTF Validation", "success", undefined, ["file1.xtf"]),
      processingStep(
        "error_visualization",
        "Error Visualization",
        "skipped",
        "Skipped because no errors were reported.",
      ),
    ]);
    const runningJob = processingJob("e2e-success-job", "running", [
      processingStep("xtf_matching", "XTF Matching", "success"),
      processingStep("validation", "XTF Validation", "pending"),
    ]);

    cy.intercept("GET", "/api/v1/delivery/summary?mandateId=*", { statusCode: 200, body: [] }).as("precursors");
    runMockedProcessingJob(
      successJob,
      [deliverableMandate(1, "Test Mandate"), deliverableMandate(2, "Other Mandate")],
      runningJob,
    );

    // While the job runs the way forward is already there, but not usable yet.
    stepIsLoading("processing", true);
    cy.dataCy("continue-button").should("be.visible").and("be.disabled");

    cy.wait("@jobStatus");
    stepIsLoading("processing", false);

    resultStepHasIcon("validation", "success");
    resultStepHasIcon("error_visualization", "skipped");
    resultStepShowsMessage("error_visualization", "Skipped because no errors were reported.");
    resultStepCannotExpand("error_visualization");
    cy.dataCy("processing-step-error_visualization")
      .dataCy("skip-reason")
      .should("be.visible")
      .and("have.text", "Skipped because no errors were reported.");

    stepperStepHasIcon("processing", "success");
    stepperStepHasIcon("delivery", "enabled");
    stepperStepMissingIcon("delivery", "skipped");

    // The ready step can be opened directly from the stepper.
    cy.dataCy("continue-button").should("be.enabled");
    selectStep("delivery");
    stepIsActive("delivery");

    // the delivery submit step shows a list of files to be delivered
    cy.dataCy("delivery-content-carousel").contains("file1.xtf").should("exist");

    cy.intercept("POST", "/api/v1/delivery", { statusCode: 200, body: { id: 1 } }).as("createDelivery");
    cy.dataCy("createDelivery-button").should("be.enabled").click();
    cy.wait("@createDelivery");

    cy.dataCy("createDelivery-button").should("not.exist");
    stepIsCompleted("delivery");
  });

  it("shows a skipped step as one row with its reason, beside the name or under it on phones", () => {
    const longReason =
      "No archive unpacked. There are no files from the archive to match, no models were delivered with the archive either, so model matching is skipped as well, and the reference data of the archive cannot be checked against the delivered transfer file.";
    const job = processingJob("e2e-skipped-job", "success", [
      processingStep("validation", "XTF Validation", "success"),
      processingStep("unzip", "Unzip Archive", "skipped", longReason),
      processingStep("zip_matching", "Archive Matching", "skipped", "No archive delivered."),
      processingStep("silent_skip", "Silent Skip", "skipped"),
    ]);
    runMockedProcessingJob(job);

    resultStepCannotExpand("unzip");
    resultStepCannotExpand("silent_skip");
    cy.dataCy("processing-step-silent_skip").dataCy("skip-reason").should("not.exist");

    const boxes = (stepId: string) =>
      cy.dataCy(`processing-step-${stepId}`).then($step => ({
        name: $step.find('[data-cy="step-name"]')[0].getBoundingClientRect(),
        reasonElement: $step.find('[data-cy="skip-reason"]')[0],
        reason: $step.find('[data-cy="skip-reason"]')[0].getBoundingClientRect(),
      }));

    // Desktop: the name on one line, then a 32px gap, then the reason in the rest of the row.
    cy.dataCy("processing-step-unzip").dataCy("skip-reason").should("be.visible");
    boxes("unzip").then(long => {
      expect(long.name.height, "name on one line").to.be.at.most(29);
      expect(long.reason.left - long.name.right, "gap after the name").to.be.closeTo(32, 1);
      expect(long.reason.top, "reason beside the name").to.be.below(long.name.bottom);
      expect(long.reason.height, "long reason wraps").to.be.greaterThan(30);
      expect(long.reasonElement.scrollWidth, "reason fully shown").to.be.at.most(long.reasonElement.clientWidth);

      boxes("zip_matching").then(short => {
        expect(short.reason.right, "short reason flush right").to.be.closeTo(long.reason.right, 1);
        expect(short.reason.left - short.name.right, "short reason away from the name").to.be.greaterThan(32);
      });
    });

    // Phone: under the name, aligned with it.
    cy.viewport("iphone-x");
    boxes("unzip").then(long => {
      expect(long.reason.top, "reason under the name").to.be.at.least(long.name.bottom);
      expect(long.reason.left, "reason aligned with the name").to.be.closeTo(long.name.left, 1);
    });
  });

  it("keeps long step names and reasons inside their row on narrow screens", () => {
    const longName =
      "Validation of the delivered transfer file against the models and the reference data of the mandate";
    const job = processingJob("e2e-crowded-job", "success", [
      processingStep("validation", longName, "success"),
      processingStep(
        "analysis",
        "Hochgeladene Dateien werden analysiert",
        "skipped",
        "Fehlervisualisierungsschritt übersprungen.",
      ),
    ]);
    runMockedProcessingJob(job);

    // Just above the phone breakpoint, where the name and the reason share one row.
    cy.viewport(620, 1000);
    for (const stepId of ["validation", "analysis"]) {
      cy.dataCy(`processing-step-${stepId}`).then($step => {
        const row = $step[0].getBoundingClientRect();
        for (const element of $step.find('[data-cy="step-name"], [data-cy="skip-reason"]').toArray()) {
          expect(element.getBoundingClientRect().right, `${stepId} stays inside its row`).to.be.at.most(row.right);
        }
      });
    }
    cy.dataCy("processing-step-validation")
      .find('[data-cy="step-name"]')
      .should($name => expect($name[0].getBoundingClientRect().height, "long name wraps").to.be.greaterThan(29));
  });

  it("keeps the step icon and the expand arrow level with the first line of a wrapping name", () => {
    const job = processingJob("e2e-wrapping-job", "warning", [
      processingStep(
        "topology_check",
        "Topology check of the delivered geometries against the municipal boundaries",
        "warning",
        "Minor topology issues detected.",
      ),
    ]);
    runMockedProcessingJob(job);

    cy.viewport("iphone-x");
    cy.dataCy("processing-step-topology_check").then($step => {
      const name = $step.find('[data-cy="step-name"]')[0].getBoundingClientRect();
      const stepIcon = $step.find('[data-cy="stepIcon-warning"]')[0].getBoundingClientRect();
      const arrow = $step.find(".MuiAccordionSummary-expandIconWrapper svg")[0].getBoundingClientRect();
      // The name's lines are 28px high, so its first line is centred 14px below its top.
      const firstLineCenter = name.top + 14;
      expect(name.height, "name wraps").to.be.greaterThan(29);
      expect(stepIcon.top + stepIcon.height / 2, "step icon on the first line").to.be.closeTo(firstLineCenter, 1);
      expect(arrow.top + arrow.height / 2, "arrow on the first line").to.be.closeTo(firstLineCenter, 1);
    });
  });

  it("shows warnings on the steps without blocking delivery", () => {
    const warningJob = processingJob("e2e-warning-job", "warning", [
      processingStep("xtf_matching", "XTF Matching", "success"),
      processingStep("validation", "XTF Validation", "warning", "Validation completed with warnings.", ["file1.xtf"]),
      processingStep("topology_check", "Topology Check", "warning", "Minor topology issues detected."),
    ]);

    runMockedProcessingJob(warningJob);

    resultStepHasIcon("validation", "warning");
    resultStepShowsMessage("validation", "Validation completed with warnings.");
    resultStepHasIcon("topology_check", "warning");
    resultStepShowsMessage("topology_check", "Minor topology issues detected.");

    stepperStepHasIcon("processing", "warning");
    stepperStepShowsMessage("processing", "Validation completed with warnings.");
    stepperStepShowsMessage("processing", "Minor topology issues detected.");
    cy.dataCy("stepIcon-deliveryRestriction").should("not.exist");
    cy.dataCy("stepIcon-error").should("not.exist");

    cy.dataCy("continue-button").should("be.enabled").click();
    stepIsActive("delivery");

    // Continuing is a one-way move, the button is gone when the processing step is revisited
    selectStep("processing");
    stepIsActive("processing");
    cy.dataCy("continue-button").should("not.exist");
  });

  it("keeps warnings out of the stepper but visible in the accordion when delivery is restricted", () => {
    const mixedJob = processingJob("e2e-mixed-job", "deliveryRestriction", [
      processingStep("xtf_matching", "XTF Matching", "success"),
      processingStep("validation", "XTF Validation", "warning", "Validation completed with warnings.", ["file1.xtf"]),
      processingStep("topology_check", "Topology Check", "deliveryRestriction", "Topology check failed."),
    ]);

    runMockedProcessingJob(mixedJob);

    resultStepHasIcon("validation", "warning");
    resultStepShowsMessage("validation", "Validation completed with warnings.");
    resultStepHasIcon("topology_check", "deliveryRestriction");

    stepperStepHasIcon("processing", "deliveryRestriction");
    stepperStepShowsMessage("processing", "Topology check failed");
    stepperStepMissingMessage("processing", "Validation completed with warnings.");

    stepIsSkipped("delivery", true, "Blocked by processing");
    // A blocked delivery keeps the button visible so it stays apparent that the step exists
    cy.dataCy("continue-button").should("be.disabled");
  });

  it("stops the pipeline and blocks delivery when a step fails", () => {
    const failedJob = processingJob("e2e-failed-job", "failed", [
      processingStep("xtf_matching", "XTF Matching", "success"),
      processingStep("validation", "XTF Validation", "error", "Validation failed unexpectedly."),
      processingStep("topology_check", "Topology Check", "pending"),
    ]);

    runMockedProcessingJob(failedJob);

    resultStepHasIcon("validation", "error");
    resultStepShowsMessage("validation", "Validation failed unexpectedly.");
    resultStepHasIcon("topology_check", "pending");

    stepperStepHasIcon("processing", "error");
    stepperStepShowsMessage("processing", "Validation failed unexpectedly.");
    stepperStepHasIcon("delivery", "pending");
    stepperStepMissingIcon("delivery", "skipped");
    cy.dataCy("continue-button").should("be.disabled");
  });

  it("expands a step that failed without a message and shows its failure notice", () => {
    const notice = "An error occurred in this step. Please contact support. Reference for support: e2e-notice-job.";
    const failedJob = processingJob("e2e-notice-job", "failed", [
      processingStep("xtf_matching", "XTF Matching", "success"),
      { ...processingStep("validation", "XTF Validation", "error"), failureNotice: { en: notice, de: notice } },
      processingStep("topology_check", "Topology Check", "pending"),
    ]);

    runMockedProcessingJob(failedJob);

    resultStepHasIcon("validation", "error");
    cy.dataCy("processing-step-validation").contains(notice).should("be.visible");
    stepperStepHasIcon("processing", "error");
    stepperStepMissingMessage("processing", notice);
  });

  it("shows the failure notice of a processing that failed after its steps", () => {
    const notice =
      "A technical error occurred during the processing. Please contact support. Reference for support: e2e-crashed-job.";
    const crashedJob: ProcessingJobResponse = {
      ...processingJob(
        "e2e-crashed-job",
        "failed",
        [processingStep("validation", "XTF Validation", "success")],
        "crashed",
      ),
      failureNotice: { en: notice, de: notice },
    };

    runMockedProcessingJob(crashedJob);

    resultStepHasIcon("validation", "success");
    stepHasError("processing", true, notice);
    stepperStepMissingMessage("processing", "Failed");
  });

  it("disables delivery without files", () => {
    const successJob = processingJob("e2e-success-job", "success", [
      processingStep("xtf_matching", "XTF Matching", "success"),
      processingStep("validation", "XTF Validation", "success"),
      processingStep(
        "error_visualization",
        "Error Visualization",
        "skipped",
        "Skipped because no errors were reported.",
      ),
    ]);

    cy.intercept("GET", "/api/v1/delivery/summary?mandateId=*", { statusCode: 200, body: [] }).as("precursors");
    runMockedProcessingJob(successJob, [deliverableMandate(1, "Test Mandate"), deliverableMandate(2, "Other Mandate")]);

    resultStepHasIcon("validation", "success");
    resultStepHasIcon("error_visualization", "skipped");
    resultStepShowsMessage("error_visualization", "Skipped because no errors were reported.");

    stepperStepHasIcon("processing", "success");
    stepperStepHasIcon("delivery", "enabled");
    stepperStepMissingIcon("delivery", "skipped");

    cy.dataCy("continue-button").should("be.enabled");
    selectStep("delivery");
    stepIsActive("delivery");

    cy.intercept("POST", "/api/v1/delivery", { statusCode: 200, body: { id: 1 } }).as("createDelivery");
    cy.dataCy("createDelivery-button").should("not.be.enabled");
    cy.dataCy("delivery-files-empty").should("exist");
  });

  it("offers no continue button when the mandate allows no delivery", () => {
    const successJob = processingJob("e2e-no-delivery-job", "success", [
      processingStep("xtf_matching", "XTF Matching", "success"),
      processingStep("validation", "XTF Validation", "success", undefined, ["file1.xtf"]),
    ]);

    runMockedProcessingJob(successJob, [nonDeliverableMandate(1, "Validation Only")]);

    stepperStepHasIcon("processing", "success");
    cy.dataCy("delivery-step").should("not.exist");
    cy.dataCy("continue-button").should("not.exist");
  });

  it("displays error if no mandates were found", () => {
    loginAsNewUser();
    addFile("deliveryFiles/ilimodels_invalid.xml", true);
    uploadFile();
    stepIsActive("mandate");
    stepHasError("mandate", true, "No suitable mandate was found for your delivery");
  });

  it("blocks the upload for an anonymous visitor without a public mandate available", () => {
    cy.intercept({ method: "GET", pathname: "/api/v1/mandate/summary" }, { statusCode: 200, body: [] }).as("mandates");
    cy.visit("/");
    cy.wait("@mandates");

    cy.dataCy("no-mandate-available").should(
      "contain",
      "No mandate is available for public processing. Please log in to use the mandates assigned to you.",
    );
    cy.dataCy("no-mandate-login-link").should("exist");
    cy.dataCy("file-dropzone").should("have.attr", "aria-disabled", "true");
    cy.dataCy("acceptTermsOfUse-formCheckbox").should("have.class", "Mui-disabled");
    addFile("deliveryFiles/ilimodels_valid.xtf", false);
  });

  it("blocks the upload for signed in user without a mandate available", () => {
    cy.intercept({ method: "GET", pathname: "/api/v1/mandate/summary" }, { statusCode: 200, body: [] }).as("mandates");
    loginAsNewUser();
    cy.wait("@mandates");

    cy.dataCy("no-mandate-available").should(
      "contain",
      "No mandate is available for your account, so processing is not possible. Please contact your administrator.",
    );
    cy.dataCy("file-dropzone").should("have.attr", "aria-disabled", "true");
    cy.dataCy("acceptTermsOfUse-formCheckbox").should("have.class", "Mui-disabled");
    addFile("deliveryFiles/ilimodels_valid.xtf", false);
  });

  it("keeps the upload open when the mandate check fails", () => {
    cy.intercept({ method: "GET", pathname: "/api/v1/mandate/summary" }, { statusCode: 500 }).as("mandates");
    loadWithoutAuth();
    cy.wait("@mandates");

    cy.dataCy("no-mandate-available").should("not.exist");
    cy.dataCy("file-dropzone").should("not.have.attr", "aria-disabled");
    cy.dataCy("acceptTermsOfUse-formCheckbox").should("not.have.class", "Mui-disabled");
    addFile("deliveryFiles/ilimodels_valid.xtf", true);
    cy.dataCy("file-list-item").should("have.length", 1);
  });

  it("displays custom error messages when they don't match predefined errors", () => {
    cy.intercept(
      { url: "/api/v2/upload", method: "POST" },
      {
        statusCode: 418, // I'm a teapot
        body: {
          detail: "I'm a teapot",
        } satisfies ProblemDetails,
        delay: 500, // Added 500ms delay
      },
    ).as("customError");

    loginAsUploader();
    addFile("deliveryFiles/ilimodels_valid.xtf", true);
    uploadFile();
    cy.wait("@customError");

    // Should display the actual error message since there's no mapping for 418
    stepHasError("files", true, "I'm a teapot");
  });

  it("stays on the mandate step until the processing job is accepted", () => {
    const runningJob = processingJob("e2e-delayed-job", "pending", [
      processingStep("validation", "XTF Validation", "pending"),
    ]);
    cy.intercept("GET", "/api/v1/mandate/summary?uploadId=*").as("getMandates");

    loginAsUploader();
    addFile("deliveryFiles/ilimodels_valid.xtf", true);
    uploadFile();
    cy.wait("@getMandates");
    selectMandate(1);

    cy.intercept("POST", "/api/v2/processing", { statusCode: 202, body: runningJob, delay: 1000 }).as(
      "startProcessing",
    );
    cy.intercept("GET", "/api/v2/processing/*", { statusCode: 200, body: runningJob }).as("jobStatus");
    cy.dataCy("startProcessing-button").click();

    stepIsActive("mandate");
    cy.dataCy("startProcessing-button").should("be.disabled");
    cy.dataCy("mandate-selection-group").dataCy("mandate-1").should("have.class", "Mui-disabled");

    cy.wait("@startProcessing");
    stepIsActive("processing");
    cy.dataCy("processing-step-validation").should("exist");
  });

  it("shows a failed processing start on the mandate step", () => {
    cy.intercept("GET", "/api/v1/mandate/summary?uploadId=*").as("getMandates");

    loginAsUploader();
    addFile("deliveryFiles/ilimodels_valid.xtf", true);
    uploadFile();
    cy.wait("@getMandates");
    selectMandate(1);

    cy.intercept("POST", "/api/v2/processing", {
      statusCode: 500,
      body: { detail: "An unexpected error occured." } satisfies ProblemDetails,
    }).as("startProcessing");
    cy.dataCy("startProcessing-button").click();
    cy.wait("@startProcessing");

    stepIsActive("mandate");
    stepHasError("mandate", true, "Unexpected server error during processing. (Error 500)");
    cy.dataCy("startProcessing-button").should("be.enabled");
  });

  it("leaves a gap between the number of a running step and its spinner", () => {
    const runningJob = processingJob("e2e-spinner-job", "running", [
      processingStep("validation", "XTF Validation", "running"),
    ]);
    runMockedProcessingJob(runningJob, [deliverableMandate(1, "Test Mandate")]);

    cy.dataCy("processing-step-validation").dataCy("stepIcon-loading").should("exist");
    cy.dataCy("processing-step-validation")
      .dataCy("stepIcon-running")
      .then($frame => {
        const frame = $frame[0].getBoundingClientRect();
        const number = $frame.children()[0].getBoundingClientRect();
        // The spinner fills the frame, so a 20px number, border included, leaves a ring as in the stepper.
        expect(number.width, "number with its border").to.be.closeTo(20, 0.5);
        expect(frame.width, "frame the spinner fills").to.be.closeTo(28, 0.5);
      });
  });

  it("stops polling a running job on restart", () => {
    const runningJob = processingJob("e2e-restart-job", "running", [
      processingStep("validation", "XTF Validation", "running"),
    ]);
    runMockedProcessingJob(runningJob, [deliverableMandate(1, "Test Mandate")]);
    stepIsActive("processing");

    cy.dataCy("delivery-stepper").dataCy("restart-button").click();
    cy.dataCy("prompt-button-restart").click();
    stepIsActive("files");

    // The status is polled every two seconds, so a polling that survived the reset shows within three.
    cy.get<unknown[]>("@jobStatus.all").then(polls => {
      const pollsAtReset = polls.length;
      cy.wait(3000);
      cy.get<unknown[]>("@jobStatus.all").should("have.length", pollsAtReset);
    });
  });

  const rerunNotice = "The processing was cancelled due to maintenance work on geopilot and rerun with the same files.";
  const runningValidation = [processingStep("validation", "XTF Validation", "running")];
  const cancelledValidation = [processingStep("validation", "XTF Validation", "cancelled")];
  const shutdownNotice =
    "The processing was cancelled due to maintenance work on geopilot. Please try again. Reference for support: e2e-shutdown-job.";
  const cancelledByShutdown: ProcessingJobResponse = {
    ...processingJob("e2e-shutdown-job", "cancelled", cancelledValidation, "shutDown"),
    failureNotice: { en: shutdownNotice, de: shutdownNotice },
  };
  const ok = (body: ProcessingJobResponse): StaticResponse => ({ statusCode: 200, body });
  const requestBodies = (interceptions: Interception[]) =>
    interceptions.map(({ request }) => (typeof request.body === "string" ? JSON.parse(request.body) : request.body));

  /**
   * Starts the processing for mandate 1 and answers its starts and its status polls in turn with the replies, running
   * `beforeStart` right before the start. Returns how often the status was polled so far.
   */
  const startProcessingAnswering = (starts: StaticResponse[], polls: StaticResponse[], beforeStart?: () => void) => {
    uploadAndSelectMandate([deliverableMandate(1, "Test Mandate")]);
    interceptInSequence("POST", "/api/v2/processing", "startProcessing", starts);
    const polled = interceptInSequence("GET", "/api/v2/processing/*", "jobStatus", polls);
    beforeStart?.();
    cy.dataCy("startProcessing-button").click();
    return polled;
  };

  it("reruns a job the shutdown cancelled and delivers its result", () => {
    cy.intercept("GET", "/api/v1/delivery/summary?mandateId=*", { statusCode: 200, body: [] }).as("precursors");
    startProcessingAnswering(
      [
        ok(processingJob("e2e-shutdown-job", "running", runningValidation)),
        ok(processingJob("e2e-rerun-job", "running", runningValidation)),
      ],
      [
        ok(processingJob("e2e-shutdown-job", "cancelled", cancelledValidation, "shutDown")),
        ok(processingJob("e2e-rerun-job", "running", runningValidation)),
        ok(
          processingJob("e2e-rerun-job", "success", [
            processingStep("validation", "XTF Validation", "success", undefined, ["file1.xtf"]),
          ]),
        ),
      ],
    );

    // The wizard stays on the processing step and says why the processing was rerun.
    stepperStepShowsMessage("processing", rerunNotice);
    stepIsLoading("processing");
    stepIsActive("processing");
    cy.get<Interception[]>("@startProcessing.all").should(starts => {
      expect(starts).to.have.length(2);
      const [start, rerun] = requestBodies(starts);
      expect(rerun).to.deep.equal({ mandateId: 1, uploadId: start.uploadId });
    });

    stepperStepHasIcon("processing", "success");
    cy.get<Interception[]>("@jobStatus.all").should(polls => {
      expect(polls[polls.length - 1].request.url).to.match(/\/api\/v2\/processing\/e2e-rerun-job$/);
    });

    cy.intercept("POST", "/api/v1/delivery", { statusCode: 200, body: { id: 1 } }).as("createDelivery");
    selectStep("delivery");
    cy.dataCy("createDelivery-button").should("be.enabled").click();
    cy.wait<DeliveryRequest, Delivery>("@createDelivery").then(({ request }) => {
      const body = typeof request.body === "string" ? JSON.parse(request.body) : request.body;
      expect(body.jobId).to.equal("e2e-rerun-job");
    });
  });

  it("gives up after two reruns and shows the failure notice", () => {
    startProcessingAnswering(
      [ok(processingJob("e2e-shutdown-job", "running", runningValidation))],
      [ok(cancelledByShutdown)],
    );

    stepHasError("processing", true, shutdownNotice);
    stepperStepMissingMessage("processing", "Cancelled");
    stepperStepMissingMessage("processing", rerunNotice);
    cy.get<Interception[]>("@startProcessing.all").should("have.length", 3);
  });

  (
    [
      ["timed out", "timedOut"],
      ["was interrupted", "interrupted"],
    ] as const
  ).forEach(([ended, runOutcome]) => {
    it(`does not rerun a job that ${ended}`, () => {
      startProcessingAnswering(
        [ok(processingJob("e2e-cancelled-job", "running", runningValidation))],
        [ok(processingJob("e2e-cancelled-job", "cancelled", cancelledValidation, runOutcome))],
      );

      stepHasError("processing", true, "Cancelled");
      cy.get<Interception[]>("@startProcessing.all").should("have.length", 1);
    });
  });

  it("shows the failure notice of a dead processing and does not rerun it", () => {
    const notice =
      "The processing was interrupted and its result is unknown. Please try again. If this happens again, contact support. Reference for support: e2e-dead-job.";
    const polled = startProcessingAnswering(
      [ok(processingJob("e2e-dead-job", "running", runningValidation))],
      [
        ok({
          ...processingJob("e2e-dead-job", "cancelled", cancelledValidation, "unknown"),
          failureNotice: { de: notice, en: notice, fr: notice, it: notice },
        }),
      ],
    );

    stepHasError("processing", true, notice);
    stepperStepMissingMessage("processing", "Cancelled");
    cy.get<Interception[]>("@startProcessing.all").should("have.length", 1);

    // The status is polled every two seconds, so a polling that went on shows within three.
    cy.then(() => {
      const pollsAtEnd = polled();
      cy.wait(3000);
      cy.then(() => expect(polled(), "status polls").to.equal(pollsAtEnd));
    });
  });

  it("shows the failure notice when the rerun is refused", () => {
    startProcessingAnswering(
      [
        ok(processingJob("e2e-shutdown-job", "running", runningValidation)),
        { statusCode: 404, body: { detail: "The upload was not found." } satisfies ProblemDetails },
      ],
      [ok(cancelledByShutdown)],
    );

    cy.get<Interception[]>("@startProcessing.all").should("have.length", 2);
    stepHasError("processing", true, shutdownNotice);
    stepperStepMissingMessage("processing", "Cancelled");
  });

  const unreachableNotice = "geopilot is currently unreachable. The status of the processing is still being checked.";
  const unavailable: StaticResponse = { statusCode: 503, body: "Service Unavailable" };
  const outageStart = [ok(processingJob("e2e-outage-job", "running", runningValidation))];
  // From the start on, timeouts only fire when the test moves the clock. The date keeps the real time: tickUntil moves
  // the clock on while an answer is still on its way, which would use up the fifteen minutes of an outage.
  const fakeClock = () => cy.clock(Date.now(), ["setTimeout", "clearTimeout"]);
  // In the tests on the fifteen minutes the date moves with the clock too, so a single tick lets them pass.
  const fakeClockAndDate = () => cy.clock(Date.now(), ["setTimeout", "clearTimeout", "Date"]);

  /** Moves the clock a minute on, past any retry the polling set, and checks that it polled no more. */
  const passAMinuteWithoutPolling = (polled: () => number) => {
    let pollsBefore = 0;
    cy.then(() => {
      pollsBefore = polled();
    });
    cy.tick(60_000);
    // A retry polls right away once its time is up, so a moment of real time lets its request arrive.
    cy.wait(400);
    cy.then(() => expect(polled(), "status polls").to.equal(pollsBefore));
  };

  /** Moves the clock a minute on, past any retry of a rerun, and checks how often the processing was started. */
  const passAMinuteStartedTimes = (starts: number) => {
    cy.tick(60_000);
    cy.wait(400);
    cy.get<Interception[]>("@startProcessing.all").should("have.length", starts);
  };

  it("keeps polling through a restart of geopilot", () => {
    const polled = startProcessingAnswering(
      outageStart,
      [
        unavailable,
        unavailable,
        { forceNetworkError: true },
        ok(processingJob("e2e-outage-job", "running", runningValidation)),
        ok(processingJob("e2e-outage-job", "success", [processingStep("validation", "XTF Validation", "success")])),
      ],
      fakeClock,
    );

    stepperStepShowsMessage("processing", unreachableNotice);
    stepIsLoading("processing");

    tickUntil(() => expect(polled(), "status polls").to.equal(5));
    stepperStepHasIcon("processing", "success");
    stepperStepMissingMessage("processing", unreachableNotice);
    passAMinuteWithoutPolling(polled);
  });

  it("gives up polling after fifteen minutes", () => {
    const polled = startProcessingAnswering(outageStart, [unavailable], fakeClockAndDate);
    stepperStepShowsMessage("processing", unreachableNotice);

    // The retry after two seconds sets off at once, its failure arrives with the clock at fifteen minutes.
    cy.tick(15 * 60 * 1000);
    stepHasError("processing", true, "Service Unavailable");
    stepperStepMissingMessage("processing", unreachableNotice);
    cy.then(() => expect(polled(), "status polls").to.equal(2));
    passAMinuteWithoutPolling(polled);
  });

  it("stops waiting for geopilot on restart", () => {
    const polled = startProcessingAnswering(outageStart, [unavailable], fakeClock);
    stepperStepShowsMessage("processing", unreachableNotice);

    cy.dataCy("delivery-stepper").dataCy("restart-button").click();
    cy.dataCy("prompt-button-restart").click();
    stepIsActive("files");
    passAMinuteWithoutPolling(polled);
    stepperStepMissingMessage("processing", unreachableNotice);
  });

  it("neither polls nor reruns once the wizard is left", () => {
    const polled = startProcessingAnswering(
      outageStart,
      [
        ok(processingJob("e2e-outage-job", "running", runningValidation)),
        ok(processingJob("e2e-outage-job", "cancelled", cancelledValidation, "shutDown")),
      ],
      fakeClock,
    );
    cy.wait("@jobStatus");
    cy.intercept("info*.md").as("aboutInfo");

    cy.dataCy("about-nav").click();
    // The about page asks for its text in an effect, which React runs after the cleanup of the wizard.
    cy.wait("@aboutInfo");
    passAMinuteWithoutPolling(polled);
    cy.get<Interception[]>("@startProcessing.all").should("have.length", 1);
  });

  it("does not retry a status that is not found", () => {
    const polled = startProcessingAnswering(
      outageStart,
      [{ statusCode: 404, body: { detail: "The job was not found." } satisfies ProblemDetails }],
      fakeClock,
    );

    stepHasError("processing", true, "Could not assign the validation process. (Error 404)");
    passAMinuteWithoutPolling(polled);
  });

  it("says again why the processing was rerun once geopilot answers", () => {
    const polled = startProcessingAnswering(
      [
        ok(processingJob("e2e-shutdown-job", "running", runningValidation)),
        ok(processingJob("e2e-rerun-job", "running", runningValidation)),
      ],
      [
        ok(processingJob("e2e-shutdown-job", "cancelled", cancelledValidation, "shutDown")),
        unavailable,
        ok(processingJob("e2e-rerun-job", "running", runningValidation)),
      ],
      fakeClock,
    );
    stepperStepShowsMessage("processing", unreachableNotice);

    tickUntil(() => expect(polled(), "status polls").to.be.at.least(3));
    stepperStepMissingMessage("processing", unreachableNotice);
    stepperStepShowsMessage("processing", rerunNotice);
    stepIsLoading("processing");
  });

  it("keeps trying to rerun through a restart of geopilot", () => {
    const polled = startProcessingAnswering(
      [
        ok(processingJob("e2e-shutdown-job", "running", runningValidation)),
        unavailable,
        { statusCode: 502, body: "Bad Gateway" },
        { forceNetworkError: true },
        ok(processingJob("e2e-rerun-job", "running", runningValidation)),
      ],
      [
        ok(processingJob("e2e-shutdown-job", "cancelled", cancelledValidation, "shutDown")),
        ok(processingJob("e2e-rerun-job", "success", [processingStep("validation", "XTF Validation", "success")])),
      ],
      fakeClock,
    );

    stepperStepShowsMessage("processing", unreachableNotice);
    stepIsLoading("processing");

    // Only the job the rerun started gets a second poll.
    tickUntil(() => expect(polled(), "status polls").to.equal(2));
    cy.get<Interception[]>("@startProcessing.all").should("have.length", 5);
    stepperStepHasIcon("processing", "success");
    stepperStepMissingMessage("processing", unreachableNotice);
  });

  it("gives up rerunning after fifteen minutes", () => {
    startProcessingAnswering(
      [ok(processingJob("e2e-shutdown-job", "running", runningValidation)), unavailable],
      [ok(cancelledByShutdown)],
      fakeClockAndDate,
    );
    stepperStepShowsMessage("processing", unreachableNotice);

    // The retry after two seconds sets off at once, its failure arrives with the clock at fifteen minutes.
    cy.tick(15 * 60 * 1000);
    stepHasError("processing", true, shutdownNotice);
    stepperStepMissingMessage("processing", "Cancelled");
    stepperStepMissingMessage("processing", unreachableNotice);
    passAMinuteStartedTimes(3);
  });

  it("stops trying to rerun on restart", () => {
    startProcessingAnswering(
      [ok(processingJob("e2e-shutdown-job", "running", runningValidation)), unavailable],
      [ok(processingJob("e2e-shutdown-job", "cancelled", cancelledValidation, "shutDown"))],
      fakeClock,
    );
    stepperStepShowsMessage("processing", unreachableNotice);

    cy.dataCy("delivery-stepper").dataCy("restart-button").click();
    cy.dataCy("prompt-button-restart").click();
    stepIsActive("files");
    passAMinuteStartedTimes(2);
  });

  it("can show previous steps as read-only", () => {
    // Registered before the upload: the mandate request follows the upload response immediately,
    // so an intercept set up afterwards can miss it.
    cy.intercept("GET", "/api/v1/mandate/summary?uploadId=*").as("getMandates");

    loginAsUploader();
    addFile("deliveryFiles/ilimodels_valid.xtf", true);
    uploadFile();
    cy.wait("@getMandates");

    selectMandate(1);
    startProcessing();
    stepIsActive("processing");

    // Navigation happens through the stepper, the steps carry no back button
    cy.dataCy("back-button").should("not.exist");
    selectStep("mandate");
    stepIsActive("mandate");
    stepIsActive("processing", false);

    selectStep("files");
    stepIsActive("files");
    cy.dataCy("upload-button").should("not.exist");

    selectStep("mandate");
    // Select mandate step shows previously selected mandate
    stepIsActive("mandate");
    cy.dataCy("mandate-1").should("have.class", "Mui-selected").should("have.class", "Mui-disabled");

    // Can not navigate to future steps
    cy.dataCy("delivery-step").should("be.disabled");
    stepIsActive("delivery", false);

    selectStep("processing");
    stepIsActive("processing");
  });

  it("renders content carousel on mobile with only the active step mounted", () => {
    cy.viewport("iphone-x");
    loadWithoutAuth();
    stepIsActive("files", true);

    cy.dataCy("delivery-content-carousel").should("exist");
    cy.dataCy("file-dropzone").should("exist");
    cy.dataCy("mandate-selection-group").should("not.exist");
  });
});

describe("Delivery metadata fields", () => {
  const title = (de: string) => ({ de, en: de });
  const mandateWithMetadata: MandateSummary = {
    ...deliverableMandate(1, "Test Mandate"),
    metadataFields: [
      { id: "project_number", title: title("Projektnummer"), type: "text", evaluation: "required" },
      { id: "municipalities", title: title("Gemeinden"), type: "textList", evaluation: "optional" },
      {
        id: "responsible",
        title: title("Zuständig"),
        type: "selection",
        evaluation: "required",
        options: [
          { id: "canton", title: title("Kanton") },
          { id: "municipality", title: title("Gemeinde") },
        ],
      },
      { id: "parcel_count", title: title("Anzahl Parzellen"), type: "integer", evaluation: "required" },
      { id: "area", title: title("Fläche"), type: "decimal", evaluation: "optional" },
      { id: "due_date", title: title("Fällig am"), type: "date", evaluation: "optional" },
    ],
  };

  const openDeliveryStep = () => {
    const successJob = processingJob("e2e-metadata-job", "success", [
      processingStep("validation", "XTF Validation", "success", undefined, ["file1.xtf"]),
    ]);
    cy.intercept("GET", "/api/v1/delivery/summary?mandateId=*", { statusCode: 200, body: [] }).as("precursors");
    runMockedProcessingJob(successJob, [mandateWithMetadata]);
    // The page mounts twice on a fresh visit: act only once the finished job has enabled the way forward.
    cy.dataCy("continue-button").should("be.enabled");
    selectStep("delivery");
    stepIsActive("delivery");
    cy.dataCy("metadata.project_number-formInput").should("exist");
  };

  it("sends the metadata fields of the mandate with the delivery", () => {
    openDeliveryStep();
    cy.contains("No further information is required").should("not.exist");
    cy.contains("keine weiteren Angaben erforderlich").should("not.exist");

    setInput("metadata.project_number", "2026-117");
    setChipInput("metadata.municipalities", "Aarau");
    setSelect("metadata.responsible", 0);
    setInput("metadata.parcel_count", "12");
    setDate("metadata.due_date", "2026-11-04");

    cy.intercept("POST", "/api/v1/delivery", { statusCode: 200, body: { id: 1 } }).as("createDelivery");
    cy.dataCy("createDelivery-button").should("be.enabled").click();
    cy.wait<DeliveryRequest, Delivery>("@createDelivery").then(({ request }) => {
      const body = typeof request.body === "string" ? JSON.parse(request.body) : request.body;
      expect(body.metadata).to.deep.equal({
        project_number: "2026-117",
        municipalities: ["Aarau"],
        responsible: "canton",
        parcel_count: 12,
        area: null,
        due_date: "2026-11-04",
      });
    });
  });

  it("keeps the delivery disabled while a required number is missing or has decimals", () => {
    openDeliveryStep();
    setInput("metadata.project_number", "2026-117");
    setSelect("metadata.responsible", 0);
    cy.dataCy("createDelivery-button").should("be.disabled");

    setInput("metadata.parcel_count", "12.5");
    hasError("metadata.parcel_count");
    cy.dataCy("metadata.parcel_count-formInput")
      .find(".MuiFormHelperText-root")
      .should("have.text", "A number without decimal places");
    cy.dataCy("createDelivery-button").should("be.disabled");

    setInput("metadata.parcel_count", "12");
    hasError("metadata.parcel_count", false);
    cy.dataCy("createDelivery-button").should("be.enabled");
  });
});

describe("Delivery precursor", () => {
  const mandateRequiringPrecursor: MandateSummary = {
    ...deliverableMandate(1, "Test Mandate"),
    evaluatePrecursorDelivery: "required",
  };

  const openDeliveryStep = (precursors: DeliverySummary[]) => {
    const successJob = processingJob("e2e-precursor-job", "success", [
      processingStep("validation", "XTF Validation", "success", undefined, ["file1.xtf"]),
    ]);
    cy.intercept("GET", "/api/v1/delivery/summary?mandateId=*", { statusCode: 200, body: precursors }).as("precursors");
    runMockedProcessingJob(successJob, [mandateRequiringPrecursor]);
    // The page mounts twice on a fresh visit: act only once the finished job has enabled the way forward.
    cy.dataCy("continue-button").should("be.enabled");
    selectStep("delivery");
    stepIsActive("delivery");
    cy.wait("@precursors");
  };

  // The button alone could pass too early, before the field registers. The field shows once the list has loaded,
  // and its label tells whether it is required.
  const precursorIsRequired = (required: boolean) =>
    cy
      .dataCy("precursorDeliveryId-formSelect")
      .find(".MuiInputLabel-root")
      .should(required ? "have.class" : "not.have.class", "Mui-required");

  it("delivers the first of a series without a precursor", () => {
    openDeliveryStep([]);
    precursorIsRequired(false);
    cy.dataCy("createDelivery-button").should("be.enabled");
  });

  it("requires a precursor once there is a delivery to follow", () => {
    openDeliveryStep([{ id: 7, date: "2026-11-02T08:00:00Z" }]);
    precursorIsRequired(true);
    cy.dataCy("createDelivery-button").should("be.disabled");

    setSelect("precursorDeliveryId", 0);
    cy.dataCy("createDelivery-button").should("be.enabled");
  });
});

describe("File type filter per platform", () => {
  // The native iOS/iPadOS grey-out cannot be reproduced in a desktop browser, so we assert the
  // observable proxy instead: the file input carries an `accept` attribute on desktop (native
  // pre-filtering) but not on iOS/iPadOS, where it would grey out .xtf files (see platform.ts).
  // The iOS cases first upload a wrong type and expect a rejection: that proves the restriction is
  // actually applied, so a missing `accept` can only mean the iOS branch dropped it, not that the
  // processing settings are still loading.
  const visitAs = (navigatorProps: Partial<Navigator>) => {
    // A mandate that restricts the file types (no ".*") so the accept filter would be active.
    cy.intercept("GET", "/api/v2/processing", {
      statusCode: 200,
      body: { allowedFileExtensions: [".xtf"] } satisfies ProcessingSettingsResponse,
    });
    cy.intercept("/api/v1/user/auth", {
      statusCode: 200,
      body: { authority: "", publicClientId: "", scope: "" } satisfies BrowserAuthOptions,
    });
    cy.intercept("GET", "/api/v1/mandate/summary").as("mandateCheck");
    cy.visit("/", {
      onBeforeLoad(win) {
        Object.entries(navigatorProps).forEach(([key, value]) =>
          Object.defineProperty(win.navigator, key, { value, configurable: true }),
        );
      },
    });
    // The page mounts again once the auth configuration has arrived, which resets the processing settings, and
    // only that mount checks the mandates. Its dropzone shows the limits once it knows the allowed file types.
    cy.wait("@mandateCheck");
    cy.dataCy("file-dropzone-limits").should("exist");
  };

  const fileInput = () => cy.dataCy("file-dropzone").find("input[type=file]");

  it("keeps the native accept filter on desktop", () => {
    visitAs({ userAgent: "Mozilla/5.0 (Windows NT 10.0; Win64; x64)", platform: "Win32", maxTouchPoints: 0 });
    fileInput().should("have.attr", "accept").and("include", ".xtf");
  });

  it("drops the native accept filter on iPhone", () => {
    visitAs({
      userAgent: "Mozilla/5.0 (iPhone; CPU iPhone OS 17_5 like Mac OS X) AppleWebKit/605.1.15",
      platform: "iPhone",
      maxTouchPoints: 5,
    });
    addFile("deliveryFiles/picture-type.png", false);
    stepHasError("files", true, "The file type is not supported");
    fileInput().should("not.have.attr", "accept");
  });

  it("drops the native accept filter on iPad that reports as a Mac", () => {
    visitAs({
      userAgent: "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15",
      platform: "MacIntel",
      maxTouchPoints: 5,
    });
    addFile("deliveryFiles/picture-type.png", false);
    stepHasError("files", true, "The file type is not supported");
    fileInput().should("not.have.attr", "accept");
  });
});
