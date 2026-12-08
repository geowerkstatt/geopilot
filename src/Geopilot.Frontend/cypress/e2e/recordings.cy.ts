import { CapabilitiesResponse, RecordingOutcomeKind } from "../../src/api/generated";
import { stubCapabilities } from "./helpers/adminHelpers";
import { closeAlert, getGridColumnWidth, loginAsAdmin, widenGridColumn } from "./helpers/appHelpers";
import { holdAnswersUntilClock, tickUntil } from "./helpers/clockHelpers";

// The list holds one delivery with two attempts, answered from a fixture.
describe("Recordings", () => {
  beforeEach(() => {
    cy.intercept({ method: "GET", pathname: "/api/v1/recording" }, { fixture: "recordingGroups.json" }).as("runs");
    loginAsAdmin();
    cy.visit("/admin/recordings");
    cy.wait("@runs");
  });

  it("shows how many attempts a delivery took", () => {
    cy.dataCy("recordings-grid").find(".MuiDataGrid-row").should("have.length", 1);
    cy.dataCy("recordings-grid").find('[data-field="attemptCount"][role="gridcell"]').should("have.text", "2");
  });

  it("opens a recording with the details button of its row", () => {
    cy.dataCy("recordings-grid").find(".MuiDataGrid-row").should("have.css", "cursor", "pointer");
    cy.dataCy("recordings-grid").find(".MuiDataGrid-row").first().find('[data-cy="details"]').click();
    cy.location("pathname").should("eq", "/admin/recordings/6f7cdfa3-c20a-44bc-bc6c-8771bfadcc8a");
  });

  it("filters by several states at once", () => {
    // The states in the order of RecordingStateFilter: failed is the fourth, open the sixth.
    cy.dataCy("recordingFilter-state").click();
    // The latest request, as the grid may ask once more with the previous filters while it fits its page to a new
    // height. It goes out once the list shows the filters, so the next pick adds to them.
    const latestRequestHasStates = (states: string[]) =>
      cy.get<{ request: { url: string } }[]>("@runs.all").should(calls => {
        const latestQuery = new URL(calls[calls.length - 1].request.url).searchParams;
        expect(latestQuery.getAll("states")).to.deep.equal(states);
      });

    cy.get('[role="listbox"] [role="option"]').eq(3).click();
    latestRequestHasStates(["failed"]);
    cy.get('[role="listbox"] [role="option"]').eq(5).click();
    latestRequestHasStates(["failed", "open"]);

    cy.location("search").should("equal", "?state=failed&state=open");
  });
});

// The run of the fixture was started by a machine client.
describe("Recordings of users and machine clients", () => {
  const visitWith = (capabilities: Partial<CapabilitiesResponse>) => {
    stubCapabilities(capabilities);
    cy.intercept({ method: "GET", pathname: "/api/v1/recording" }, { fixture: "recordingGroups.json" }).as("runs");
    loginAsAdmin();
    cy.visit("/admin/recordings");
    cy.wait("@runs");
  };

  it("shows the icons and the attempts once a machine client is registered, also without machine delivery", () => {
    visitWith({ hasMachineClients: true, machineDeliveryEnabled: false });

    cy.dataCy("recordings-grid").find('[role="columnheader"][data-field="attemptCount"]').contains("Attempts");
    cy.dataCy("recordings-grid")
      .find('[data-cy="userOrClient-machineClient"] svg title')
      .should("have.text", "Machine client");
  });

  it("shows neither icons nor attempts where no machine client is registered", () => {
    visitWith({ hasMachineClients: false, machineDeliveryEnabled: true });

    cy.dataCy("recordings-grid")
      .find('[data-cy="userOrClient-machineClient"]')
      .should("contain", "Service account geopilot-api")
      .find("svg")
      .should("not.exist");
    cy.dataCy("recordings-grid").find('[data-field="attemptCount"]').should("not.exist");
  });
});

// The server answers with as many runs as the list asks for, out of more than fit on one page.
describe("Recordings on a full page", () => {
  let requestedPageSizes: number[];

  beforeEach(() => {
    requestedPageSizes = [];
    cy.fixture("recordingGroups.json").then(groups => {
      cy.intercept({ method: "GET", pathname: "/api/v1/recording" }, request => {
        const pageSize = Number(new URL(request.url).searchParams.get("pageSize"));
        requestedPageSizes.push(pageSize);
        request.reply({
          totalCount: 200,
          items: Array.from({ length: pageSize }, (_, index) => ({
            latest: { ...groups.items[0].latest, jobId: `00000000-0000-4000-8000-${String(index).padStart(12, "0")}` },
            attemptCount: 1,
          })),
        });
      }).as("runs");
    });
    loginAsAdmin();
    cy.visit("/admin/recordings");
    cy.wait("@runs");
  });

  it("fits its page to its height like the other lists, asking only once", () => {
    cy.dataCy("recordings-grid")
      .find(".MuiDataGrid-virtualScroller")
      .should($scroller => {
        // A grid that fits its page to its height reports the size it measured; asked before that, the list asks
        // twice, the second time with another size.
        const pageSizes = [...new Set(requestedPageSizes)];
        expect(pageSizes, "page sizes asked for").to.have.length(1);

        // Every run of the page shows without scrolling, and there is no room for another one.
        const bottom = $scroller[0].getBoundingClientRect().bottom;
        const visibleRows = [...$scroller[0].querySelectorAll(".MuiDataGrid-row")]
          .map(row => row.getBoundingClientRect())
          .filter(row => row.bottom <= bottom + 1);
        expect(visibleRows, "runs shown without scrolling").to.have.length(pageSizes[0]);
        expect(bottom - visibleRows[visibleRows.length - 1].bottom, "room left below").to.be.lessThan(
          visibleRows[0].height,
        );
      });
  });
});

