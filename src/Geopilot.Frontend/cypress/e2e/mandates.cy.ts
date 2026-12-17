import type {
  AvailablePipelinesResponse,
  CapabilitiesResponse,
  MachineClient,
  Mandate,
  MetadataField,
  Organisation,
} from "@/api/generated";
import { MandateValueType } from "@/api/generated";
import { getGridRowThatContains, isSelectedNavItem, loginAsAdmin, openTool } from "./helpers/appHelpers";
import {
  evaluateAutocomplete,
  evaluateCheckbox,
  evaluateChipInput,
  evaluateInput,
  evaluateSelect,
  hasError,
  pasteIntoChipInput,
  removeChipInputValue,
  setAutocomplete,
  setChipInput,
  setFormLanguage,
  setInput,
  setSelect,
  toggleCheckbox,
} from "./helpers/formHelpers";
import { checkPromptActions, handlePrompt, isPromptVisible } from "./helpers/promptHelpers";

const getRandomManadateName = () => `Mandate-${Math.random().toString(36).substring(2, 15)}`;

describe("Mandate tests", () => {
  beforeEach(() => {
    loginAsAdmin();
    cy.visit("/admin/mandates");
    isSelectedNavItem(`admin-mandates-nav`, "admin-navigation");
  });

  it("displays the mandates in a list with pagination", () => {
    cy.dataCy("mandates-grid").should("exist");
    cy.dataCy("mandates-grid").find(".MuiDataGrid-row").should("have.length", 10);
    cy.dataCy("mandates-grid").find(".MuiDataGrid-row").first().contains("Handmade Soft Cheese");
    cy.dataCy("mandates-grid")
      .find(".MuiTablePagination-actions [aria-label='Go to previous page']")
      .should("be.disabled");
    cy.dataCy("mandates-grid").find(".MuiTablePagination-actions [aria-label='Go to next page']").should("be.disabled");
  });

  it("checks for unsaved changes when navigating", () => {
    const randomMandateName = getRandomManadateName();

    cy.dataCy("addMandate-button").click();
    cy.location().should(location => {
      expect(location.pathname).to.eq(`/admin/mandates/0`);
    });
    cy.dataCy("backToMandates-button").should("exist");
    cy.dataCy("reset-button").should("exist");
    cy.dataCy("reset-button").should("be.disabled");
    cy.dataCy("save-button").should("exist");
    cy.dataCy("save-button").should("be.disabled");

    cy.dataCy("backToMandates-button").click();
    isPromptVisible(false);
    cy.location().should(location => {
      expect(location.pathname).to.eq(`/admin/mandates`);
    });
    cy.dataCy("mandates-grid").should("exist");

    cy.dataCy("addMandate-button").click();
    cy.location().should(location => {
      expect(location.pathname).to.eq(`/admin/mandates/0`);
    });
    setInput("name.en", randomMandateName);
    cy.dataCy("description.en-formInput").click();
    cy.wait(500); // Click outside the input field and wait to trigger the validation.
    cy.dataCy("reset-button").should("be.enabled");
    cy.dataCy("admin-users-nav").click();
    checkPromptActions(["cancel", "reset"]);
    handlePrompt("You have unsaved changes. How would you like to proceed?", "cancel");
    cy.location().should(location => {
      expect(location.pathname).to.eq(`/admin/mandates/0`);
    });
    cy.dataCy("admin-mandates-nav").click();
    handlePrompt("You have unsaved changes. How would you like to proceed?", "reset");
    cy.location().should(location => {
      expect(location.pathname).to.eq(`/admin/mandates`);
    });
    cy.dataCy("mandates-grid").should("exist");

    cy.dataCy("addMandate-button").click();
    cy.location().should(location => {
      expect(location.pathname).to.eq(`/admin/mandates/0`);
    });
    setInput("name.en", randomMandateName);
    setSelect("pipelineId", 0);
    setChipInput("fileTypes", ".xml");
    setInput("extent-bottom-left-longitude", "7.3");
    setInput("extent-bottom-left-latitude", "47.13");
    setInput("extent-upper-right-longitude", "8.052");
    setInput("extent-upper-right-latitude", "47.46");
    setSelect("evaluatePrecursorDelivery", 0, 3);
    setSelect("evaluatePartial", 1, 2);
    setSelect("evaluateComment", 1, 3);
    openTool("delivery");
    checkPromptActions(["cancel", "reset", "save"]);
    handlePrompt("You have unsaved changes. How would you like to proceed?", "save");
    cy.location().should(location => {
      expect(location.pathname).to.eq(`/`);
    });

    cy.visit("/admin/mandates");
    cy.dataCy("mandates-grid").find(".MuiDataGrid-row").last().contains(randomMandateName);
  });

  it("can create mandate", () => {
    const randomMandateName = getRandomManadateName();
    cy.intercept({ url: "/api/v1/mandate", method: "POST" }).as("saveNew");

    cy.dataCy("addMandate-button").click();
    cy.location().should(location => {
      expect(location.pathname).to.eq(`/admin/mandates/0`);
    });

    // Buttons should be disabled if form is untouched.
    cy.dataCy("reset-button").should("be.disabled");
    cy.dataCy("save-button").should("be.disabled");

    // Fields should not show errors before they are touched.
    hasError("name.en", false);
    hasError("pipelineId", false);
    hasError("fileTypes", false);
    hasError("extent-bottom-left-longitude", false);
    hasError("extent-bottom-left-latitude", false);
    hasError("extent-upper-right-longitude", false);
    hasError("extent-upper-right-latitude", false);
    hasError("evaluatePrecursorDelivery", false);
    hasError("evaluatePartial", false);
    hasError("evaluateComment", false);

    // Buttons should be enabled if form is touched.
    setInput("name.en", randomMandateName);
    cy.dataCy("reset-button").should("be.enabled");
    cy.dataCy("save-button").should("be.enabled");

    // Extent fields should show errors when one is touched.
    setInput("extent-bottom-left-longitude", "7.3");
    hasError("extent-bottom-left-longitude", true);
    hasError("extent-bottom-left-latitude", true);
    hasError("extent-upper-right-longitude", true);
    hasError("extent-upper-right-latitude", true);
    setInput("extent-bottom-left-latitude", "47.13");
    hasError("extent-bottom-left-longitude", true);
    hasError("extent-bottom-left-latitude", true);
    hasError("extent-upper-right-longitude", true);
    hasError("extent-upper-right-latitude", true);
    setInput("extent-upper-right-longitude", "8.052");
    hasError("extent-bottom-left-longitude", true);
    hasError("extent-bottom-left-latitude", true);
    hasError("extent-upper-right-longitude", true);
    hasError("extent-upper-right-latitude", true);
    setInput("extent-upper-right-latitude", "47.46");
    hasError("extent-bottom-left-longitude", false);
    hasError("extent-bottom-left-latitude", false);
    hasError("extent-upper-right-longitude", false);
    hasError("extent-upper-right-latitude", false);

    // Save should trigger validation and show errors if fields are not valid.
    cy.dataCy("save-button").click();
    cy.dataCy("save-button").should("be.disabled");
    hasError("pipelineId", true);
    hasError("fileTypes", true);
    hasError("evaluatePrecursorDelivery", true);
    hasError("evaluatePartial", true);
    hasError("evaluateComment", true);

    // Fill out all required fields while checking if errors disappear.
    setSelect("pipelineId", 0);
    hasError("pipelineId", false);
    setChipInput("fileTypes", ".xml");
    setChipInput("fileTypes", ".xtf");
    setChipInput("fileTypes", ".itf", ",");
    // The period is optional and is added, the casing is normalized, and an entry already present is not repeated.
    setChipInput("fileTypes", "GML");
    setChipInput("fileTypes", "xml");
    evaluateChipInput("fileTypes", [".xml", ".xtf", ".itf", ".gml"]);

    // A pasted list is split on its commas, although pasting fires no key event.
    pasteIntoChipInput("fileTypes", "shp,dxf,");
    evaluateChipInput("fileTypes", [".xml", ".xtf", ".itf", ".gml", ".shp", ".dxf"]);

    removeChipInputValue("fileTypes", ".gml");
    removeChipInputValue("fileTypes", ".shp");
    removeChipInputValue("fileTypes", ".dxf");
    evaluateChipInput("fileTypes", [".xml", ".xtf", ".itf"]);

    setSelect("evaluatePrecursorDelivery", 0, 3);
    hasError("evaluatePrecursorDelivery", false);
    setSelect("evaluatePartial", 1, 2);
    hasError("evaluatePartial", false);
    setSelect("evaluateComment", 1, 3);
    hasError("evaluateComment", false);
    cy.dataCy("save-button").should("be.enabled");

    // An entry that is not a file extension is refused and stays in the field, so it can be corrected. Its
    // message has to survive leaving the field, and the mandate must not be saveable meanwhile.
    setChipInput("fileTypes", "not an extension");
    hasError("fileTypes", true);
    evaluateChipInput("fileTypes", [".xml", ".xtf", ".itf"]);
    cy.dataCy("save-button").should("be.disabled");
    setInput("name.en", randomMandateName);
    hasError("fileTypes", true);
    cy.dataCy("fileTypes-formChipInput").find("input").should("have.value", "not an extension");
    cy.dataCy("save-button").should("be.disabled");
    setChipInput("fileTypes", "");
    hasError("fileTypes", false);
    cy.dataCy("save-button").should("be.enabled");

    // Fill out optional fields.
    setAutocomplete("organisations", "Brown and Sons");
    evaluateAutocomplete("organisations", ["Brown and Sons"]);

    // Resets all fields and validations.
    cy.dataCy("reset-button").click();
    hasError("name.en", false);
    hasError("pipelineId", false);
    hasError("extent-bottom-left-longitude", false);
    hasError("extent-bottom-left-latitude", false);
    hasError("extent-upper-right-longitude", false);
    hasError("extent-upper-right-latitude", false);
    hasError("evaluatePrecursorDelivery", false);
    hasError("evaluatePartial", false);
    hasError("evaluateComment", false);
    evaluateInput("name.en", "");
    evaluateAutocomplete("organisations", []);
    evaluateChipInput("fileTypes", []);
    evaluateInput("extent-bottom-left-longitude", "");
    evaluateInput("extent-bottom-left-latitude", "");
    evaluateInput("extent-upper-right-longitude", "");
    evaluateInput("extent-upper-right-latitude", "");
    evaluateSelect("evaluatePrecursorDelivery", "");
    evaluateSelect("evaluatePartial", "");
    evaluateSelect("evaluateComment", "");

    // Fill out the entire form, with the name in two languages.
    setInput("name.en", randomMandateName);
    setFormLanguage("de");
    cy.dataCy("name.de-formInput").should("be.visible");
    setInput("name.de", `${randomMandateName}-de`);

    // Switch to a language that stays empty. The form must remain valid and savable in that state,
    // because the name is required in at least one language only.
    setFormLanguage("fr");
    cy.dataCy("name.fr-formInput").should("be.visible");
    evaluateInput("name.fr", "");
    hasError("name.fr", false);
    hasError("name.en", false);
    hasError("name.de", false);

    setSelect("pipelineId", 0);
    setAutocomplete("organisations", "Brown and Sons");
    setChipInput("fileTypes", ".xml");
    setChipInput("fileTypes", ".xtf");
    setInput("extent-bottom-left-longitude", "7.3");
    setInput("extent-bottom-left-latitude", "47.13");
    setInput("extent-upper-right-longitude", "8.052");
    setInput("extent-upper-right-latitude", "47.46");
    setSelect("evaluatePrecursorDelivery", 0, 3);
    setSelect("evaluatePartial", 1, 2);
    setSelect("evaluateComment", 1, 3);

    // An extent whose bottom left corner is not below and left of the upper right one cannot be saved,
    // and only the fields of the offending axis are marked.
    cy.dataCy("save-button").should("be.enabled");
    setInput("extent-upper-right-longitude", "7.1");
    hasError("extent-bottom-left-longitude");
    hasError("extent-upper-right-longitude");
    hasError("extent-bottom-left-latitude", false);
    hasError("extent-upper-right-latitude", false);
    cy.dataCy("extent-formHelperText").should("be.visible");
    cy.dataCy("save-button").should("be.disabled");
    setInput("extent-upper-right-longitude", "8.052");
    hasError("extent-bottom-left-longitude", false);
    cy.dataCy("extent-formHelperText").should("not.exist");

    // Save the mandate and check that we are redirected to the list with the new mandate shown.
    cy.dataCy("save-button").should("be.enabled");
    cy.dataCy("save-button").click();
    cy.wait("@saveNew");
    cy.location().should(location => {
      expect(location.pathname).to.eq(`/admin/mandates`);
    });
    getGridRowThatContains("mandates-grid", randomMandateName).should("exist");

    // Re-open the mandate: both saved names are kept, the form is clean, and switching the language does not dirty it.
    getGridRowThatContains("mandates-grid", randomMandateName).click();
    cy.location().should(location => {
      expect(location.pathname).to.match(/\/admin\/mandates\/[1-9]\d*/);
    });
    cy.dataCy("reset-button").should("be.disabled");
    cy.dataCy("save-button").should("be.disabled");
    evaluateInput("name.en", randomMandateName);
    setFormLanguage("de");
    evaluateInput("name.de", `${randomMandateName}-de`);
    cy.dataCy("reset-button").should("be.disabled");
    cy.dataCy("save-button").should("be.disabled");

    // Check that unsaved changes are not saved when navigating back to the list and choosing "reset" in the prompt.
    setChipInput("fileTypes", ".itf");
    cy.wait(500);
    cy.dataCy("reset-button").should("be.enabled");
    cy.dataCy("backToMandates-button").click();
    handlePrompt("You have unsaved changes. How would you like to proceed?", "reset");
    getGridRowThatContains("mandates-grid", randomMandateName).contains(".itf").should("not.exist");
  });

  it("can edit existing mandate", () => {
    const randomMandateName = getRandomManadateName();
    cy.intercept({ url: "/api/v1/mandate", method: "POST" }).as("saveNew");
    cy.intercept({ url: "/api/v1/mandate", method: "PUT" }).as("updateMandate");
    cy.intercept({ url: "/api/v1/mandate", method: "GET" }).as("getMandates");
    cy.intercept({ url: "/api/v1/mandate/keys", method: "GET" }, ["public"]).as("getUsedKeys");

    // Create new mandate for testing
    cy.dataCy("addMandate-button").click();
    setInput("name.en", randomMandateName);
    setInput("key", "current");
    setSelect("pipelineId", 0);
    setAutocomplete("organisations", "Schumm, Runte and Macejkovic");
    setChipInput("fileTypes", ".xml");
    setChipInput("fileTypes", ".xtf");
    setInput("extent-bottom-left-longitude", "7.3");
    setInput("extent-bottom-left-latitude", "47.13");
    setInput("extent-upper-right-longitude", "8.052");
    setInput("extent-upper-right-latitude", "47.46");
    setSelect("evaluatePrecursorDelivery", 1, 3);
    setSelect("evaluatePartial", 1, 2);
    setSelect("evaluateComment", 0, 3);
    cy.dataCy("backToMandates-button").click();
    handlePrompt("You have unsaved changes. How would you like to proceed?", "save");
    cy.wait("@saveNew");

    cy.intercept({ url: "/api/v1/mandate/keys", method: "GET" }, ["public", "current"]).as("getUsedKeys");

    // Test editing the mandate
    cy.dataCy("mandates-grid").find(".MuiDataGrid-row").contains(randomMandateName).click();
    cy.location().should(location => {
      expect(location.pathname).to.match(/\/admin\/mandates\/[1-9]\d*/);
    });

    // Buttons should be disabled at first when form is untouched.
    cy.dataCy("reset-button").should("be.disabled");
    cy.dataCy("save-button").should("be.disabled");

    // Editing only the spatial extent must enable the buttons on its own, without touching any other field.
    setInput("extent-upper-right-latitude", "47.47");
    cy.dataCy("reset-button").should("be.enabled");
    cy.dataCy("save-button").should("be.enabled");

    // Make change and check if buttons are now enabled after change.
    setAutocomplete("organisations", "Brown and Sons");
    evaluateAutocomplete("organisations", ["Schumm, Runte and Macejkovic", "Brown and Sons"]);
    cy.dataCy("reset-button").should("be.enabled");
    cy.dataCy("save-button").should("be.enabled");

    // Make spatial extent invalid and check that errors are shown.
    setInput("extent-bottom-left-latitude", "");
    hasError("extent-bottom-left-longitude", true);
    hasError("extent-bottom-left-latitude", true);
    hasError("extent-upper-right-longitude", true);
    hasError("extent-upper-right-latitude", true);

    // Buttons should still be enabled because form is dirty, but save should be disabled due to validation errors.
    cy.dataCy("reset-button").should("be.enabled");
    cy.dataCy("save-button").should("be.disabled");

    // Make spatial extent valid again and check that errors are gone.
    setInput("extent-bottom-left-latitude", "47.23");
    hasError("extent-bottom-left-longitude", false);
    hasError("extent-bottom-left-latitude", false);
    hasError("extent-upper-right-longitude", false);
    hasError("extent-upper-right-latitude", false);

    // Buttons should be enabled again because form is dirty and valid.
    cy.dataCy("reset-button").should("be.enabled");
    cy.dataCy("save-button").should("be.enabled");

    // Change other fields as well.
    setSelect("evaluatePartial", 0, 2);

    // Set the mandate key to a value that is already in use to test uniqueness validation.
    setInput("key", "public");
    hasError("key", true);
    cy.dataCy("reset-button").should("be.enabled");
    cy.dataCy("save-button").should("be.disabled");

    // Resetting the mandate key to empty should clear the uniqueness error.
    setInput("key", "");
    hasError("key", false);
    cy.dataCy("reset-button").should("be.enabled");
    cy.dataCy("save-button").should("be.enabled");

    // Setting the mandate key to the previous value should also be allowed.
    setInput("key", "current");
    hasError("key", false);

    // Save; after saving we are redirected to the list, where the changes are visible.
    cy.dataCy("save-button").click();
    cy.wait("@updateMandate");
    cy.location().should(location => {
      expect(location.pathname).to.eq(`/admin/mandates`);
    });
    cy.wait("@getMandates");
    cy.dataCy("mandates-grid").find(".MuiDataGrid-row").last().contains("Schumm, Runte and Macejkovic");
    cy.dataCy("mandates-grid").find(".MuiDataGrid-row").last().contains("Brown and Sons");
  });

  it("surfaces the real conflict reason when a duplicate key is only caught by the server", () => {
    // Skeleton rows carry no row id, so a click on one is silently lost: wait for a real row, and click
    // a cell rather than the row itself.
    cy.dataCy("mandates-grid")
      .find(".MuiDataGrid-row:not(.MuiDataGrid-rowSkeleton)")
      .first()
      .find(".MuiDataGrid-cell")
      .first()
      .click();
    cy.location().should(location => {
      expect(location.pathname).to.match(/\/admin\/mandates\/[1-9]\d*/);
    });

    setInput("name.en", getRandomManadateName());

    // A key taken by another admin between page load and save is caught only by the database's unique
    // index. The bare JSON string is what a controller answering with a plain string sends, which has
    // neither detail nor title, so this pins that such a body still reaches the user.
    cy.intercept(
      { url: "/api/v1/mandate", method: "PUT" },
      {
        statusCode: 409,
        headers: { "content-type": "application/json" },
        body: '"Mandate key <public> is already in use."',
      },
    ).as("updateConflict");

    cy.dataCy("save-button").click();
    cy.wait("@updateConflict");

    cy.get(".MuiAlert-message").should("contain.text", "already in use");
  });

  it("prevents multiple save requests while waiting for the API response", () => {
    const randomMandateName = getRandomManadateName();

    // Intercept the POST call and simulate a delayed response.
    cy.intercept({ url: "/api/v1/mandate", method: "POST" }, req => {
      // Attach a delay to the response to simulate latency.
      req.on("response", res => {
        res.setDelay(2000); // Delay in milliseconds
      });
    }).as("slowSave");

    // Open new mandate form.
    cy.dataCy("addMandate-button").click();
    cy.location().should(location => {
      expect(location.pathname).to.eq(`/admin/mandates/0`);
    });

    // Fill in required fields.
    setInput("name.en", randomMandateName);
    setSelect("pipelineId", 0);
    setChipInput("fileTypes", ".xml");
    setInput("extent-bottom-left-longitude", "7.3");
    setInput("extent-bottom-left-latitude", "47.13");
    setInput("extent-upper-right-longitude", "8.052");
    setInput("extent-upper-right-latitude", "47.46");
    setSelect("evaluatePrecursorDelivery", 0, 3);
    setSelect("evaluatePartial", 1, 2);
    setSelect("evaluateComment", 1, 3);

    // Click the save button twice in rapid succession.
    cy.dataCy("save-button").click({ force: true }).click({ force: true });

    // Wait for the slow save to complete.
    cy.wait("@slowSave").then(interception => {
      expect(interception).to.exist;
    });

    // Ensure that only one API call was made.
    cy.get("@slowSave.all").should("have.length", 1);
  });
});

