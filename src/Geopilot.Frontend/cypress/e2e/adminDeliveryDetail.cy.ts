import type { DeliveryDetailResponse, DeliveryPageResponse, DeliveryReactionResponse } from "@/api/generated";
import { FieldEvaluationType, MetadataFieldType, ReactionKind, ReactionState } from "@/api/generated";
import { stubCapabilities } from "./helpers/adminHelpers";
import { closeAlert, getTableRowThatContains, loginAsAdmin } from "./helpers/appHelpers";
import { holdAnswersUntilClock, tickUntil } from "./helpers/clockHelpers";
import { handlePrompt } from "./helpers/promptHelpers";

describe("Admin delivery detail", () => {
  // The seeded deliveries have no reactions, so the delivery is stubbed.
  const transfer = (
    state: ReactionState,
    details: Partial<DeliveryReactionResponse> = {},
  ): DeliveryReactionResponse => ({
    reactionId: "ablage",
    displayName: { de: "Ablage", en: "File drop" },
    kind: ReactionKind.Transfer,
    state,
    attempts: 1,
    ...details,
  });
  const infoMail = (
    state: ReactionState,
    details: Partial<DeliveryReactionResponse> = {},
  ): DeliveryReactionResponse => ({
    reactionId: "info_mail",
    displayName: { de: "Info-Mail", en: "Info mail" },
    kind: ReactionKind.Notification,
    state,
    attempts: 0,
    ...details,
  });
  const delivery = (
    id: number,
    reactions: DeliveryReactionResponse[],
    details: Partial<DeliveryDetailResponse> = {},
  ): DeliveryDetailResponse => ({
    id,
    date: "2026-10-23T08:00:00Z",
    mandate: { id: 1, name: { de: "Mandat", en: "Mandate" } },
    deliveredByName: "Kelvin Spencer",
    deliveredByUserId: 7,
    jobId: "3f2a9c1e-6b7d-4e58-9a0b-2c4d6e8f1a3b",
    files: [
      { id: 41, fileName: "strassen.xtf" },
      { id: 42, fileName: "errorLog.log" },
    ],
    comment: "Second delivery with the corrected profiles",
    metadata: [],
    reactions,
    ...details,
  });

  const visit = (detail: DeliveryDetailResponse) => {
    cy.intercept("GET", `/api/v1/delivery/${detail.id}`, { statusCode: 200, body: detail }).as("delivery");
    loginAsAdmin();
    cy.visit(`/admin/deliveries/${detail.id}`);
    cy.wait("@delivery");
  };

  const transferState = (state: string) =>
    getTableRowThatContains("reactions-table", "ablage").find(`[data-cy="reactionState-${state}"]`);

  interface LateAnswer {
    /** Set by the test: the next load waits for `release`, as if its answer took long to arrive. */
    armed: boolean;
    state: "none" | "held" | "answered";
    release: () => void;
    /** Called by the intercept for each load; tells whether it held this one. */
    hold: () => Promise<boolean>;
  }

  const lateAnswer = (): LateAnswer => {
    let release: () => void = () => undefined;
    const released = new Promise<void>(resolve => {
      release = resolve;
    });
    const late: LateAnswer = {
      armed: false,
      state: "none",
      release: () => release(),
      hold: async () => {
        if (!late.armed) {
          return false;
        }
        late.armed = false;
        late.state = "held";
        await released;
        late.state = "answered";
        return true;
      },
    };
    return late;
  };

  // Lets the page take an answer that just arrived.
  const awaitTheLateAnswer = (late: LateAnswer) => {
    cy.then(() => late.release());
    cy.wrap(null).should(() => expect(late.state, "late answer").to.equal("answered"));
    cy.wait(400);
  };

  it("sums up a forwarded delivery with links to its files and its STAC item", () => {
    visit(
      delivery(9001, [transfer(ReactionState.Done, { finishedAt: "2026-10-23T08:05:00Z" })], {
        precursorDelivery: { id: 9000, date: "2026-10-20T08:00:00Z" },
        partial: false,
        stacItem: { collectionId: "coll_1", itemId: "item_9001" },
      }),
    );

    cy.dataCy("summary-deliveredBy").find('a[href="/admin/users/7"]').should("contain", "Kelvin Spencer");
    cy.dataCy("summary-mandate").find('a[href="/admin/mandates/1"]').should("contain", "Mandate");
    cy.dataCy("summary-precursor").find('a[href="/admin/deliveries/9000"]').should("contain", "9000");
    cy.dataCy("summary-partialDelivery").should("contain", "No");
    cy.dataCy("summary-files").find('a[href="/api/v1/delivery/assets/41"]').should("contain", "strassen.xtf");
    cy.dataCy("summary-stacBrowser")
      .find('a[href="/browser/stac/collections/coll_1/items/item_9001"]')
      .should("contain", "item_9001");
    cy.dataCy("summary-comment").should("contain", "Second delivery with the corrected profiles");
    getTableRowThatContains("reactions-table", "ablage").should("contain", "File drop").and("contain", "Ended");
    cy.dataCy("retryReaction").should("not.exist");

    // The column of the reset button has no heading, so it leaves no empty column header to announce.
    cy.dataCy("reactions-table")
      .find("thead th")
      .each(header => expect(header.text().trim()).not.to.equal(""));
  });

  it("says why the name of a machine client is no link once machine delivery is turned off", () => {
    stubCapabilities({ machineDeliveryEnabled: false, hasMachineClients: true });
    visit(delivery(9005, [], { deliveredByName: "Lieferroboter", deliveredByUserId: null, deliveredByClientId: 3 }));

    cy.dataCy("summary-deliveredBy")
      .find('[data-cy="userOrClient-machineClient"]')
      .should("contain", "Lieferroboter (machine delivery turned off)")
      .find("svg title")
      .should("have.text", "Machine client");
    cy.dataCy("summary-deliveredBy").find("a").should("not.exist");
  });

  it("adds no hint to the name of a machine client where the capabilities could not be read", () => {
    // What the page gets where the capabilities cannot be read.
    stubCapabilities({ machineDeliveryEnabled: false, hasMachineClients: false });
    visit(delivery(9005, [], { deliveredByName: "Lieferroboter", deliveredByUserId: null, deliveredByClientId: 3 }));

    cy.dataCy("summary-deliveredBy")
      .should("contain", "Lieferroboter")
      .and("not.contain", "machine delivery turned off");
  });

  it("links neither the files nor the STAC item before the delivery is forwarded", () => {
    visit(delivery(9003, [transfer(ReactionState.Pending, { attempts: 0, nextAttemptAt: "2026-10-23T22:00:00Z" })]));

    cy.dataCy("summary-files").should("contain", "strassen.xtf").find("a").should("not.exist");
    cy.dataCy("summary-stacBrowser").should("contain", "Only available once the delivery is forwarded");
    cy.dataCy("summary-precursor").should("not.exist");
    cy.dataCy("summary-partialDelivery").should("not.exist");
    getTableRowThatContains("reactions-table", "ablage").should("contain", "Waits until");
    transferState("pending").should("contain", "Pending");
  });

  it("shows a reaction whose attempt failed as retrying until its next attempt", () => {
    visit(
      delivery(9003, [
        transfer(ReactionState.Pending, {
          attempts: 2,
          nextAttemptAt: "2026-10-23T08:30:00Z",
          message: { en: "The target did not answer." },
        }),
      ]),
    );

    transferState("retrying").should("contain", "Retrying");
    getTableRowThatContains("reactions-table", "ablage")
      .should("contain", "Next attempt")
      .and("contain", "The target did not answer.");
  });

  it("shows that the notifications wait for the forwarding", () => {
    visit(
      delivery(9002, [
        transfer(ReactionState.Error, { attempts: 7, message: { en: "The base directory <drop> does not exist." } }),
        infoMail(ReactionState.Pending, { nextAttemptAt: "2026-10-23T08:02:00Z" }),
      ]),
    );

    getTableRowThatContains("reactions-table", "info_mail").should("contain", "Waits for the forwarding");
  });

  it("retries a reaction that gave up", () => {
    visit(
      delivery(9002, [
        // A reaction the definition no longer has comes without a name.
        transfer(ReactionState.Error, {
          displayName: null,
          attempts: 7,
          message: {
            de: "Das Basisverzeichnis <drop> existiert nicht.",
            en: "The base directory <drop> does not exist.",
          },
        }),
      ]),
    );
    cy.intercept("POST", "/api/v1/delivery/9002/reactions/ablage/reset", { statusCode: 204 }).as("retry");

    getTableRowThatContains("reactions-table", "ablage")
      .should("not.contain", "File drop")
      .and("contain", "does not exist")
      .find('[data-cy="retryReaction"]')
      .click();

    cy.wait("@retry");
    cy.wait("@delivery");
  });

  it("loads the delivery again only while a reaction waits or runs", () => {
    // The answer follows the test: the transfer failed, then it waits after the retry, then it is done.
    let answer: "failed" | "waiting" | "done" = "failed";
    const answers = { failed: 0, waiting: 0, done: 0 };
    const states = { failed: ReactionState.Error, waiting: ReactionState.Pending, done: ReactionState.Done };
    const startClock = holdAnswersUntilClock({ method: "GET", pathname: "/api/v1/delivery/9002" }, request => {
      answers[answer]++;
      // A reset starts the count of attempts over.
      request.reply(delivery(9002, [transfer(states[answer], answer === "waiting" ? { attempts: 0 } : {})]));
    });
    cy.intercept("POST", "/api/v1/delivery/9002/reactions/ablage/reset", { statusCode: 204 }).as("retry");
    // Any further load would now show the transfer waiting, so a minute without one shows that none happened.
    const passAMinuteWithoutLoading = (state: string) => {
      let loadsBefore = 0;
      cy.then(() => {
        answer = "waiting";
        loadsBefore = answers.waiting;
      });
      cy.clock().then(clock => clock.tick(60_000));
      // The page asks right away if a timer ran out, so a moment of real time lets a request arrive.
      cy.wait(400);
      cy.then(() => expect(answers.waiting, "loads while no reaction waits or runs").to.equal(loadsBefore));
      transferState(state).should("exist");
    };
    loginAsAdmin();
    cy.visit("/admin/deliveries/9002");
    startClock();
    transferState("error").should("exist");

    // A failed reaction stays so until an admin resets it.
    passAMinuteWithoutLoading("error");

    getTableRowThatContains("reactions-table", "ablage").find('[data-cy="retryReaction"]').click();
    cy.wait("@retry");
    transferState("pending").should("exist");

    cy.then(() => {
      answer = "done";
    });
    tickUntil(() => expect(answers.done, "loads while the reaction waits").to.be.greaterThan(0));
    transferState("done").should("exist");

    passAMinuteWithoutLoading("done");
  });

  it("keeps showing the precursor when the delivery opened before answers late", () => {
    const late = lateAnswer();
    const startClock = holdAnswersUntilClock({ method: "GET", pathname: "/api/v1/delivery/9002" }, async request => {
      await late.hold();
      request.reply(
        delivery(9002, [transfer(ReactionState.Pending, { attempts: 0 })], {
          precursorDelivery: { id: 9001, date: "2026-10-20T08:00:00Z" },
        }),
      );
    });
    cy.intercept("GET", "/api/v1/delivery/9001", delivery(9001, [transfer(ReactionState.Done)])).as("precursor");
    loginAsAdmin();
    cy.visit("/admin/deliveries/9002");
    startClock();
    transferState("pending").should("exist");

    // The admin opens the precursor while the delivery loads again.
    cy.then(() => {
      late.armed = true;
    });
    tickUntil(() => expect(late.state, "load on its way").to.equal("held"));
    cy.dataCy("summary-precursor").find("a").click();
    cy.wait("@precursor");
    transferState("done").should("exist");

    awaitTheLateAnswer(late);
    transferState("done").should("exist");
  });

  it("keeps showing the precursor when the load after a retry answers late", () => {
    const late = lateAnswer();
    cy.intercept("GET", "/api/v1/delivery/9002", async request => {
      await late.hold();
      request.reply(
        delivery(9002, [transfer(ReactionState.Error, { attempts: 7 })], {
          precursorDelivery: { id: 9001, date: "2026-10-20T08:00:00Z" },
        }),
      );
    });
    cy.intercept("POST", "/api/v1/delivery/9002/reactions/ablage/reset", { statusCode: 204 }).as("retry");
    cy.intercept("GET", "/api/v1/delivery/9001", delivery(9001, [transfer(ReactionState.Done)])).as("precursor");
    loginAsAdmin();
    cy.visit("/admin/deliveries/9002");
    transferState("error").should("exist");

    // The admin opens the precursor while the delivery loads after the retry.
    cy.then(() => {
      late.armed = true;
    });
    getTableRowThatContains("reactions-table", "ablage").find('[data-cy="retryReaction"]').click();
    cy.wait("@retry");
    cy.wrap(null).should(() => expect(late.state, "load on its way").to.equal("held"));
    cy.dataCy("summary-precursor").find("a").click();
    cy.wait("@precursor");
    transferState("done").should("exist");

    awaitTheLateAnswer(late);
    transferState("done").should("exist");
  });

  it("stops loading a delivery that was deleted meanwhile", () => {
    // The transfer waits for the delete window to close, and within the window the delivery is deleted.
    let deleted = false;
    let loads = 0;
    const startClock = holdAnswersUntilClock({ method: "GET", pathname: "/api/v1/delivery/9003" }, request => {
      loads++;
      request.reply(
        deleted
          ? { statusCode: 404, body: "No delivery with id <9003> found." }
          : delivery(9003, [transfer(ReactionState.Pending, { attempts: 0 })]),
      );
    });
    loginAsAdmin();
    cy.visit("/admin/deliveries/9003");
    startClock();
    transferState("pending").should("exist");

    let loadsBefore = 0;
    cy.then(() => {
      deleted = true;
      loadsBefore = loads;
    });
    tickUntil(() => expect(loads, "loads after the deletion").to.be.greaterThan(loadsBefore));
    cy.contains("An error occurred while loading the delivery").should("be.visible");

    let loadsAfterDeletion = 0;
    cy.then(() => {
      loadsAfterDeletion = loads;
    });
    // A moment of real time lets the page set its next timer, if it sets one, before the clock moves.
    cy.wait(400);
    cy.clock().then(clock => clock.tick(60_000));
    cy.wait(400);
    cy.then(() => expect(loads, "loads of the deleted delivery").to.equal(loadsAfterDeletion));
  });

  it("reports loads that keep failing once, until one succeeds", () => {
    // The answer follows the test: the transfer waits, then loading fails, then the transfer runs.
    let answer: "waiting" | "failing" | "running" = "waiting";
    const answers = { waiting: 0, failing: 0, running: 0 };
    const startClock = holdAnswersUntilClock({ method: "GET", pathname: "/api/v1/delivery/9003" }, request => {
      answers[answer]++;
      if (answer === "failing") {
        request.reply({
          statusCode: 500,
          body: { title: "An error occurred while processing your request.", status: 500 },
        });
      } else {
        const state = answer === "waiting" ? ReactionState.Pending : ReactionState.Running;
        request.reply(delivery(9003, [transfer(state, { attempts: 0 })]));
      }
    });
    loginAsAdmin();
    cy.visit("/admin/deliveries/9003");
    startClock();
    transferState("pending").should("exist");

    cy.then(() => {
      answer = "failing";
    });
    tickUntil(() => expect(answers.failing, "loads that failed").to.be.greaterThan(0));
    closeAlert("An error occurred while loading the delivery");
    tickUntil(() => expect(answers.failing, "loads that failed").to.be.greaterThan(1));

    cy.then(() => {
      answer = "running";
    });
    tickUntil(() => expect(answers.running, "loads after the failed ones").to.be.greaterThan(0));
    transferState("running").should("exist");
    // The second failure in a row showed no message of its own.
    cy.contains("An error occurred while loading the delivery").should("not.exist");

    cy.then(() => {
      answer = "failing";
    });
    tickUntil(() => expect(answers.failing, "loads that failed").to.be.greaterThan(2));
    cy.contains("An error occurred while loading the delivery").should("be.visible");
  });

  it("names the forwarding before a forwarded delivery is deleted", () => {
    visit(
      delivery(9001, [transfer(ReactionState.Done)], { stacItem: { collectionId: "coll_1", itemId: "item_9001" } }),
    );
    cy.intercept("DELETE", "/api/v1/delivery/9001", { statusCode: 200 }).as("deleteDelivery");
    cy.intercept(
      { method: "GET", pathname: "/api/v1/delivery" },
      { statusCode: 200, body: { totalCount: 0, items: [] } satisfies DeliveryPageResponse },
    ).as("deliveries");

    cy.dataCy("delete-button").click();
    handlePrompt(
      "The delivery has already been forwarded to: File drop. The files stay there. Do you still want to delete the delivery data? This action cannot be undone.",
      "delete",
    );

    cy.wait("@deleteDelivery");
    cy.location("pathname").should("eq", "/admin/deliveries");
    // Opened without the list, the delivery leads back to the whole list.
    cy.location("search").should("equal", "");
    cy.wait("@deliveries");
  });

  it("leads back to the whole list when it was not opened from the list", () => {
    visit(delivery(9004, []));
    cy.intercept(
      { method: "GET", pathname: "/api/v1/delivery" },
      { statusCode: 200, body: { totalCount: 0, items: [] } satisfies DeliveryPageResponse },
    ).as("deliveries");

    cy.dataCy("backToDeliveries-button").click();

    cy.location("pathname").should("eq", "/admin/deliveries");
    cy.location("search").should("equal", "");
    cy.wait("@deliveries").then(({ request }) => {
      const query = new URL(request.url).searchParams;
      expect([...query.keys()]).to.deep.equal(["page", "pageSize"]);
    });
  });

  it("shows the metadata of the delivery", () => {
    const field = (id: string, type: MetadataFieldType, value: unknown) => ({
      id,
      title: { de: id, en: id },
      type,
      evaluation: FieldEvaluationType.Optional,
      value,
    });
    visit(
      delivery(9004, [], {
        metadata: [
          field("project_number", MetadataFieldType.Text, "2026-117"),
          field("municipalities", MetadataFieldType.TextList, ["Aarau", "Buchs"]),
          {
            ...field("responsible", MetadataFieldType.Selection, "canton"),
            options: [{ id: "canton", title: { de: "Kanton", en: "Canton" } }],
          },
          field("parcel_count", MetadataFieldType.Integer, 12),
          field("area", MetadataFieldType.Decimal, 12.12345),
          field("due_date", MetadataFieldType.Date, "2026-11-04"),
          field("empty_field", MetadataFieldType.Text, null),
        ],
      }),
    );

    cy.dataCy("summary-metadata-project_number").should("contain", "2026-117");
    cy.dataCy("summary-metadata-municipalities").should("contain", "Aarau, Buchs");
    cy.dataCy("summary-metadata-responsible").should("contain", "Canton");
    cy.dataCy("summary-metadata-parcel_count").should("contain", "12");
    // The number shows in the locale of the browser, with every decimal it was delivered with.
    const decimalSeparator = (1.5).toLocaleString().charAt(1);
    cy.dataCy("summary-metadata-area").should("contain", `12${decimalSeparator}12345`);
    cy.dataCy("summary-metadata-due_date").should("contain", new Date(2026, 10, 4).toLocaleDateString());
    cy.dataCy("summary-metadata-empty_field").should("not.exist");
  });
});
