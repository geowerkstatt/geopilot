import type {
  CapabilitiesResponse,
  DeliveryDetailResponse,
  DeliveryPageResponse,
  DeliveryResponse,
} from "@/api/generated";
import { ReactionState } from "@/api/generated";
import { stubCapabilities } from "./helpers/adminHelpers";
import {
  closeAlert,
  getGridColumnWidth,
  getGridRowThatContains,
  loginAsAdmin,
  widenGridColumn,
} from "./helpers/appHelpers";
import { holdAnswersUntilClock, tickUntil } from "./helpers/clockHelpers";
import { handlePrompt } from "./helpers/promptHelpers";

// A page of the list as the server answers it.
const pageOf = (items: DeliveryResponse[]): DeliveryPageResponse => ({ totalCount: items.length, items });

// The seeded deliveries have no reactions, so lists with reactions are stubbed with deliveries in different states.
const delivery = (id: number, forwardingState?: ReactionState, notificationState?: ReactionState) =>
  ({
    id,
    date: "2026-10-23T08:00:00Z",
    mandate: { id: 1, name: { de: "Mandat", en: "Mandate" } },
    deliveredByName: "Kelvin Spencer",
    deliveredByClientId: null,
    forwardingState,
    notificationState,
  }) satisfies DeliveryResponse;

describe("Admin deliveries tests", () => {
  it("can delete delivery", () => {
    cy.intercept({ method: "GET", pathname: "/api/v1/delivery" }).as("deliveries");
    loginAsAdmin();

    cy.visit("/admin/deliveries");
    cy.wait("@deliveries").then(({ response }) => {
      // The server sorts the list, the newest delivery first, and the grid keeps that order.
      const [newest, next] = (response?.body as DeliveryPageResponse).items;
      expect(new Date(newest.date).getTime()).to.be.at.least(new Date(next.date).getTime());
      cy.dataCy("deliveries-grid")
        .find(".MuiDataGrid-row")
        .first()
        .find('[data-field="id"]')
        .should("have.text", String(newest.id));

      // A delivery is deleted on its own page
      cy.intercept({ method: "GET", pathname: `/api/v1/delivery/${newest.id}` }).as("delivery");
    });
    cy.dataCy("deliveries-grid").find(".MuiDataGrid-row").first().find('[data-cy="details"]').click();
    cy.wait("@delivery");

    cy.intercept("DELETE", "/api/v1/delivery/*", () => {
      throw new Error("Cancel should not trigger delete");
    });
    // The newest delivery may have been forwarded already, which the question names first.
    const question = "want to delete the delivery data? This action cannot be undone.";
    cy.dataCy("delete-button").click();
    handlePrompt(question, "cancel");
    // make sure no delete request was sent in this time frame
    cy.wait(400);

    cy.intercept("DELETE", "/api/v1/delivery/*", { statusCode: 200 }).as("deleteDelivery");
    cy.dataCy("delete-button").click();
    handlePrompt(question, "delete");
    cy.wait("@deleteDelivery");
    cy.wait("@deliveries");
    cy.location("pathname").should("eq", "/admin/deliveries");
  });
});