describe("Mandate with a removed pipeline", () => {
  // A pipeline definition can be changed between restarts: a pipeline a mandate
  // was configured with may no longer exist. The stored pipelineId then dangles.
  const ghostPipelineId = "ghost-pipeline";
  const availablePipelines: AvailablePipelinesResponse = {
    pipelines: [{ id: "valid-pipeline", displayName: { de: "Gültige Pipeline", en: "Valid Pipeline" } }],
    reactionSets: [],
  };
  const mandateWithGhostPipeline: Mandate = {
    id: 9999,
    name: { de: "Ghost Pipeline Mandate" },
    description: { de: "Ghost Pipeline Mandate Description" },
    isPublic: false,
    stacAccess: "adminsOnly",
    allowDelivery: true,
    fileTypes: [".xml"],
    coordinates: [
      { x: 7.3, y: 47.13 },
      { x: 8.05, y: 47.46 },
    ],
    organisations: [],
    consumers: [],
    deliveries: [],
    metadataFields: [],
    evaluatePrecursorDelivery: "optional",
    evaluatePartial: "required",
    evaluateComment: "notEvaluated",
    pipelineId: ghostPipelineId,
  };

  beforeEach(() => {
    loginAsAdmin();
    cy.intercept("GET", "/api/v1/pipeline", { statusCode: 200, body: availablePipelines }).as("getPipelines");
  });

  it("shows the missing pipeline as invalid in the edit form and blocks saving", () => {
    cy.intercept("GET", "/api/v1/mandate/9999", { statusCode: 200, body: mandateWithGhostPipeline }).as("getMandate");

    cy.visit("/admin/mandates/9999");
    cy.wait("@getMandate");
    cy.wait("@getPipelines");

    // The configured-but-missing pipeline must be surfaced, not rendered as a blank "nothing selected".
    cy.dataCy("pipelineId-formSelect").should("contain", ghostPipelineId);

    // The field must be in an error state so the mandate is flagged as needing correction.
    hasError("pipelineId", true);

    // Dirtying the form must not enable saving while the pipeline reference is invalid.
    setInput("name.en", "Ghost Pipeline Mandate (edited)");
    cy.dataCy("save-button").should("be.disabled");
  });

  it("flags a mandate in the overview whose pipeline no longer exists", () => {
    cy.intercept<unknown, Mandate[]>("GET", "/api/v1/mandate", {
      statusCode: 200,
      body: [
        { ...mandateWithGhostPipeline, id: 9001, name: { de: "Healthy Mandate" }, pipelineId: "valid-pipeline" },
        { ...mandateWithGhostPipeline, id: 9002, name: { de: "Ghost Pipeline Mandate" } },
      ] satisfies Mandate[],
    }).as("getMandates");

    cy.visit("/admin/mandates");
    cy.wait("@getMandates");
    cy.wait("@getPipelines");

    // A healthy mandate resolves its pipeline to the localised display name.
    getGridRowThatContains("mandates-grid", "Healthy Mandate").should("contain", "Valid Pipeline");

    // The broken mandate is flagged with the id of the pipeline that no longer exists.
    getGridRowThatContains("mandates-grid", "Ghost Pipeline Mandate").should("contain", ghostPipelineId);
  });
});

