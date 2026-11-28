import { describe, expect, it } from "vitest";
import {
  initialRecovery,
  recover,
  RESTART_DISCONNECTED_MS,
  RESTART_TIMEOUT_MS,
  RESTART_WAITS_MS,
  type RecoveryEvent,
  type RecoveryState,
} from "./ownRoomRecovery";

function run(state: RecoveryState, ...events: RecoveryEvent[]) {
  let s = state;
  const actions: string[] = [];
  for (const e of events) {
    const r = recover(s, e);
    s = r.state;
    actions.push(r.action.type);
  }
  return { state: s, actions };
}

const conn = (state: RTCPeerConnectionState, now: number): RecoveryEvent => ({ type: "connection", state, now });
const tick = (now: number): RecoveryEvent => ({ type: "tick", now });

describe("recover", () => {
  it("constants match the spec", () => {
    expect(RESTART_DISCONNECTED_MS).toBe(3000);
    expect(RESTART_WAITS_MS).toEqual([0, 2000, 5000]);
    expect(RESTART_TIMEOUT_MS).toBe(10000);
  });

  it("disconnected for 2.9 s does nothing", () => {
    const { actions } = run(initialRecovery(), conn("connected", 0), conn("disconnected", 1000), tick(3900));
    expect(actions).toEqual(["none", "none", "none"]);
  });

  it("disconnected for 3 s restarts ICE once", () => {
    const { actions } = run(initialRecovery(), conn("connected", 0), conn("disconnected", 1000), tick(4000), tick(5000));
    expect(actions).toEqual(["none", "none", "restart_ice", "none"]);
  });

  it("failed restarts immediately", () => {
    const { actions, state } = run(initialRecovery(), conn("connected", 0), conn("failed", 500));
    expect(actions).toEqual(["none", "restart_ice"]);
    expect(state.attempts).toBe(1);
    expect(state.phase).toBe("restarting");
  });

  it("waits 0, 2 and 5 s between restarts and counts a timeout as failed", () => {
    let s = run(initialRecovery(), conn("failed", 0)).state;
    // first restart started at 0, times out at 10000; second due 2 s later
    let r = run(s, tick(9999), tick(10000), tick(11999), tick(12000));
    expect(r.actions).toEqual(["none", "none", "none", "restart_ice"]);
    s = r.state;
    expect(s.attempts).toBe(2);
    // second restart started at 12000, times out at 22000; third due 5 s later
    r = run(s, tick(22000), tick(26999), tick(27000));
    expect(r.actions).toEqual(["none", "none", "restart_ice"]);
    expect(r.state.attempts).toBe(3);
  });

  it("after three failed restarts asks for a new peer once, then gives up after the timeout", () => {
    let s = run(initialRecovery(), conn("failed", 0), tick(10000), tick(12000), tick(22000), tick(27000)).state;
    expect(s.attempts).toBe(3);
    let r = run(s, tick(37000), tick(37001));
    expect(r.actions).toEqual(["new_peer", "none"]);
    expect(r.state.phase).toBe("new_peer");
    s = r.state;
    r = run(s, tick(46999), tick(47000), tick(48000));
    expect(r.actions).toEqual(["none", "give_up", "none"]);
    expect(r.state.phase).toBe("gave_up");
  });

  it("failed while a restart is in flight counts that restart as failed at once", () => {
    const { actions, state } = run(initialRecovery(), conn("failed", 0), conn("failed", 1000), tick(3000));
    expect(actions).toEqual(["restart_ice", "none", "restart_ice"]);
    expect(state.attempts).toBe(2);
  });

  it("failed while the new peer is connecting gives up", () => {
    const { actions } = run(
      initialRecovery(),
      conn("failed", 0),
      tick(10000),
      tick(12000),
      tick(22000),
      tick(27000),
      tick(37000),
      conn("failed", 38000),
    );
    expect(actions.slice(-2)).toEqual(["new_peer", "give_up"]);
  });

  it("connected resets everything", () => {
    const r = run(initialRecovery(), conn("failed", 0), tick(10000), conn("connected", 10500));
    expect(r.state).toEqual(initialRecovery());
    expect(r.actions[2]).toBe("none");
  });

  it("connected after giving up resets too", () => {
    const s = run(
      initialRecovery(),
      conn("failed", 0),
      tick(10000),
      tick(12000),
      tick(22000),
      tick(27000),
      tick(37000),
      tick(47000),
    ).state;
    expect(s.phase).toBe("gave_up");
    expect(recover(s, conn("connected", 48000)).state).toEqual(initialRecovery());
  });

  it("online while connected does nothing", () => {
    const { actions } = run(initialRecovery(), conn("connected", 0), { type: "online", now: 1000 }, tick(2000));
    expect(actions).toEqual(["none", "none", "none"]);
  });

  it("online while not connected restarts immediately", () => {
    const { actions } = run(
      initialRecovery(),
      conn("connected", 0),
      conn("disconnected", 1000),
      { type: "online", now: 2000 },
    );
    expect(actions).toEqual(["none", "none", "restart_ice"]);
  });

  it("online during a restart in flight does not start another", () => {
    const { actions } = run(initialRecovery(), conn("failed", 0), { type: "online", now: 1000 });
    expect(actions).toEqual(["restart_ice", "none"]);
  });

  it("emits exactly one action per due time", () => {
    const { actions } = run(initialRecovery(), conn("failed", 0), tick(1), tick(2), tick(9999));
    expect(actions).toEqual(["restart_ice", "none", "none", "none"]);
  });
});