describe("Admin deliveries with reactions", () => {
  const deliveries: DeliveryResponse[] = [
    delivery(9001, ReactionState.Done, ReactionState.Done),
    delivery(9002, ReactionState.Done, ReactionState.Error),
    delivery(9003, ReactionState.Pending, ReactionState.Pending),
    delivery(9004),
  ];

  beforeEach(() => {
    cy.intercept({ method: "GET", pathname: "/api/v1/delivery" }, { statusCode: 200, body: pageOf(deliveries) }).as(
      "deliveries",
    );
    loginAsAdmin();
    cy.visit("/admin/deliveries");
    cy.wait("@deliveries");
  });

  it("sums up the forwarding and the notifications of each delivery", () => {
    getGridRowThatContains("deliveries-grid", "9001")
      .find('[data-field="forwardingState"] [data-cy="reactionState-done"]')
      .should("exist");
    getGridRowThatContains("deliveries-grid", "9002")
      .find('[data-field="notificationState"] [data-cy="reactionState-error"]')
      .should("exist");
    getGridRowThatContains("deliveries-grid", "9003")
      .find('[data-field="forwardingState"] [data-cy="reactionState-pending"]')
      .should("exist");
    getGridRowThatContains("deliveries-grid", "9004").find('[data-cy^="reactionState-"]').should("not.exist");
  });

  it("opens the page of a delivery without reactions by a click on its row", () => {
    cy.intercept("GET", "/api/v1/delivery/9004", {
      statusCode: 200,
      body: {
        id: 9004,
        date: "2026-10-23T08:00:00Z",
        mandate: { id: 1, name: { de: "Mandat", en: "Mandate" } },
        deliveredByName: "Kelvin Spencer",
        jobId: "3f2a9c1e-6b7d-4e58-9a0b-2c4d6e8f1a3b",
        files: [],
        comment: "",
        metadata: [],
        reactions: [],
      } satisfies DeliveryDetailResponse,
    }).as("delivery");

    getGridRowThatContains("deliveries-grid", "9004").find('[data-field="mandateName"]').click();

    cy.wait("@delivery");
    cy.location("pathname").should("eq", "/admin/deliveries/9004");
    cy.go("back");
    cy.location("pathname").should("eq", "/admin/deliveries");
    cy.dataCy("reactions-table").should("not.exist");
  });
});

describe("Admin deliveries of users and machine clients", () => {
  const visitWith = (capabilities: Partial<CapabilitiesResponse>) => {
    stubCapabilities(capabilities);
    const deliveries = [
      delivery(9001),
      { ...delivery(9002), deliveredByName: "Lieferroboter", deliveredByClientId: 3 },
    ];
    cy.intercept({ method: "GET", pathname: "/api/v1/delivery" }, { statusCode: 200, body: pageOf(deliveries) }).as(
      "deliveries",
    );
    loginAsAdmin();
    cy.visit("/admin/deliveries");
    cy.wait("@deliveries");
  };

  it("tells a user from a machine client once one is registered, also without machine delivery", () => {
    visitWith({ hasMachineClients: true, machineDeliveryEnabled: false });

    getGridRowThatContains("deliveries-grid", "9001")
      .find('[data-cy="userOrClient-person"] svg title')
      .should("have.text", "User");
    getGridRowThatContains("deliveries-grid", "9002")
      .find('[data-cy="userOrClient-machineClient"] svg title')
      .should("have.text", "Machine client");
  });

  it("shows no icons where no machine client is registered", () => {
    visitWith({ hasMachineClients: false, machineDeliveryEnabled: true });

    getGridRowThatContains("deliveries-grid", "9001")
      .find('[data-cy="userOrClient-person"]')
      .should("contain", "Kelvin Spencer")
      .find("svg")
      .should("not.exist");
  });
});

