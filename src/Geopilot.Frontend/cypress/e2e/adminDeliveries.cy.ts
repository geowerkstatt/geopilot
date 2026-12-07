import type {
  CapabilitiesResponse,
  DeliveryDetailResponse,
  DeliveryPageResponse,
  DeliveryResponse,
} from "@/api/generated";
import { SummedUpReactionState } from "@/api/generated";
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

// The seeded deliveries have no reactions, so most tests answer the list with deliveries in different states.
const delivery = (id: number, forwardingState?: SummedUpReactionState, notificationState?: SummedUpReactionState) =>
  ({
    id,
    date: "2026-10-23T08:00:00Z",
    mandate: { id: 1, name: { de: "Mandat", en: "Mandate" } },
    deliveredByName: "Kelvin Spencer",
    deliveredByClientId: null,
    forwardingState,
    notificationState,
  }) satisfies DeliveryResponse;
const deliveries: DeliveryResponse[] = [
  delivery(9001, SummedUpReactionState.Done, SummedUpReactionState.Done),
  delivery(9002, SummedUpReactionState.Done, SummedUpReactionState.Error),
  delivery(9003, SummedUpReactionState.Pending, SummedUpReactionState.Pending),
  delivery(9004),
  delivery(9005, SummedUpReactionState.Retrying, SummedUpReactionState.Pending),
];
const detail = (id: number): DeliveryDetailResponse => ({
  id,
  date: "2026-10-23T08:00:00Z",
  mandate: { id: 1, name: { de: "Mandat", en: "Mandate" } },
  deliveredByName: "Kelvin Spencer",
  jobId: "3f2a9c1e-6b7d-4e58-9a0b-2c4d6e8f1a3b",
  files: [],
  comment: "",
  metadata: [],
  reactions: [],
});

const stubList = () =>
  cy
    .intercept({ method: "GET", pathname: "/api/v1/delivery" }, { statusCode: 200, body: pageOf(deliveries) })
    .as("deliveries");

// The latest request, as the grid may ask once more with the previous query while it fits its page to its height.
const latestQuery = (check: (query: URLSearchParams) => void) =>
  cy.get<{ request: { url: string } }[]>("@deliveries.all").should(calls => {
    check(new URL(calls[calls.length - 1].request.url).searchParams);
  });

const searchField = () => cy.dataCy("deliveryFilters").find('input[aria-label="Search by delivery ID"]');

const pickOption = (filter: string, option: string) => {
  cy.dataCy(filter).click();
  cy.get('[role="listbox"] [role="option"]').contains(option).click();
  cy.get("body").type("{esc}");
};

describe("Admin deliveries", () => {
  it("loads the newest deliveries one page at a time from the server", () => {
    cy.intercept({ method: "GET", pathname: "/api/v1/delivery" }).as("deliveries");
    loginAsAdmin();

    cy.visit("/admin/deliveries");

    cy.wait("@deliveries").then(({ request, response }) => {
      const query = new URL(request.url).searchParams;
      expect(query.get("page")).to.equal("0");
      const page: DeliveryPageResponse = response?.body;
      expect(page.items.length).to.be.at.most(Number(query.get("pageSize")));
      expect(page.totalCount).to.be.at.least(page.items.length);
      const dates = page.items.map(item => item.date);
      expect(dates).to.deep.equal([...dates].sort().reverse());
      cy.dataCy("deliveries-grid").find(".MuiDataGrid-row").should("have.length", page.items.length);
    });
  });
});

describe("Admin deliveries with reactions", () => {
  beforeEach(() => {
    stubList();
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
    getGridRowThatContains("deliveries-grid", "9005")
      .find('[data-field="forwardingState"] [data-cy="reactionState-retrying"]')
      .should("contain", "Retrying");
  });

  it("opens the page of a delivery without reactions by a click on its row", () => {
    cy.intercept("GET", "/api/v1/delivery/9004", { statusCode: 200, body: detail(9004) }).as("delivery");

    getGridRowThatContains("deliveries-grid", "9004").find('[data-field="mandateName"]').click();

    cy.wait("@delivery");
    cy.location("pathname").should("eq", "/admin/deliveries/9004");
    cy.go("back");
    cy.location("pathname").should("eq", "/admin/deliveries");
    cy.dataCy("reactions-table").should("not.exist");
  });
});