describe("Recordings loading again", () => {
  // The answer follows the test: the run still runs, then it succeeded; loading may fail in between.
  let answer: "running" | "succeeded" | "failing";
  let answers: Record<"running" | "succeeded" | "failing", number>;
  let latestStates: string[];
  let startClock: () => void;

  beforeEach(() => {
    answer = "running";
    answers = { running: 0, succeeded: 0, failing: 0 };
    latestStates = [];
    cy.fixture("recordingGroups.json").then(groups => {
      const succeeded = groups.items[0].latest;
      const running = {
        ...succeeded,
        terminalAt: null,
        terminalState: null,
        outcome: { ...succeeded.outcome, kind: RecordingOutcomeKind.Running, deliveryId: null },
      };
      const pageWith = (latest: typeof succeeded) => ({ totalCount: 1, items: [{ latest, attemptCount: 1 }] });
      startClock = holdAnswersUntilClock({ method: "GET", pathname: "/api/v1/recording" }, request => {
        answers[answer]++;
        latestStates = new URL(request.url).searchParams.getAll("states");
        if (answer === "failing") {
          request.reply({
            statusCode: 500,
            body: { title: "An error occurred while processing your request.", status: 500 },
          });
        } else {
          request.reply(pageWith(answer === "running" ? running : succeeded));
        }
      });
    });
    loginAsAdmin();
  });

  const visitWhileTheRunRuns = (url: string) => {
    // Each list the filters load renders them anew, which clears what an admin is typing, so the run shows only once
    // every list arrived. The dev server loads each list twice. Registered after the login, whose page is not counted.
    cy.intercept({ method: "GET", pathname: /^\/api\/v1\/(user|mandate|machineclient)$/ }).as("filterLists");
    cy.visit(url);
    cy.get<{ request: { url: string }; response?: unknown }[]>("@filterLists.all").should(lists => {
      expect(lists, "lists the filters load").to.have.length.at.least(2);
      lists.forEach(list => expect(list.response, list.request.url).to.exist);
    });
    cy.then(() => startClock());
    cy.dataCy("recordings-grid").find('[data-cy="processingState-running"]').should("exist");
  };

  const loadOnceTheRunSucceeded = () => {
    cy.then(() => {
      answer = "succeeded";
    });
    tickUntil(() => expect(answers.succeeded, "loads after the first").to.be.greaterThan(0));
    cy.dataCy("recordings-grid").find('[data-cy="processingState-success"]').should("exist");
  };

  it("shows the new state of a run and keeps the filters", () => {
    visitWhileTheRunRuns("/admin/recordings?state=failed");

    loadOnceTheRunSucceeded();
    cy.then(() => expect(latestStates, "states asked for when loading again").to.deep.equal(["failed"]));
  });

  it("keeps a column the admin widened", () => {
    visitWhileTheRunRuns("/admin/recordings");
    let declared = 0;
    let widened = 0;
    getGridColumnWidth("recordings-grid", "mandate").then(width => {
      declared = width ?? 0;
    });
    widenGridColumn("recordings-grid", "mandate", 150);
    getGridColumnWidth("recordings-grid", "mandate").should(width => {
      expect(width, "width after widening").to.be.greaterThan(declared + 100);
      widened = width ?? 0;
    });

    loadOnceTheRunSucceeded();
    getGridColumnWidth("recordings-grid", "mandate").should(width => expect(width).to.be.closeTo(widened, 1));
  });

  it("keeps what the admin types into a filter", () => {
    visitWhileTheRunRuns("/admin/recordings");
    cy.dataCy("recordingFilter-state").find("input").type("Fai");
    cy.dataCy("recordingFilter-state").find("input").should("have.value", "Fai");

    loadOnceTheRunSucceeded();
    cy.dataCy("recordingFilter-state").find("input").should("have.value", "Fai");
  });

  it("reports loads that keep failing once, until one succeeds", () => {
    visitWhileTheRunRuns("/admin/recordings");

    cy.then(() => {
      answer = "failing";
    });
    tickUntil(() => expect(answers.failing, "loads that failed").to.be.greaterThan(0));
    closeAlert("An error occurred while loading the recordings");
    tickUntil(() => expect(answers.failing, "loads that failed").to.be.greaterThan(1));

    loadOnceTheRunSucceeded();
    // The second failure in a row showed no message of its own.
    cy.contains("An error occurred while loading the recordings").should("not.exist");

    cy.then(() => {
      answer = "failing";
    });
    tickUntil(() => expect(answers.failing, "loads that failed").to.be.greaterThan(2));
    cy.contains("An error occurred while loading the recordings").should("be.visible");
  });
});