describe("Public mandate with organisations", () => {
  // A public mandate is open to anyone for validation and to the members of its organisations for delivery, so
  // making it public must keep both the organisations and the delivery setting.
  const organisation = { id: 9997, name: "Public Mandate Organisation" } as Organisation;
  const mandateWithOrganisation: Mandate = {
    id: 9997,
    name: { de: "Organisation Mandate" },
    description: { de: "Organisation Mandate Description" },
    isPublic: false,
    stacAccess: "adminsOnly",
    allowDelivery: true,
    fileTypes: [".xtf"],
    coordinates: [
      { x: 7.3, y: 47.13 },
      { x: 8.05, y: 47.46 },
    ],
    organisations: [organisation],
    consumers: [],
    deliveries: [],
    metadataFields: [],
    evaluatePrecursorDelivery: "optional",
    evaluatePartial: "required",
    evaluateComment: "notEvaluated",
    pipelineId: "valid-pipeline",
  };

  beforeEach(() => {
    loginAsAdmin();
    cy.intercept("GET", "/api/v1/pipeline", {
      statusCode: 200,
      body: {
        pipelines: [{ id: "valid-pipeline", displayName: { de: "Gültige Pipeline", en: "Valid Pipeline" } }],
        reactionSets: [],
      } satisfies AvailablePipelinesResponse,
    }).as("getPipelines");
    cy.intercept("GET", "/api/v1/organisation", { statusCode: 200, body: [organisation] });
    cy.intercept("GET", "/api/v1/mandate/9997", { statusCode: 200, body: mandateWithOrganisation }).as("getMandate");
  });

  it("keeps the organisations and the delivery setting when the mandate is made public", () => {
    cy.intercept("PUT", "/api/v1/mandate", req => req.reply({ statusCode: 200, body: req.body })).as("updateMandate");

    cy.visit("/admin/mandates/9997");
    cy.wait("@getMandate");
    cy.wait("@getPipelines");

    toggleCheckbox("isPublic");
    setSelect("stacAccess", 1, 2);
    evaluateAutocomplete("organisations", [organisation.name]);
    evaluateCheckbox("allowDelivery", true);

    cy.dataCy("save-button").click();
    cy.wait("@updateMandate").then(({ request }) => {
      const body = (typeof request.body === "string" ? JSON.parse(request.body) : request.body) as Mandate;
      expect(body.isPublic).to.equal(true);
      expect(body.stacAccess).to.equal("public");
      expect(body.allowDelivery).to.equal(true);
      expect(body.organisations.map(o => o.id)).to.deep.equal([organisation.id]);
    });
  });
});

