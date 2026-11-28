// Screen Wake Lock helper shared by the provider recorder and the own room pages (moved from the provider's
// audioCapture.ts; design/specs/2026-11-26-own-room-resilience-design.md §5).

// Keeps the screen awake while recording where the browser supports it; re-acquire after the page is visible
// again (the browser releases it when the page is hidden).
export function createWakeLock() {
  let sentinel: WakeLockSentinel | null = null;
  // One request at a time: overlapping acquire() calls share it, so no sentinel is left unreleased.
  let pending: Promise<void> | null = null;
  let wanted = false;
  return {
    acquire: (): Promise<void> => {
      wanted = true;
      if (sentinel && !sentinel.released) return Promise.resolve();
      if (pending) return pending;
      if (!("wakeLock" in navigator) || document.visibilityState !== "visible") return Promise.resolve();
      pending = (async () => {
        try {
          const s = await navigator.wakeLock.request("screen");
          if (!wanted) void s.release().catch(() => undefined);
          else sentinel = s;
        } catch {
          // Denied (battery saver, permissions policy): recording goes on without it.
        } finally {
          pending = null;
        }
      })();
      return pending;
    },
    release: (): void => {
      wanted = false;
      const s = sentinel;
      sentinel = null;
      if (s && !s.released) void s.release().catch(() => undefined);
    },
  };
}
