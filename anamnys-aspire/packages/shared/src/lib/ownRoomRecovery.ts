// Own room: pure recovery policy (design/specs/2026-11-26-own-room-resilience-design.md §3). Framework-free and
// timer-free: the hook owns the clock, feeds connection state changes, the browser "online" event and a tick every
// second (all with `now` in ms), and performs the returned action. Nothing is logged here.

export type RecoveryAction = { type: "none" } | { type: "restart_ice" } | { type: "new_peer" } | { type: "give_up" };

export interface RecoveryState {
  // ICE restarts started since the last connected state.
  attempts: number;
  // Since when the connection has been "disconnected" (null when connected or not disconnected).
  disconnectedSince: number | null;
  // When the restart (or, in phase new_peer, the fresh peer) in flight was started.
  restartStartedAt: number | null;
  // When the next restart is due (null when none is scheduled).
  nextAt: number | null;
  phase: "ok" | "restarting" | "new_peer" | "gave_up";
}

export type RecoveryEvent =
  | { type: "connection"; state: RTCPeerConnectionState; now: number }
  | { type: "online"; now: number }
  | { type: "tick"; now: number };

export const RESTART_DISCONNECTED_MS = 3000;
export const RESTART_WAITS_MS = [0, 2000, 5000];
export const RESTART_TIMEOUT_MS = 10000;

const NONE: RecoveryAction = { type: "none" };

export function initialRecovery(): RecoveryState {
  return { attempts: 0, disconnectedSince: null, restartStartedAt: null, nextAt: null, phase: "ok" };
}

interface Result {
  state: RecoveryState;
  action: RecoveryAction;
}

// A restart is wanted: fires it at once when the wait is 0, otherwise schedules it.
function schedule(state: RecoveryState, now: number): Result {
  const next = { ...state, phase: "restarting" as const, nextAt: now + RESTART_WAITS_MS[state.attempts] };
  return fireIfDue(next, now);
}

function fireIfDue(state: RecoveryState, now: number): Result {
  if (state.nextAt === null || now < state.nextAt) return { state, action: NONE };
  return {
    state: { ...state, attempts: state.attempts + 1, restartStartedAt: now, nextAt: null },
    action: { type: "restart_ice" },
  };
}

// The restart (or the new peer) in flight did not reach connected.
function restartFailed(state: RecoveryState, now: number): Result {
  if (state.phase === "new_peer") {
    return { state: { ...state, phase: "gave_up", restartStartedAt: null }, action: { type: "give_up" } };
  }
  if (state.attempts >= RESTART_WAITS_MS.length) {
    return {
      state: { ...state, phase: "new_peer", restartStartedAt: now, nextAt: null },
      action: { type: "new_peer" },
    };
  }
  return schedule({ ...state, restartStartedAt: null }, now);
}

export function recover(state: RecoveryState, event: RecoveryEvent): Result {
  const { now } = event;

  if (event.type === "connection") {
    if (event.state === "connected") return { state: initialRecovery(), action: NONE };
    if (state.phase === "gave_up") return { state, action: NONE };
    if (event.state === "disconnected") {
      return {
        state: state.disconnectedSince === null ? { ...state, disconnectedSince: now } : state,
        action: NONE,
      };
    }
    if (event.state === "failed") {
      if (state.restartStartedAt !== null) return restartFailed(state, now);
      if (state.phase === "ok") return schedule(state, now);
    }
    return { state, action: NONE };
  }

  if (event.type === "online") {
    // Only meaningful once the connection is known to be down; during a restart the attempt is already running.
    if (state.phase === "ok" && state.disconnectedSince !== null) return schedule(state, now);
    return { state, action: NONE };
  }

  switch (state.phase) {
    case "ok":
      if (state.disconnectedSince !== null && now - state.disconnectedSince >= RESTART_DISCONNECTED_MS) {
        return schedule(state, now);
      }
      return { state, action: NONE };
    case "restarting":
      if (state.restartStartedAt !== null) {
        if (now - state.restartStartedAt >= RESTART_TIMEOUT_MS) return restartFailed(state, now);
        return { state, action: NONE };
      }
      return fireIfDue(state, now);
    case "new_peer":
      if (state.restartStartedAt !== null && now - state.restartStartedAt >= RESTART_TIMEOUT_MS) {
        return restartFailed(state, now);
      }
      return { state, action: NONE };
    default:
      return { state, action: NONE };
  }
}