describe("Mandate with consumers", () => {
  // The consumers are saved with the mandate, like its organisations.
  const consumer = { id: 9996, name: "SILENTHARBOR" } as MachineClient;
  const otherClient = { id: 9995, name: "QUIETLANTERN" } as MachineClient;
  const mandateWithConsumer: Mandate = {
    id: 9993,
    name: { de: "Consumer Mandate" },
    description: { de: "Consumer Mandate Description" },
    isPublic: false,
    stacAccess: "adminsOnly",
    allowDelivery: true,
    fileTypes: [".xtf"],
    coordinates: [
      { x: 7.3, y: 47.13 },
      { x: 8.05, y: 47.46 },
    ],
    organisations: [],
    consumers: [consumer],
    deliveries: [],
    metadataFields: [],
    evaluatePrecursorDelivery: "optional",
    evaluatePartial: "required",
    evaluateComment: "notEvaluated",
    pipelineId: "valid-pipeline",
  };

  beforeEach(() => {
    loginAsAdmin();
    cy.intercept("GET", "/api/v1/pipeline", {
      statusCode: 200,
      body: {
        pipelines: [{ id: "valid-pipeline", displayName: { de: "Gültige Pipeline", en: "Valid Pipeline" } }],
        reactionSets: [],
      } satisfies AvailablePipelinesResponse,
    }).as("getPipelines");
    cy.intercept("GET", "/api/v1/machineclient", { statusCode: 200, body: [consumer, otherClient] }).as(
      "getMachineClients",
    );
    cy.intercept("GET", "/api/v1/mandate/9993", { statusCode: 200, body: mandateWithConsumer }).as("getMandate");
    cy.intercept("PUT", "/api/v1/mandate", req => req.reply({ statusCode: 200, body: req.body })).as("updateMandate");
  });

  // Consumers are machine clients, so their field goes with machine delivery.
  const stubCapabilities = (machineDeliveryEnabled: boolean) =>
    cy.intercept("GET", "/api/v1/capabilities", {
      statusCode: 200,
      body: {
        machineDeliveryEnabled,
        hasMachineClients: false,
        reactionSetsEnabled: false,
        refMappingEnabled: false,
      } satisfies CapabilitiesResponse,
    });

  it("shows the stored consumers and saves the chosen ones with the mandate", () => {
    stubCapabilities(true);

    cy.visit("/admin/mandates/9993");
    cy.wait("@getMandate");
    cy.wait("@getPipelines");

    evaluateAutocomplete("consumers", [consumer.name]);
    cy.dataCy("reset-button").should("be.disabled");

    setAutocomplete("consumers", otherClient.name);
    cy.dataCy("save-button").click();

    cy.wait("@updateMandate").then(({ request }) => {
      const body = (typeof request.body === "string" ? JSON.parse(request.body) : request.body) as Mandate;
      expect(body.consumers.map(client => client.id)).to.deep.equal([consumer.id, otherClient.id]);
    });
  });

  it("hides the consumers and leaves them out of the save without machine delivery", () => {
    stubCapabilities(false);

    cy.visit("/admin/mandates/9993");
    cy.wait("@getMandate");
    cy.wait("@getPipelines");

    cy.dataCy("fileTypes-formChipInput").should("exist");
    cy.dataCy("consumers-formAutocomplete").should("not.exist");

    // The server keeps the stored consumers when the payload carries none.
    setInput("name.en", "Consumer Mandate (edited)");
    cy.dataCy("save-button").click();
    cy.wait("@updateMandate").then(({ request }) => {
      const body = (typeof request.body === "string" ? JSON.parse(request.body) : request.body) as Mandate;
      expect(body).not.to.have.property("consumers");
    });
    cy.get("@getMachineClients.all").should("have.length", 0);
  });
});

