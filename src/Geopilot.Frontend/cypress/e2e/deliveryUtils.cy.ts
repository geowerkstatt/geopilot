import { ApiError } from "../../src/api/apiInterfaces";
import { isTransientPollingError, nextUnreachableDelay } from "../../src/pages/delivery/deliveryUtils";

describe("delivery utils", () => {
  it("polls an unreachable geopilot again after two seconds, then twice as long each time, at most thirty", () => {
    const previousDelays = [undefined, 2000, 4000, 8000, 16000, 30000];
    expect(previousDelays.map(previous => nextUnreachableDelay(previous))).to.deep.equal([
      2000, 4000, 8000, 16000, 30000, 30000,
    ]);
  });

  it("waits only while geopilot cannot be reached", () => {
    expect(isTransientPollingError(new ApiError("TypeError: Failed to fetch")), "network error").to.equal(true);
    for (const status of [502, 503, 504]) {
      expect(isTransientPollingError(new ApiError("Unreachable", status)), `status ${status}`).to.equal(true);
    }
    for (const status of [400, 404, 500]) {
      expect(isTransientPollingError(new ApiError("Refused", status)), `status ${status}`).to.equal(false);
    }
    expect(isTransientPollingError(new TypeError("job.steps is undefined")), "error of the wizard").to.equal(false);
  });
});
