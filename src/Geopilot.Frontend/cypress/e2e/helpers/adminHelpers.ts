import type { CapabilitiesResponse } from "@/api/generated";
import { createBaseSelector, isSelectedNavItem } from "./appHelpers";

/**
 * Answers the capabilities of the installation: the given ones, and nothing else offered.
 * @param capabilities What the installation offers.
 */
export const stubCapabilities = (capabilities: Partial<CapabilitiesResponse>) =>
  cy.intercept("GET", "/api/v1/capabilities", {
    statusCode: 200,
    body: {
      machineDeliveryEnabled: false,
      hasMachineClients: false,
      reactionSetsEnabled: false,
      refMappingEnabled: false,
      ...capabilities,
    } satisfies CapabilitiesResponse,
  });

/**
 * Selects an admin navigation item.
 * @param item The item to select.
 */
export const selectAdminNavItem = (item: "deliveries" | "users" | "mandates" | "organisations" | "machine-clients") => {
  const selector = createBaseSelector("admin-navigation") + `[data-cy="admin-${item}-nav"]`;
  cy.get(selector).click();
  isSelectedNavItem(`admin-${item}-nav`, "admin-navigation");
  cy.location().should(location => {
    expect(location.pathname).to.eq(`/admin/${item}`);
  });
};