describe("Mandate with a file type in upper case", () => {
  // A stored format keeps the casing it was saved with. Entering the same format again must not add a second
  // entry for it, since a delivery is matched against both alike.
  const mandateWithUpperCaseFileType: Mandate = {
    id: 9998,
    name: { de: "Upper Case Mandate" },
    description: { de: "Upper Case Mandate Description" },
    isPublic: false,
    stacAccess: "adminsOnly",
    allowDelivery: true,
    fileTypes: [".XTF"],
    coordinates: [
      { x: 7.3, y: 47.13 },
      { x: 8.05, y: 47.46 },
    ],
    organisations: [],
    consumers: [],
    deliveries: [],
    metadataFields: [],
    evaluatePrecursorDelivery: "optional",
    evaluatePartial: "required",
    evaluateComment: "notEvaluated",
    pipelineId: "valid-pipeline",
  };

  beforeEach(() => {
    loginAsAdmin();
    cy.intercept("GET", "/api/v1/pipeline", {
      statusCode: 200,
      body: {
        pipelines: [{ id: "valid-pipeline", displayName: { de: "Gültige Pipeline", en: "Valid Pipeline" } }],
        reactionSets: [],
      } satisfies AvailablePipelinesResponse,
    }).as("getPipelines");
    cy.intercept("GET", "/api/v1/mandate/9998", { statusCode: 200, body: mandateWithUpperCaseFileType }).as(
      "getMandate",
    );
  });

  it("keeps a stored format as one entry when it is entered again", () => {
    cy.visit("/admin/mandates/9998");
    cy.wait("@getMandate");
    cy.wait("@getPipelines");

    evaluateChipInput("fileTypes", [".XTF"]);

    setChipInput("fileTypes", "xtf");
    evaluateChipInput("fileTypes", [".XTF"]);

    // Nothing was added, so the form must not count as changed either.
    cy.dataCy("reset-button").should("be.disabled");
  });
});

