import { describe, expect, it } from "vitest";
import {
  ActivityTimeline,
  AdaptiveFloor,
  BATCH_SLOTS,
  FLOOR_MARGIN_DB,
  MAX_BATCH_SLOTS,
  MAX_SLOTS,
  MIN_READINGS,
  PATIENT_ACTIVE,
  PROVIDER_ACTIVE,
  encodeSlot,
  sendsTimeline,
  slotOf,
  toDb,
} from "./speechActivity";

// 16 kHz: 1600 samples per 100 ms slot.
const at = (slot: number, within = 0) => slot * 1600 + within;
const QUIET = 0.001; // -60 dBFS
const LOUD = 0.1; // -20 dBFS

// A timeline whose floors already know the room: quiet readings at the very start (they leave slot 0 with no one active),
// so LOUD reads as active and QUIET does not.
function warmed(): ActivityTimeline {
  const t = new ActivityTimeline();
  for (let i = 0; i < 20; i++) t.record(at(0), { provider: QUIET * 2, patient: QUIET * 2 });
  return t;
}

describe("slotOf", () => {
  it("indexes by recorded samples: samples / 16 = ms, slot = floor(ms / 100)", () => {
    expect(slotOf(0)).toBe(0);
    expect(slotOf(1599)).toBe(0);
    expect(slotOf(1600)).toBe(1);
    expect(slotOf(16000 * 60)).toBe(600);
  });
});

describe("encodeSlot", () => {
  it("sets bit 0 for the provider and bit 1 for the patient, never bit 7", () => {
    expect(encodeSlot(false, false)).toBe(0);
    expect(encodeSlot(true, false)).toBe(PROVIDER_ACTIVE);
    expect(encodeSlot(false, true)).toBe(PATIENT_ACTIVE);
    expect(encodeSlot(true, true)).toBe(0x03);
  });
});

describe("toDb", () => {
  it("maps RMS to dBFS and clamps silence", () => {
    expect(toDb(1)).toBe(0);
    expect(toDb(0.1)).toBeCloseTo(-20);
    expect(toDb(0)).toBe(-100);
  });
});

describe("AdaptiveFloor", () => {
  it("is the running 20th percentile of the levels seen", () => {
    const f = new AdaptiveFloor();
    // 8 quiet readings at -60 dB, 2 at -40 and 10 loud at -20: the 20th percentile is -60.
    for (let i = 0; i < 8; i++) f.push(0.001);
    for (let i = 0; i < 2; i++) f.push(0.01);
    for (let i = 0; i < 10; i++) f.push(0.1);
    expect(f.floorDb()).toBe(-60);
  });

  it("calls a level active only above floor + margin", () => {
    const f = new AdaptiveFloor();
    for (let i = 0; i < 20; i++) f.push(0.003); // about -50 dB
    expect(f.floorDb()).toBe(-50);
    expect(f.push(0.003)).toBe(false);
    expect(f.push(Math.pow(10, (-50 + FLOOR_MARGIN_DB - 2) / 20))).toBe(false);
    expect(f.push(Math.pow(10, (-50 + FLOOR_MARGIN_DB + 1) / 20))).toBe(true);
  });

  it("follows a louder room: the floor rises with the background", () => {
    const f = new AdaptiveFloor();
    for (let i = 0; i < 10; i++) f.push(0.001);
    for (let i = 0; i < 100; i++) f.push(0.01);
    expect(f.floorDb()).toBe(-40);
    expect(f.push(0.02)).toBe(false);
  });

  it("is never active below the absolute minimum", () => {
    const f = new AdaptiveFloor();
    for (let i = 0; i < 20; i++) f.push(0.000056); // about -85 dB
    expect(f.push(0.0005)).toBe(false); // -66 dB: 19 dB over the floor, but under -60 dBFS
  });

  it("ignores digital silence: it reads inactive and does not pull the floor down", () => {
    const f = new AdaptiveFloor();
    for (let i = 0; i < 20; i++) expect(f.push(0)).toBe(false);
    for (let i = 0; i < 20; i++) f.push(0.00003); // -90 dB, still silence
    expect(f.floorDb()).toBe(-100); // nothing counted yet
    for (let i = 0; i < 20; i++) f.push(0.003);
    expect(f.floorDb()).toBe(-50);
    for (let i = 0; i < 50; i++) f.push(0);
    expect(f.floorDb()).toBe(-50);
    expect(f.push(0.03)).toBe(true);
  });

  it("reads nothing active before MIN_READINGS readings (warm-up)", () => {
    const f = new AdaptiveFloor();
    for (let i = 0; i < 10; i++) f.push(0.001);
    for (let i = 10; i < MIN_READINGS - 1; i++) expect(f.push(0.1)).toBe(false);
    expect(f.push(0.1)).toBe(true); // the 20th reading
  });

  it("reads an absent source as inactive without touching the floor", () => {
    const f = new AdaptiveFloor();
    for (let i = 0; i < 20; i++) f.push(0.001);
    expect(f.push(null)).toBe(false);
    expect(f.floorDb()).toBe(-60);
  });
});