describe("Admin deliveries loading again", () => {
  it("shows new deliveries and states, also after a load failed", () => {
    // The answer follows the test: a forwarding waits, then it is done and a new delivery came, then loading fails,
    // then one more delivery came.
    let answer: "waiting" | "forwarded" | "failing" | "more" = "waiting";
    const answers = { waiting: 0, forwarded: 0, failing: 0, more: 0 };
    const pages = {
      waiting: pageOf([delivery(9003, ReactionState.Pending)]),
      forwarded: pageOf([delivery(9005), delivery(9003, ReactionState.Done)]),
      more: pageOf([delivery(9006), delivery(9005), delivery(9003, ReactionState.Done)]),
    };
    const startClock = holdAnswersUntilClock({ method: "GET", pathname: "/api/v1/delivery" }, request => {
      answers[answer]++;
      if (answer === "failing") {
        request.reply({
          statusCode: 500,
          body: { title: "An error occurred while processing your request.", status: 500 },
        });
      } else {
        request.reply(pages[answer]);
      }
    });
    loginAsAdmin();
    cy.visit("/admin/deliveries");
    startClock();
    getGridRowThatContains("deliveries-grid", "9003").find('[data-cy="reactionState-pending"]').should("exist");

    cy.then(() => {
      answer = "forwarded";
    });
    tickUntil(() => expect(answers.forwarded, "loads after the first").to.be.greaterThan(0));
    getGridRowThatContains("deliveries-grid", "9003").find('[data-cy="reactionState-done"]').should("exist");
    cy.dataCy("deliveries-grid").find(".MuiDataGrid-row").first().find('[data-field="id"]').should("have.text", "9005");

    cy.then(() => {
      answer = "failing";
    });
    tickUntil(() => expect(answers.failing, "loads that failed").to.be.greaterThan(0));
    // The message and the list come in one render, so once the message shows, the list shows what it kept.
    cy.contains("An error occurred while loading the deliveries").should("be.visible");
    getGridRowThatContains("deliveries-grid", "9005").should("exist");

    cy.then(() => {
      answer = "more";
    });
    tickUntil(() => expect(answers.more, "loads after the failed one").to.be.greaterThan(0));
    cy.dataCy("deliveries-grid").find(".MuiDataGrid-row").first().find('[data-field="id"]').should("have.text", "9006");
  });

  it("reports loads that keep failing once, until one succeeds", () => {
    // The answer follows the test: one delivery, then loading fails, then a new delivery came.
    let answer: "one" | "failing" | "two" = "one";
    const answers = { one: 0, failing: 0, two: 0 };
    const startClock = holdAnswersUntilClock({ method: "GET", pathname: "/api/v1/delivery" }, request => {
      answers[answer]++;
      if (answer === "failing") {
        request.reply({
          statusCode: 500,
          body: { title: "An error occurred while processing your request.", status: 500 },
        });
      } else {
        request.reply(answer === "one" ? pageOf([delivery(9003)]) : pageOf([delivery(9004), delivery(9003)]));
      }
    });
    loginAsAdmin();
    cy.visit("/admin/deliveries");
    startClock();
    getGridRowThatContains("deliveries-grid", "9003").should("exist");

    cy.then(() => {
      answer = "failing";
    });
    tickUntil(() => expect(answers.failing, "loads that failed").to.be.greaterThan(0));
    closeAlert("An error occurred while loading the deliveries");
    tickUntil(() => expect(answers.failing, "loads that failed").to.be.greaterThan(1));

    cy.then(() => {
      answer = "two";
    });
    tickUntil(() => expect(answers.two, "loads after the failed ones").to.be.greaterThan(0));
    getGridRowThatContains("deliveries-grid", "9004").should("exist");
    // The second failure in a row showed no message of its own.
    cy.contains("An error occurred while loading the deliveries").should("not.exist");

    cy.then(() => {
      answer = "failing";
    });
    tickUntil(() => expect(answers.failing, "loads that failed").to.be.greaterThan(2));
    cy.contains("An error occurred while loading the deliveries").should("be.visible");
  });

  it("keeps a column the admin widened", () => {
    // The answer follows the test: one delivery, then a new one came.
    let answer: "one" | "two" = "one";
    const answers = { one: 0, two: 0 };
    const startClock = holdAnswersUntilClock({ method: "GET", pathname: "/api/v1/delivery" }, request => {
      answers[answer]++;
      request.reply(answer === "one" ? pageOf([delivery(9003)]) : pageOf([delivery(9004), delivery(9003)]));
    });
    loginAsAdmin();
    cy.visit("/admin/deliveries");
    startClock();
    getGridRowThatContains("deliveries-grid", "9003").should("exist");

    let declared = 0;
    let widened = 0;
    getGridColumnWidth("deliveries-grid", "mandateName").then(width => {
      declared = width ?? 0;
    });
    widenGridColumn("deliveries-grid", "mandateName", 150);
    getGridColumnWidth("deliveries-grid", "mandateName").should(width => {
      expect(width, "width after widening").to.be.greaterThan(declared + 100);
      widened = width ?? 0;
    });

    cy.then(() => {
      answer = "two";
    });
    tickUntil(() => expect(answers.two, "loads after the first").to.be.greaterThan(0));
    getGridRowThatContains("deliveries-grid", "9004").should("exist");
    getGridColumnWidth("deliveries-grid", "mandateName").should(width => expect(width).to.be.closeTo(widened, 1));
  });
});
