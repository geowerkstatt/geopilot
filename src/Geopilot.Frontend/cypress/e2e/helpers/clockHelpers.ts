import type { CyHttpMessages, RouteMatcher } from "cypress/types/net-stubbing";

/**
 * Answers the matched requests with `reply`, but holds the answers back until the returned function has started the
 * clock of the page. The page sets the timer for its next load once an answer arrived, so it sets it on the clock the
 * test moves. Only timeouts are faked, the rest of the page keeps the real time.
 */
export const holdAnswersUntilClock = (
  route: RouteMatcher,
  reply: (request: CyHttpMessages.IncomingHttpRequest) => void | Promise<void>,
) => {
  let requested = false;
  let release: () => void = () => undefined;
  const released = new Promise<void>(resolve => {
    release = resolve;
  });
  cy.intercept(route, async request => {
    requested = true;
    await released;
    await reply(request);
  });

  return () => {
    cy.wrap(null).should(() => expect(requested, "first load requested").to.equal(true));
    cy.clock(Date.now(), ["setTimeout", "clearTimeout"]);
    cy.then(() => release());
  };
};

/**
 * Moves the clock of the page on by the time between two loads until the check passes. The page sets its timer a
 * moment after an answer arrived, so a single tick could come before it.
 */
export const tickUntil = (check: () => void) =>
  cy.clock().then(clock =>
    cy.wrap(null).should(() => {
      clock.tick(15_000);
      check();
    }),
  );