describe("ActivityTimeline", () => {
  it("encodes who was active in each slot", () => {
    const t = warmed();
    t.record(at(0), { provider: LOUD, patient: QUIET });
    t.record(at(1), { provider: QUIET, patient: LOUD });
    t.record(at(2), { provider: LOUD, patient: LOUD });
    t.record(at(3), { provider: QUIET, patient: QUIET });
    t.record(at(4), { provider: QUIET, patient: QUIET });
    expect(t.pending(false)).toEqual([{ fromSlot: 0, slots: Uint8Array.from([1, 2, 3, 0]) }]);
  });

  it("ORs readings that fall in the same slot", () => {
    const t = warmed();
    t.record(at(0, 100), { provider: LOUD, patient: QUIET });
    t.record(at(0, 900), { provider: QUIET, patient: LOUD });
    expect(t.pending(true)).toEqual([{ fromSlot: 0, slots: Uint8Array.from([3]) }]);
  });

  it("holds back the slot still being recorded until the final batch", () => {
    const t = warmed();
    t.record(at(0), { provider: LOUD });
    t.record(at(1), { provider: LOUD });
    expect(t.pending(false)).toEqual([{ fromSlot: 0, slots: Uint8Array.from([1]) }]);
    expect(t.pending(true)).toEqual([{ fromSlot: 0, slots: Uint8Array.from([1, 1]) }]);
  });

  it("never sends bit 7", () => {
    const t = warmed();
    for (let s = 0; s < 10; s++) t.record(at(s), { provider: LOUD, patient: LOUD });
    for (const b of t.pending(true)) expect(b.slots.every((x) => (x & 0x80) === 0)).toBe(true);
  });

  it("adds no slots for a paused or suspended stretch: the samples do not advance and no reading is taken", () => {
    const t = warmed();
    t.record(at(0), { provider: LOUD });
    t.record(at(1), { provider: LOUD });
    // Paused: readings arrive but capture is off, and the recorded samples stand still.
    t.record(at(1, 800), { provider: QUIET, patient: LOUD }, false);
    t.record(at(1, 800), { provider: QUIET, patient: LOUD }, false);
    // Resumed: the next slot is the one right after.
    t.record(at(2), { patient: LOUD });
    expect(t.pending(true)).toEqual([{ fromSlot: 0, slots: Uint8Array.from([1, 1, 2]) }]);
  });

  it("fills a short skip (a late reading) with the reading that follows it", () => {
    const t = warmed();
    t.record(at(0), { provider: LOUD });
    t.record(at(3), { patient: LOUD });
    expect(t.pending(true)).toEqual([{ fromSlot: 0, slots: Uint8Array.from([1, 2, 2, 2]) }]);
  });

  it("leaves a long stretch without readings uncovered and sends the runs apart", () => {
    const t = warmed();
    t.record(at(0), { provider: LOUD });
    t.record(at(1), { provider: LOUD });
    // A stretch recorded with a one-microphone method: no readings.
    t.record(at(50), { patient: LOUD });
    t.record(at(51), { patient: LOUD });
    expect(t.pending(true)).toEqual([
      { fromSlot: 0, slots: Uint8Array.from([1, 1]) },
      { fromSlot: 50, slots: Uint8Array.from([2, 2]) },
    ]);
  });

  it("moves forward only: what was sent is not sent again", () => {
    const t = warmed();
    for (let s = 0; s < 5; s++) t.record(at(s), { provider: LOUD });
    const [first] = t.pending(false);
    t.sentUpTo(first.fromSlot + first.slots.length);
    expect(t.pending(false)).toEqual([]);
    for (let s = 5; s < 8; s++) t.record(at(s), { patient: LOUD });
    expect(t.pending(true)).toEqual([{ fromSlot: 4, slots: Uint8Array.from([1, 2, 2, 2]) }]);
  });

  it("is due once a batch of 5 s of complete slots is waiting", () => {
    const t = warmed();
    for (let s = 0; s < BATCH_SLOTS; s++) t.record(at(s), { provider: LOUD });
    expect(t.due()).toBe(false);
    t.record(at(BATCH_SLOTS), { provider: LOUD });
    expect(t.due()).toBe(true);
    t.sentUpTo(BATCH_SLOTS);
    expect(t.due()).toBe(false);
  });

  it("ignores readings past 4 hours of slots", () => {
    const t = warmed();
    t.record(at(MAX_SLOTS - 1), { provider: LOUD });
    t.record(at(MAX_SLOTS), { provider: LOUD });
    expect(t.pending(true)).toEqual([
      { fromSlot: 0, slots: Uint8Array.from([0]) },
      { fromSlot: MAX_SLOTS - 1, slots: Uint8Array.from([1]) },
    ]);
  });

  it("splits a run longer than one batch into successive capped batches", () => {
    const t = warmed();
    const n = MAX_BATCH_SLOTS * 2 + 10;
    for (let s = 1; s <= n; s++) t.record(at(s), { provider: LOUD });
    const batches = t.pending(true);
    expect(batches.map((b) => [b.fromSlot, b.slots.length])).toEqual([
      [0, MAX_BATCH_SLOTS],
      [MAX_BATCH_SLOTS, MAX_BATCH_SLOTS],
      [MAX_BATCH_SLOTS * 2, 11],
    ]);
    expect(batches.every((b) => b.slots.length <= MAX_BATCH_SLOTS)).toBe(true);
  });

  it("take() sends capped batches in order and moves on only when acked", () => {
    const t = warmed();
    for (let s = 1; s <= MAX_BATCH_SLOTS + 5; s++) t.record(at(s), { provider: LOUD });
    const first = t.take(true)!;
    expect([first.fromSlot, first.slots.length]).toEqual([0, MAX_BATCH_SLOTS]);
    t.acked();
    const second = t.take(true)!;
    expect([second.fromSlot, second.slots.length]).toEqual([MAX_BATCH_SLOTS, 6]);
    t.acked();
    expect(t.take(true)).toBeNull();
  });

  it("resends exactly the batch in flight after a lost answer, never merged with newer slots", () => {
    const t = warmed();
    for (let s = 1; s <= 5; s++) t.record(at(s), { provider: LOUD });
    const sent = t.take(false)!;
    expect(sent).toEqual({ fromSlot: 0, slots: Uint8Array.from([0, 1, 1, 1, 1]) });
    // The connection drops before the answer; recording goes on.
    for (let s = 6; s <= 20; s++) t.record(at(s), { patient: LOUD });
    const again = t.take(false)!;
    expect(again).toEqual({ fromSlot: 0, slots: Uint8Array.from([0, 1, 1, 1, 1]) });
    // The server already had it ("gap"): move past it, then the newer slots follow on their own.
    t.acked();
    expect(t.take(false)).toEqual({ fromSlot: 5, slots: Uint8Array.from([1, ...Array(14).fill(2)]) });
  });

  it("record() after sentUpTo past the latest slot only adds slots past what was sent", () => {
    const t = warmed();
    for (let s = 1; s <= 2; s++) t.record(at(s), { provider: LOUD });
    t.sentUpTo(10);
    t.record(at(5), { patient: LOUD }); // already sent: ignored
    t.record(at(12), { patient: LOUD }); // 10 slots after the last reading: not filled
    expect(t.pending(true)).toEqual([{ fromSlot: 12, slots: Uint8Array.from([2]) }]);

    const u = warmed();
    for (let s = 1; s <= 2; s++) u.record(at(s), { provider: LOUD });
    u.sentUpTo(4);
    u.record(at(5), { patient: LOUD }); // a short skip: filled, but only from the first unsent slot
    expect(u.pending(true)).toEqual([{ fromSlot: 4, slots: Uint8Array.from([2, 2]) }]);
  });

  it("clear zeroes and forgets everything", () => {
    const t = warmed();
    t.record(at(0), { provider: LOUD });
    t.clear();
    expect(t.pending(true)).toEqual([]);
  });
});

describe("sendsTimeline", () => {
  it("only the own room and direct capture, in the session mode", () => {
    expect(sendsTimeline("session", "room")).toBe(true);
    expect(sendsTimeline("session", "online_capture")).toBe(true);
    expect(sendsTimeline("session", "online_speaker")).toBe(false);
    expect(sendsTimeline("session", "in_person")).toBe(false);
    expect(sendsTimeline("dictation", "room")).toBe(false);
    expect(sendsTimeline("dictation", "in_person")).toBe(false);
  });
});
