import { useEffect, useState } from "react";

/** How long the admin pages wait after an answer before they load what can still change again. */
const reloadInterval = 15_000;

/**
 * Counts up `reloadInterval` after `loaded` last changed, as long as `active` holds, so that an effect that depends
 * on the count loads again. Waiting for the answer before the timer starts keeps the loads from overlapping.
 */
export const useReloadCount = (active: boolean, loaded: unknown): number => {
  const [count, setCount] = useState(0);

  useEffect(() => {
    if (!active) {
      return;
    }
    const timer = setTimeout(() => setCount(previous => previous + 1), reloadInterval);
    return () => clearTimeout(timer);
  }, [active, loaded]);

  return count;
};
