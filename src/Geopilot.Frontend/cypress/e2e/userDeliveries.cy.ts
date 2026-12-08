import type { UploadedDelivery } from "@/api/generated";
import { getGridRowThatContains, loginAsUploader } from "./helpers/appHelpers";
import { assertCancelDoesNotDeleteDelivery, assertConfirmDeletesDelivery } from "./helpers/deliveriesHelpers";

describe("User deliveries tests", () => {
  it("user can navigate to uploaded deliveries", () => {
    loginAsUploader();

    cy.dataCy("loggedInUser-button").click();
    cy.dataCy("my-deliveries-nav").should("exist");
    cy.dataCy("admin-nav").should("not.exist");

    cy.dataCy("my-deliveries-nav").click();

    cy.location("pathname").should("eq", "/user/deliveries");
  });

  it("user can delete uploaded delivery", () => {
    cy.intercept({ url: "/api/v1/delivery/uploads", method: "GET" }).as("deliveries");
    loginAsUploader();

    cy.visit("/user/deliveries");
    cy.wait("@deliveries");

    // Newest delivery first
    cy.dataCy("deliveries-grid")
      .find('[role="columnheader"][data-field="date"]')
      .should("have.attr", "aria-sort", "descending");

    // Unsorted, in the order of the server
    cy.dataCy("deliveries-grid").contains("Delivery date").click();
    cy.dataCy("deliveries-grid").find(".MuiDataGrid-row").first().contains("Fantastic Fresh Tuna");

    // Sort by delivery date ascending
    cy.dataCy("deliveries-grid").contains("Delivery date").click();
    cy.dataCy("deliveries-grid").find(".MuiDataGrid-row").first().contains("2023");

    // Sort by Mandate
    cy.dataCy("deliveries-grid").contains("Mandate").click();
    cy.dataCy("deliveries-grid").find(".MuiDataGrid-row").first().contains("Fantastic Fresh Tuna");

    // Sort by comment
    cy.dataCy("deliveries-grid").contains("Comment").click();
    cy.dataCy("deliveries-grid")
      .find(".MuiDataGrid-row")
      .first()
      .contains("I saw one of these in Saint Lucia and I bought one.");

    assertCancelDoesNotDeleteDelivery();
    assertConfirmDeletesDelivery();

    cy.wait("@deliveries");
  });

  // The seeded uploader is responsible for no machine client, so the deliveries are stubbed.
  describe("who delivered", () => {
    const delivery = (id: number, deliveredByName: string, deliveredByClientId: number | null) =>
      ({
        id,
        date: "2026-10-23T08:00:00Z",
        mandate: { id: 1, name: { de: "Mandat", en: "Mandate" } },
        deliveredByName,
        deliveredByClientId,
        comment: `Delivery ${id}`,
        canDelete: false,
      }) satisfies UploadedDelivery;

    const visitWith = (deliveries: UploadedDelivery[]) => {
      cy.intercept({ url: "/api/v1/delivery/uploads", method: "GET" }, { statusCode: 200, body: deliveries }).as(
        "deliveries",
      );
      loginAsUploader();
      cy.visit("/user/deliveries");
      cy.wait("@deliveries");
    };

    it("is left out while every delivery is the user's own", () => {
      visitWith([delivery(9001, "Ursula Uploader", null)]);

      getGridRowThatContains("deliveries-grid", "Delivery 9001").should("exist");
      cy.dataCy("deliveries-grid").find('[role="columnheader"][data-field="deliveredByName"]').should("not.exist");
    });

    it("shows with an icon once a delivery of a machine client is among them", () => {
      visitWith([delivery(9001, "Ursula Uploader", null), delivery(9002, "Lieferroboter", 3)]);

      cy.dataCy("deliveries-grid").find('[role="columnheader"][data-field="deliveredByName"]').contains("Delivered by");
      getGridRowThatContains("deliveries-grid", "Ursula Uploader")
        .find('[data-cy="userOrClient-person"] svg title')
        .should("have.text", "User");
      getGridRowThatContains("deliveries-grid", "Lieferroboter")
        .find('[data-cy="userOrClient-machineClient"] svg title')
        .should("have.text", "Machine client");
    });
  });
});