describe("Admin delivery filters", () => {
  beforeEach(() => {
    stubList();
    loginAsAdmin();
  });

  it("puts filters and search into the address and the query", () => {
    cy.visit("/admin/deliveries");
    cy.wait("@deliveries");

    pickOption("deliveryFilter-forwarding", "Failed");
    pickOption("deliveryFilter-forwarding", "Retrying");
    pickOption("deliveryFilter-notifications", "Failed");
    latestQuery(query => {
      expect(query.getAll("forwardingStates")).to.deep.equal(["error", "retrying"]);
      expect(query.getAll("notificationStates")).to.deep.equal(["error"]);
      expect(query.get("page")).to.equal("0");
    });
    cy.location("search").should(search => {
      const address = new URLSearchParams(search);
      expect(address.getAll("forwarding")).to.deep.equal(["error", "retrying"]);
      expect(address.getAll("notifications")).to.deep.equal(["error"]);
    });

    searchField().type("12");
    latestQuery(query => expect(query.get("idPrefix")).to.equal("12"));
    cy.location("search").should("contain", "id=12");

    // Text that holds more than digits leaves the list as it is, and the field as it was typed.
    searchField().type("a");
    searchField().should("have.value", "12a");
    cy.wait(400);
    latestQuery(query => expect(query.get("idPrefix")).to.equal("12"));
    cy.location("search").should("contain", "id=12");

    cy.dataCy("resetFilters-button").click();
    searchField().should("have.value", "");
    cy.location("search").should("equal", "");
    latestQuery(query => {
      expect(query.has("idPrefix")).to.equal(false);
      expect(query.has("forwardingStates")).to.equal(false);
      expect(query.has("notificationStates")).to.equal(false);
    });
  });

  it("offers the states the columns show, the one that holds a delivery up the most first", () => {
    cy.visit("/admin/deliveries");
    cy.wait("@deliveries");

    ["deliveryFilter-forwarding", "deliveryFilter-notifications"].forEach(filter => {
      cy.dataCy(filter).click();
      cy.get('[role="listbox"] [role="option"]').should(options => {
        expect([...options].map(option => option.innerText.trim())).to.deep.equal([
          "Failed",
          "Retrying",
          "Running",
          "Pending",
          "Done",
        ]);
      });
      cy.get("body").type("{esc}");
    });
  });

  it("sends the chosen supplier and mandate and returns to the first page", () => {
    cy.visit("/admin/deliveries?page=2");
    cy.wait("@deliveries");

    cy.dataCy("deliveryFilter-deliveredBy").click();
    cy.get('[role="listbox"] [role="option"]').first().click();
    cy.get("body").type("{esc}");
    cy.dataCy("deliveryFilter-mandate").click();
    cy.get('[role="listbox"] [role="option"]').first().click();
    cy.get("body").type("{esc}");

    cy.location("search").should("match", /^\?deliveredBy=(user|machineClient):\d+&mandate=\d+$/);
    cy.location("search").then(search => {
      const address = new URLSearchParams(search);
      const [kind, supplierId] = (address.get("deliveredBy") ?? "").split(":");
      latestQuery(query => {
        expect(query.getAll(kind === "user" ? "userIds" : "machineClientIds")).to.deep.equal([supplierId]);
        expect(query.getAll("mandateIds")).to.deep.equal([address.get("mandate")]);
        expect(query.get("page")).to.equal("0");
      });
    });
  });

  it("sends the period and who delivered from the address", () => {
    cy.visit(
      "/admin/deliveries?from=2026-10-28T08:00&to=2026-10-30T23:59&deliveredBy=user:7&deliveredBy=machineClient:3",
    );

    cy.wait("@deliveries").then(({ request }) => {
      const query = new URL(request.url).searchParams;
      expect(query.get("from")).to.equal(new Date("2026-10-28T08:00:00").toISOString());
      // The last minute is included, so the period ends where the next minute starts.
      expect(query.get("to")).to.equal(new Date("2026-10-31T00:00:00").toISOString());
      expect(query.getAll("userIds")).to.deep.equal(["7"]);
      expect(query.getAll("machineClientIds")).to.deep.equal(["3"]);
    });
  });

  it("sets no filter with what it cannot read in the address", () => {
    cy.visit(
      "/admin/deliveries?forwarding=error&forwarding=bogus&forwarding=transfer&notifications=Done" +
        "&notifications=retrying&mandate=abc&deliveredBy=foo" +
        "&deliveredBy=user:7&id=1a&from=xyz&page=-1",
    );

    cy.wait("@deliveries").then(({ request }) => {
      const query = new URL(request.url).searchParams;
      expect(query.getAll("forwardingStates")).to.deep.equal(["error"]);
      expect(query.getAll("notificationStates")).to.deep.equal(["retrying"]);
      expect(query.getAll("userIds")).to.deep.equal(["7"]);
      ["mandateIds", "machineClientIds", "idPrefix", "from"].forEach(name =>
        expect(query.has(name), name).to.equal(false),
      );
      expect(query.get("page")).to.equal("0");
    });
    searchField().should("have.value", "");
  });

  it("returns from a delivery and after deleting it to the filtered list", () => {
    const filtered = "?forwarding=error&id=900";
    cy.intercept("GET", "/api/v1/delivery/9001", { statusCode: 200, body: detail(9001) }).as("delivery");
    cy.intercept("DELETE", "/api/v1/delivery/9001", { statusCode: 200 }).as("deleteDelivery");
    cy.visit(`/admin/deliveries${filtered}`);
    cy.wait("@deliveries");
    searchField().should("have.value", "900");

    getGridRowThatContains("deliveries-grid", "9001").find('[data-cy="details"]').click();
    cy.wait("@delivery");
    cy.dataCy("backToDeliveries-button").click();

    cy.location("pathname").should("eq", "/admin/deliveries");
    cy.location("search").should("equal", filtered);
    latestQuery(query => {
      expect(query.getAll("forwardingStates")).to.deep.equal(["error"]);
      expect(query.get("idPrefix")).to.equal("900");
    });
    searchField().should("have.value", "900");

    getGridRowThatContains("deliveries-grid", "9001").find('[data-field="mandateName"]').click();
    cy.wait("@delivery");
    cy.dataCy("delete-button").click();
    handlePrompt("Do you really want to delete the delivery data? This action cannot be undone.", "delete");
    cy.wait("@deleteDelivery");

    cy.location("pathname").should("eq", "/admin/deliveries");
    cy.location("search").should("equal", filtered);
  });

  it("returns to the filtered list also by way of the precursor", () => {
    const filtered = "?forwarding=error&id=900";
    cy.intercept("GET", "/api/v1/delivery/9002", {
      statusCode: 200,
      body: { ...detail(9002), precursorDelivery: { id: 9001, date: "2026-10-20T08:00:00Z" } },
    }).as("delivery");
    cy.intercept("GET", "/api/v1/delivery/9001", { statusCode: 200, body: detail(9001) }).as("precursor");
    cy.visit(`/admin/deliveries${filtered}`);
    cy.wait("@deliveries");

    getGridRowThatContains("deliveries-grid", "9002").find('[data-field="mandateName"]').click();
    cy.wait("@delivery");
    cy.dataCy("summary-precursor").contains("a", "9001").click();
    cy.wait("@precursor");
    cy.dataCy("backToDeliveries-button").click();

    cy.location("pathname").should("eq", "/admin/deliveries");
    cy.location("search").should("equal", filtered);
  });

  it("shows the whole list when reached through the menu", () => {
    cy.intercept("GET", "/api/v1/delivery/9001", { statusCode: 200, body: detail(9001) }).as("delivery");
    cy.visit("/admin/deliveries?forwarding=error");
    cy.wait("@deliveries");
    getGridRowThatContains("deliveries-grid", "9001").find('[data-field="mandateName"]').click();
    cy.wait("@delivery");

    cy.dataCy("admin-deliveries-nav").click();

    cy.location("pathname").should("eq", "/admin/deliveries");
    cy.location("search").should("equal", "");
    latestQuery(query => expect(query.has("forwardingStates")).to.equal(false));
  });

  it("clears filters and search when the menu is chosen on the filtered list", () => {
    cy.visit("/admin/deliveries?forwarding=error&id=900");
    cy.wait("@deliveries");
    searchField().should("have.value", "900");

    cy.dataCy("admin-deliveries-nav").click();

    cy.location("search").should("equal", "");
    searchField().should("have.value", "");
    latestQuery(query => {
      expect(query.has("forwardingStates")).to.equal(false);
      expect(query.has("idPrefix")).to.equal(false);
    });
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
      waiting: pageOf([delivery(9003, SummedUpReactionState.Pending)]),
      forwarded: pageOf([delivery(9005), delivery(9003, SummedUpReactionState.Done)]),
      more: pageOf([delivery(9006), delivery(9005), delivery(9003, SummedUpReactionState.Done)]),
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