describe("Mandate with a reaction set", () => {
  // The definition of the dev stack has no reaction sets and its delete window never closes, so both are stubbed.
  const availablePipelines: AvailablePipelinesResponse = {
    pipelines: [{ id: "valid-pipeline", displayName: { de: "Gültige Pipeline", en: "Valid Pipeline" } }],
    reactionSets: [
      { id: "ablage", displayName: { de: "Ablage", en: "File drop" }, mandateFields: [] },
      {
        id: "ablage_pro_mandat",
        displayName: { de: "Ablage pro Mandat", en: "File drop per mandate" },
        mandateFields: [
          {
            reactionId: "ablage_pro_mandat",
            reactionDisplayName: { de: "Ablage", en: "File drop" },
            key: "subfolder",
            displayName: { de: "Unterordner der Ablage", en: "Subfolder of the file drop" },
            type: MandateValueType.Text,
            required: true,
          },
          {
            reactionId: "ablage_pro_mandat",
            reactionDisplayName: { de: "Ablage", en: "File drop" },
            key: "recipients",
            displayName: { de: "Empfänger", en: "Recipients" },
            type: MandateValueType.TextList,
            required: false,
          },
          {
            reactionId: "ablage_pro_mandat",
            reactionDisplayName: { de: "Ablage", en: "File drop" },
            key: "copyToSupplier",
            displayName: { de: "Lieferant ins To", en: "Deliverer in To" },
            type: MandateValueType.Switch,
            required: false,
          },
        ],
      },
    ],
  };
  const mandateWithReactionSet: Mandate = {
    id: 9995,
    name: { de: "Reaction Set Mandate" },
    description: { de: "Reaction Set Mandate Description" },
    isPublic: false,
    stacAccess: "adminsOnly",
    allowDelivery: true,
    fileTypes: [".xtf"],
    coordinates: [
      { x: 7.3, y: 47.13 },
      { x: 8.05, y: 47.46 },
    ],
    organisations: [],
    consumers: [],
    deliveries: [],
    metadataFields: [],
    evaluatePrecursorDelivery: "optional",
    evaluatePartial: "required",
    evaluateComment: "notEvaluated",
    pipelineId: "valid-pipeline",
    reactionSetId: "ablage_pro_mandat",
    reactionSetValues: { ablage_pro_mandat: { subfolder: "kanton-a" } },
  };

  const stubCapabilities = (reactionSetsEnabled: boolean) =>
    cy.intercept("GET", "/api/v1/capabilities", {
      statusCode: 200,
      body: {
        machineDeliveryEnabled: false,
        hasMachineClients: false,
        reactionSetsEnabled,
        refMappingEnabled: false,
      } satisfies CapabilitiesResponse,
    });

  const savedMandate = () =>
    cy.wait("@updateMandate").then(({ request }) => {
      return (typeof request.body === "string" ? JSON.parse(request.body) : request.body) as Mandate;
    });

  beforeEach(() => {
    loginAsAdmin();
    cy.intercept("GET", "/api/v1/pipeline", { statusCode: 200, body: availablePipelines }).as("getPipelines");
    cy.intercept("GET", "/api/v1/mandate/9995", { statusCode: 200, body: mandateWithReactionSet }).as("getMandate");
    cy.intercept("PUT", "/api/v1/mandate", req => req.reply({ statusCode: 200, body: req.body })).as("updateMandate");
  });

  it("shows the values the chosen set asks for and saves them", () => {
    stubCapabilities(true);

    cy.visit("/admin/mandates/9995");
    cy.wait("@getMandate");
    cy.wait("@getPipelines");

    // The values are grouped under the name of their reaction.
    cy.contains("h4", /^File drop$/).should("be.visible");
    evaluateInput("reactionSetValues.ablage_pro_mandat.subfolder", "kanton-a");
    setInput("reactionSetValues.ablage_pro_mandat.subfolder", "kanton-b");
    setChipInput("reactionSetValues.ablage_pro_mandat.recipients", "someone@example.com");
    evaluateCheckbox("reactionSetValues.ablage_pro_mandat.copyToSupplier", false);
    toggleCheckbox("reactionSetValues.ablage_pro_mandat.copyToSupplier");

    cy.dataCy("save-button").click();
    savedMandate().then(body => {
      expect(body.reactionSetId).to.equal("ablage_pro_mandat");
      expect(body.reactionSetValues).to.deep.equal({
        ablage_pro_mandat: { subfolder: "kanton-b", recipients: ["someone@example.com"], copyToSupplier: true },
      });
    });
  });

  it("takes in an address typed without confirming it once the field loses focus", () => {
    stubCapabilities(true);

    cy.visit("/admin/mandates/9995");
    cy.wait("@getMandate");
    cy.wait("@getPipelines");

    cy.dataCy("reactionSetValues.ablage_pro_mandat.recipients-formChipInput").find("input").type("someone@example.com");
    cy.dataCy("reactionSetValues.ablage_pro_mandat.recipients-formChipInput").find("input").blur();
    evaluateChipInput("reactionSetValues.ablage_pro_mandat.recipients", ["someone@example.com"]);

    cy.dataCy("save-button").should("be.enabled").click();
    savedMandate().then(body => {
      expect(body.reactionSetValues?.ablage_pro_mandat?.recipients).to.deep.equal(["someone@example.com"]);
    });
  });

  it("refuses to save the set without a value it requires", () => {
    stubCapabilities(true);
    cy.intercept("GET", "/api/v1/mandate/9995", {
      statusCode: 200,
      body: { ...mandateWithReactionSet, reactionSetId: null, reactionSetValues: {} },
    }).as("getMandate");

    cy.visit("/admin/mandates/9995");
    cy.wait("@getMandate");
    cy.wait("@getPipelines");

    // The first entry clears the choice, the last is the set that asks for a subfolder. An untouched field shows no
    // error yet, the first save checks every field.
    setSelect("reactionSetId", 2, 3);
    hasError("reactionSetValues.ablage_pro_mandat.subfolder", false);
    cy.dataCy("save-button").click();
    hasError("reactionSetValues.ablage_pro_mandat.subfolder", true);
    cy.dataCy("save-button").should("be.disabled");
    cy.get("@updateMandate.all").should("have.length", 0);

    setInput("reactionSetValues.ablage_pro_mandat.subfolder", "kanton-a");
    hasError("reactionSetValues.ablage_pro_mandat.subfolder", false);
    cy.dataCy("save-button").should("be.enabled").click();
    savedMandate().then(body => {
      expect(body.reactionSetValues?.ablage_pro_mandat?.subfolder).to.equal("kanton-a");
    });
  });

  it("saves a set that asks the mandate for no values", () => {
    stubCapabilities(true);
    cy.intercept("GET", "/api/v1/mandate/9995", {
      statusCode: 200,
      body: { ...mandateWithReactionSet, reactionSetId: null, reactionSetValues: {} },
    }).as("getMandate");

    cy.visit("/admin/mandates/9995");
    cy.wait("@getMandate");
    cy.wait("@getPipelines");

    // The second entry is the set without values. The server keeps the stored set when the values are left out.
    setSelect("reactionSetId", 1, 3);
    cy.dataCy("save-button").click();
    savedMandate().then(body => {
      expect(body.reactionSetId).to.equal("ablage");
      expect(body.reactionSetValues).to.deep.equal({});
    });
  });

  it("removes the set with its values when none is chosen", () => {
    stubCapabilities(true);

    cy.visit("/admin/mandates/9995");
    cy.wait("@getMandate");
    cy.wait("@getPipelines");

    // The first entry clears the choice, the other two are the sets.
    setSelect("reactionSetId", 0, 3);
    cy.dataCy("reactionSetValues.ablage_pro_mandat.subfolder-formInput").should("not.exist");

    cy.dataCy("save-button").click();
    savedMandate().then(body => {
      expect(body.reactionSetId).to.equal(null);
      expect(body.reactionSetValues).to.deep.equal({});
    });
  });

  it("hides the reactions while the delete window never closes", () => {
    stubCapabilities(false);
    cy.intercept("GET", "/api/v1/mandate/9995", {
      statusCode: 200,
      body: { ...mandateWithReactionSet, reactionSetId: null, reactionSetValues: {} },
    }).as("getMandate");

    cy.visit("/admin/mandates/9995");
    cy.wait("@getMandate");
    cy.wait("@getPipelines");

    cy.dataCy("stacAccess-formSelect").should("exist");
    cy.dataCy("reactionSetId-formSelect").should("not.exist");
    cy.contains("h3", "Reactions").should("not.exist");
  });

  it("hides the reactions when the definition has no sets", () => {
    stubCapabilities(true);
    cy.intercept("GET", "/api/v1/pipeline", {
      statusCode: 200,
      body: { ...availablePipelines, reactionSets: [] },
    }).as("getPipelines");
    cy.intercept("GET", "/api/v1/mandate/9995", {
      statusCode: 200,
      body: { ...mandateWithReactionSet, reactionSetId: null, reactionSetValues: {} },
    }).as("getMandate");

    cy.visit("/admin/mandates/9995");
    cy.wait("@getMandate");
    cy.wait("@getPipelines");

    cy.dataCy("stacAccess-formSelect").should("exist");
    cy.dataCy("reactionSetId-formSelect").should("not.exist");
  });
});

