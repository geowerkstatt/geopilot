import type { DeliveryDetailResponse, DeliveryPageResponse, DeliveryResponse } from "@/api/generated";
import { ReactionState } from "@/api/generated";
import { getGridRowThatContains, loginAsAdmin } from "./helpers/appHelpers";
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