describe("Mandate with metadata fields", () => {
  const projectNumber: MetadataField = {
    id: "project_number",
    title: { de: "Projektnummer", en: "Project number" },
    type: "text",
    evaluation: "required",
  };
  const responsible: MetadataField = {
    id: "responsible",
    title: { de: "Zuständig", en: "Responsible" },
    type: "selection",
    evaluation: "optional",
    options: [
      { id: "canton", title: { de: "Kanton", en: "Canton" } },
      { id: "municipality", title: { de: "Gemeinde", en: "Municipality" } },
    ],
  };
  const mandateWithMetadataFields: Mandate = {
    id: 9994,
    name: { de: "Metadata Mandate" },
    description: { de: "Metadata Mandate Description" },
    isPublic: false,
    stacAccess: "adminsOnly",
    allowDelivery: true,
    fileTypes: [".xtf"],
    coordinates: [
      { x: 7.3, y: 47.13 },
      { x: 8.05, y: 47.46 },
    ],
    organisations: [],
    consumers: [],
    deliveries: [],
    metadataFields: [projectNumber, responsible],
    evaluatePrecursorDelivery: "optional",
    evaluatePartial: "required",
    evaluateComment: "notEvaluated",
    pipelineId: "valid-pipeline",
  };

  const openMandateWith = (metadataFields: MetadataField[]) => {
    cy.intercept("GET", "/api/v1/mandate/9994", {
      statusCode: 200,
      body: { ...mandateWithMetadataFields, metadataFields },
    }).as("getMandate");
    cy.visit("/admin/mandates/9994");
    cy.wait("@getMandate");
    cy.wait("@getPipelines");
  };

  const savedMandate = () =>
    cy.wait("@updateMandate").then(({ request }) => {
      // The intercepted body is parsed JSON, which carries no type of its own.
      return (typeof request.body === "string" ? JSON.parse(request.body) : request.body) as Mandate;
    });

  beforeEach(() => {
    loginAsAdmin();
    cy.intercept("GET", "/api/v1/pipeline", {
      statusCode: 200,
      body: {
        pipelines: [{ id: "valid-pipeline", displayName: { de: "Gültige Pipeline", en: "Valid Pipeline" } }],
        reactionSets: [],
      } satisfies AvailablePipelinesResponse,
    }).as("getPipelines");
    cy.intercept("PUT", "/api/v1/mandate", req => req.reply({ statusCode: 200, body: req.body })).as("updateMandate");
  });

  const fieldButtons = () => cy.dataCy("metadataFields-list").find("button");

  const fieldTexts = (index: number) =>
    fieldButtons()
      .eq(index)
      .find(".MuiTypography-root")
      .then(texts => Cypress._.map(texts, "innerText"));

  const openFieldDialog = (index: number) => {
    fieldButtons().eq(index).click();
    cy.dataCy("metadataFieldDialog").should("exist");
  };

  const applyDialog = () => {
    cy.dataCy("apply-button").click();
    cy.dataCy("metadataFieldDialog").should("not.exist");
  };

  // A message under an input can wrap to two lines, where setInput would click into the message instead of the input.
  const retype = (fieldName: string, value: string) =>
    cy.dataCy(`${fieldName}-formInput`).find("input").clear().type(value);

  const message = (fieldName: string) => cy.dataCy(`${fieldName}-formInput`).find(".MuiFormHelperText-root");

  it("adds metadata fields to a mandate", () => {
    openMandateWith([]);
    cy.dataCy("metadataFieldsNone").should("have.text", "No additional fields have been added yet.");

    cy.dataCy("addMetadataField-button").click();
    cy.dataCy("metadataFieldDialog").should("contain", "New field");
    cy.dataCy("metadataFieldDialog-language-tab-de").click();
    setInput("metadataFields.0.id", "project_number");
    setInput("metadataFields.0.title.de", "Projektnummer");
    toggleCheckbox("metadataFields.0.evaluation");
    applyDialog();

    cy.dataCy("addMetadataField-button").click();
    cy.dataCy("metadataFieldDialog-language-tab-de").click();
    setInput("metadataFields.1.id", "responsible");
    setInput("metadataFields.1.title.de", "Zuständig");
    // A selection starts with the inputs of its first option, which cannot be removed while it is the only one.
    setSelect("metadataFields.1.type", 2, 6);
    cy.dataCy("metadataFields.1.type-formSelect").find(".MuiFormHelperText-root").should("not.exist");
    cy.dataCy("removeMetadataFieldOption-button").should("be.disabled");
    setInput("metadataFields.1.options.0.id", "canton");
    setInput("metadataFields.1.options.0.title.de", "Kanton");
    applyDialog();

    cy.dataCy("metadataFieldsNone").should("not.exist");
    fieldButtons().should("have.length", 2);
    cy.dataCy("save-button").should("be.enabled").click();
    savedMandate().then(body => {
      expect(body.metadataFields).to.deep.equal([
        {
          id: "project_number",
          title: { de: "Projektnummer", en: "", fr: "", it: "" },
          type: "text",
          evaluation: "required",
        },
        {
          id: "responsible",
          title: { de: "Zuständig", en: "", fr: "", it: "" },
          type: "selection",
          evaluation: "optional",
          options: [{ id: "canton", title: { de: "Kanton", en: "", fr: "", it: "" } }],
        },
      ]);
    });
  });

  it("lists the metadata fields and opens one unchanged", () => {
    openMandateWith([projectNumber, responsible]);

    fieldTexts(0).should("deep.equal", ["Project number", "Text", "Required"]);
    fieldTexts(1).should("deep.equal", ["Responsible", "Selection, 2 options"]);
    cy.dataCy("reset-button").should("be.disabled");
    cy.dataCy("save-button").should("be.disabled");

    // A click on the field opens it, a click beside the dialog keeps it open, and cancelling leaves the form as it was.
    openFieldDialog(1);
    cy.dataCy("metadataFieldDialog").should("contain", "Field “responsible”");
    evaluateSelect("metadataFields.1.type", "selection");
    evaluateInput("metadataFields.1.options.1.id", "municipality");
    setInput("metadataFields.1.title.en", "Contact");
    cy.get(".MuiDialog-container").click("topLeft");
    evaluateInput("metadataFields.1.title.en", "Contact");
    cy.dataCy("cancel-button").click();
    cy.dataCy("metadataFieldDialog").should("not.exist");
    fieldTexts(1).should("deep.equal", ["Responsible", "Selection, 2 options"]);
    cy.dataCy("save-button").should("be.disabled");

    // Applying changes the form, and resetting it brings the loaded field back.
    openFieldDialog(0);
    evaluateCheckbox("metadataFields.0.evaluation", true);
    toggleCheckbox("metadataFields.0.evaluation");
    applyDialog();
    fieldTexts(0).should("deep.equal", ["Project number", "Text"]);
    cy.dataCy("save-button").should("be.enabled");
    cy.dataCy("reset-button").should("be.enabled").click();
    fieldTexts(0).should("deep.equal", ["Project number", "Text", "Required"]);
    cy.dataCy("reset-button").should("be.disabled");
    cy.dataCy("save-button").should("be.disabled");
  });

  it("names the dialog, the fields and their buttons for assistive technology", () => {
    openMandateWith([projectNumber, responsible]);

    cy.dataCy("language-tabs").should("have.attr", "aria-label", "Input language of name and description");
    // A field is a native button named by its title and type that opens a dialog, so the browser opens it from the
    // keyboard as well, which the simulated keys of Cypress do not reach. Its title shows in full on hover, where the
    // button cuts it off.
    fieldButtons().eq(1).find(".MuiTypography-root").first().should("have.attr", "title", "Responsible");
    fieldButtons()
      .eq(1)
      .should("contain", "Responsible")
      .and("have.attr", "aria-haspopup", "dialog")
      .and("match", "button")
      .click();
    cy.dataCy("metadataFieldDialog")
      .find('[role="dialog"]')
      .invoke("attr", "aria-labelledby")
      .then(id => {
        cy.get(`#${id}`).should("have.text", "Field “responsible”");
      });
    cy.dataCy("metadataFieldDialog-language-tabs").should(
      "have.attr",
      "aria-label",
      "Input language of the additional fields",
    );
    cy.get('[role="group"][aria-label="Option 2"]').dataCy("metadataFields.1.options.1.id-formInput").should("exist");
    cy.dataCy("removeMetadataFieldOption-button").eq(1).should("have.attr", "aria-label", "Remove option 2 of field 2");

    // Removing the last option hands the focus to the option before it.
    cy.dataCy("removeMetadataFieldOption-button").eq(1).click();
    cy.dataCy("metadataFields.1.options.0.id-formInput").find("input").should("have.focus").and("have.value", "canton");
  });

  it("switches the language of the titles apart from the general data", () => {
    openMandateWith([projectNumber]);

    setFormLanguage("de");
    openFieldDialog(0);
    cy.dataCy("metadataFields.0.title.en-formInput").should("be.visible");
    cy.dataCy("metadataFieldDialog-language-tab-it").click();
    cy.dataCy("metadataFields.0.title.it-formInput").should("be.visible");
    cy.dataCy("metadataFields.0.title.en-formInput").should("not.be.visible");
    cy.dataCy("cancel-button").click();
    cy.dataCy("name.de-formInput").should("be.visible");
  });

  it("saves a former selection without its options", () => {
    openMandateWith([responsible]);
    openFieldDialog(0);

    // An option left empty marks its id as required. Once the options are gone, that must not block applying.
    cy.dataCy("addMetadataFieldOption-button").click();
    cy.dataCy("metadataFields.0.options.2.id-formInput").find("input").blur();
    hasError("metadataFields.0.options.2.id");
    setSelect("metadataFields.0.type", 0, 6);
    cy.dataCy("metadataFields.0.options.0.id-formInput").should("not.exist");
    applyDialog();

    cy.dataCy("save-button").should("be.enabled").click();
    savedMandate().then(body => {
      expect(body.metadataFields[0].type).to.equal("text");
      expect(body.metadataFields[0]).not.to.have.property("options");
    });
  });

  it("starts new options empty in every language", () => {
    openMandateWith([responsible]);

    // Switching back to a selection drops the loaded options for one empty option.
    openFieldDialog(0);
    setSelect("metadataFields.0.type", 0, 6);
    setSelect("metadataFields.0.type", 2, 6);
    evaluateInput("metadataFields.0.options.0.id", "");
    ["de", "en", "fr", "it"].forEach(language => evaluateInput(`metadataFields.0.options.0.title.${language}`, ""));
    cy.dataCy("metadataFields.0.options.1.id-formInput").should("not.exist");
    cy.dataCy("cancel-button").click();

    // An option added in place of a removed one shows nothing of it either.
    openFieldDialog(0);
    cy.dataCy("removeMetadataFieldOption-button").eq(1).click();
    cy.dataCy("addMetadataFieldOption-button").click();
    evaluateInput("metadataFields.0.options.1.id", "");
    ["de", "en", "fr", "it"].forEach(language => evaluateInput(`metadataFields.0.options.1.title.${language}`, ""));
  });

  it("refuses an id that does not start with a letter or is reserved", () => {
    openMandateWith([]);

    cy.dataCy("addMetadataField-button").click();
    setInput("metadataFields.0.title.en", "Abc");
    setInput("metadataFields.0.id", "1abc");
    hasError("metadataFields.0.id");
    cy.dataCy("apply-button").should("be.disabled");

    retype("metadataFields.0.id", "abc1");
    hasError("metadataFields.0.id", false);
    cy.dataCy("apply-button").should("be.enabled");

    // react-hook-form refuses the word as a path segment, so the delivery form could not hold its value.
    retype("metadataFields.0.id", "constructor");
    hasError("metadataFields.0.id");
    message("metadataFields.0.id").should("contain", "constructor and prototype are reserved");
  });

  it("refuses a field id or an option id that is already taken", () => {
    openMandateWith([responsible]);

    // A new field is checked against the fields already there.
    cy.dataCy("addMetadataField-button").click();
    setInput("metadataFields.1.title.en", "Contact");
    setInput("metadataFields.1.id", "responsible");
    hasError("metadataFields.1.id");
    cy.dataCy("apply-button").should("be.disabled");
    setInput("metadataFields.1.id", "contact");
    hasError("metadataFields.1.id", false);
    applyDialog();
    fieldButtons().should("have.length", 2);

    // An option id only has to be unique within its field. Removing the duplicate checks the remaining ids again.
    openFieldDialog(0);
    cy.dataCy("addMetadataFieldOption-button").click();
    setInput("metadataFields.0.options.2.id", "canton");
    hasError("metadataFields.0.options.0.id");
    hasError("metadataFields.0.options.2.id");
    // Leaving the input starts an asynchronous check. A browser finishes it before the next input event, but Cypress
    // could click first, and the late check would mark the removed option again.
    cy.dataCy("metadataFields.0.options.2.id-formInput").find("input").blur();
    cy.wait(0);
    cy.dataCy("removeMetadataFieldOption-button").eq(2).click();
    hasError("metadataFields.0.options.0.id", false);
    applyDialog();
  });

  it("refuses a field title that reads the same as another field's in some language", () => {
    openMandateWith([projectNumber, responsible]);
    const conflict = "In FR, the title reads the same as for field “responsible”.";

    // The French title of the new field meets the English one that the existing field shows in French as well.
    cy.dataCy("addMetadataField-button").click();
    setInput("metadataFields.2.id", "contact");
    cy.dataCy("metadataFieldDialog-language-tab-de").click();
    setInput("metadataFields.2.title.de", "Kontakt");
    cy.dataCy("metadataFieldDialog-language-tab-fr").click();
    setInput("metadataFields.2.title.fr", "Responsible");
    message("metadataFields.2.title.fr").should("have.text", conflict);
    cy.dataCy("apply-button").should("be.disabled");

    // Every language shows the conflict until the title is changed.
    cy.dataCy("metadataFieldDialog-language-tab-de").click();
    message("metadataFields.2.title.de").should("have.text", conflict);
    cy.dataCy("metadataFieldDialog-language-tab-fr").click();
    message("metadataFields.2.title.fr").should("have.text", conflict);
    retype("metadataFields.2.title.fr", "Responsable");
    hasError("metadataFields.2.title.fr", false);
    hasError("metadataFields.2.title.de", false);
    applyDialog();
    fieldButtons().should("have.length", 3);
  });

  it("refuses two options of a field with the same title", () => {
    openMandateWith([responsible]);
    openFieldDialog(0);

    // Both options show the conflict, and changing one of them clears it on both.
    setInput("metadataFields.0.options.1.title.en", "Canton");
    message("metadataFields.0.options.0.title.en").should(
      "have.text",
      "In EN, the title reads the same as for option 2.",
    );
    message("metadataFields.0.options.1.title.en").should(
      "have.text",
      "In EN, the title reads the same as for option 1.",
    );
    cy.dataCy("apply-button").should("be.disabled");

    retype("metadataFields.0.options.1.title.en", "Municipality");
    hasError("metadataFields.0.options.0.title.en", false);
    hasError("metadataFields.0.options.1.title.en", false);
    applyDialog();
  });

  it("deletes a field from its dialog", () => {
    openMandateWith([projectNumber, responsible]);

    // A new field has nothing to delete yet.
    cy.dataCy("addMetadataField-button").click();
    cy.dataCy("delete-button").should("not.exist");
    cy.dataCy("cancel-button").click();

    openFieldDialog(0);
    cy.dataCy("delete-button").click();
    cy.dataCy("metadataFieldDialog").should("not.exist");
    fieldButtons().should("have.length", 1).and("contain", "Responsible");
    cy.dataCy("save-button").should("be.enabled").click();
    savedMandate().then(body => {
      expect(body.metadataFields.map(field => field.id)).to.deep.equal(["responsible"]);
    });
  });
});
