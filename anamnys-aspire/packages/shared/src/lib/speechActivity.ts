// Speech activity timeline (design/specs/2026-12-04-speech-markers-design.md §4): who was audible in each 100 ms slot of
// the recorded audio, for the own room and direct capture, where the provider (microphone) and the patient (call) are
// separate sources. Pure, so it runs under Vitest; the recorder feeds it the sources' RMS levels.
//
// Only one byte per slot leaves the browser (bit 0 provider, bit 1 patient), never audio.
import type { RecordingSource } from "./types";

export const SLOT_MS = 100;
// 16 kHz PCM: samples / 16 = ms.
export const SAMPLES_PER_SLOT = 16 * SLOT_MS;
// 4 hours of slots: the server refuses anything past it.
export const MAX_SLOTS = 144_000;
// A batch at most every 5 s of recorded audio.
export const BATCH_SLOTS = 50;
export const PROVIDER_ACTIVE = 0x01;
export const PATIENT_ACTIVE = 0x02;
// The adaptive floor: running 20th percentile of the source's levels; active above it by the margin.
export const FLOOR_PERCENTILE = 0.2;
export const FLOOR_MARGIN_DB = 10;
// Never active below this level, whatever the floor (a muted or digitally silent source has a floor of MIN_DB).
export const MIN_ACTIVE_DB = -60;
const MIN_DB = -100;
// At or below this the source is digitally silent (muted): ignored by the floor.
export const SILENCE_DB = -90;
// Readings a floor needs before anything reads active.
export const MIN_READINGS = 20;
// The most slots in one SendActivity batch (about 5.4 KB of base64, well under SignalR's 32 KB message limit).
export const MAX_BATCH_SLOTS = 4000;
// A skip of up to this many slots between two readings is a late reading and is filled with the one that follows; a
// longer one is a stretch without readings (another method) and stays uncovered.
const MAX_FILL_SLOTS = 5;
// Internal only: the slot has a reading. Stripped before sending (the server sets its own bit 7).
const HAS_READING = 0x80;

// Only the session mode with a source that keeps the two sides apart sends a timeline.
export const sendsTimeline = (mode: "session" | "dictation", source: RecordingSource): boolean =>
  mode === "session" && (source === "room" || source === "online_capture");

export const slotOf = (samples: number): number => Math.floor(samples / SAMPLES_PER_SLOT);

export const encodeSlot = (provider: boolean, patient: boolean): number =>
  (provider ? PROVIDER_ACTIVE : 0) | (patient ? PATIENT_ACTIVE : 0);

// RMS (0..1) as dBFS, clamped at MIN_DB.
export const toDb = (rms: number): number => (rms > 0 ? Math.max(MIN_DB, 20 * Math.log10(rms)) : MIN_DB);

// One source's noise floor, learnt from its own levels (1 dB bins from MIN_DB to 0).
export class AdaptiveFloor {
  private readonly bins = new Uint32Array(-MIN_DB + 1);
  private count = 0;

  // Adds a reading and says whether it is speech-loud for this source. Null: the source is not in the recording.
  // Digital silence (a muted call yields zeros) is not a room: it reads inactive and does not pull the floor down.
  // Warm-up: until MIN_READINGS readings (about 1 s at two readings per slot) the floor is not known yet, so nothing
  // reads active; speech in that first second is lost to the timeline, never misattributed.
  push(rms: number | null | undefined): boolean {
    if (rms == null || !Number.isFinite(rms)) return false;
    const db = toDb(Math.abs(rms));
    if (db <= SILENCE_DB) return false;
    this.bins[Math.min(-MIN_DB, Math.max(0, Math.round(db) - MIN_DB))]++;
    this.count++;
    return this.count >= MIN_READINGS && db >= MIN_ACTIVE_DB && db >= this.floorDb() + FLOOR_MARGIN_DB;
  }

  floorDb(): number {
    if (this.count === 0) return MIN_DB;
    const rank = Math.max(1, Math.ceil(this.count * FLOOR_PERCENTILE));
    let seen = 0;
    for (let i = 0; i < this.bins.length; i++) {
      seen += this.bins[i];
      if (seen >= rank) return i + MIN_DB;
    }
    return 0;
  }
}

export interface ActivityLevels {
  // RMS 0..1 of the microphone; null or absent when it is not in the recording (muted, lost).
  provider?: number | null;
  // RMS 0..1 of the call; null or absent when no call audio is mixed.
  patient?: number | null;
}

export interface ActivityBatch {
  fromSlot: number;
  slots: Uint8Array;
}

export class ActivityTimeline {
  private slots = new Uint8Array(3000);
  private readonly provider = new AdaptiveFloor();
  private readonly patient = new AdaptiveFloor();
  // The slot of the latest reading (-1 before any).
  private last = -1;
  // Slots before this one were sent (or answered as already there).
  private sent = 0;
  // The batch sent and not answered yet.
  private inFlight: ActivityBatch | null = null;

  // A reading of both sources. samples: the recorded samples so far (16 kHz), so the slot is recorded-audio time; a
  // paused or suspended stretch is not recorded, so it neither advances the samples nor takes readings (capturing false).
  record(samples: number, levels: ActivityLevels, capturing = true): void {
    if (!capturing) return;
    const slot = slotOf(samples);
    if (slot < 0 || slot >= MAX_SLOTS || slot < this.sent || slot < this.last) return;
    const mask = encodeSlot(this.provider.push(levels.provider), this.patient.push(levels.patient)) | HAS_READING;
    this.ensure(slot + 1);
    const from = this.last >= 0 && slot - this.last <= MAX_FILL_SLOTS ? Math.max(this.last + 1, this.sent) : slot;
    for (let s = from; s < slot; s++) this.slots[s] = mask;
    this.slots[slot] |= mask;
    this.last = slot;
  }

  // Complete slots waiting to be sent (the slot of the latest reading may still change).
  private waiting(): number {
    return Math.max(0, this.last - this.sent);
  }

  // A batch's worth of complete slots is waiting.
  due(): boolean {
    return this.waiting() >= BATCH_SLOTS;
  }

  // The unsent slots as runs of slots with readings, in order, each at most MAX_BATCH_SLOTS long; the latest slot only
  // when final (the recording ended). A preview: nothing is marked.
  pending(final: boolean): ActivityBatch[] {
    const out: ActivityBatch[] = [];
    for (let b = this.batchFrom(this.sent, final); b; b = this.batchFrom(b.fromSlot + b.slots.length, final)) out.push(b);
    return out;
  }

  // The batch to send now: the one in flight while its answer is missing (resent as it was, never merged with newer
  // slots, so a "gap" for it only means the server already has it), else the next pending one. Null when none.
  take(final: boolean): ActivityBatch | null {
    if (!this.inFlight) this.inFlight = this.batchFrom(this.sent, final);
    return this.inFlight;
  }

  // The batch from take() was answered accepted or gap: the server holds it.
  acked(): void {
    const b = this.inFlight;
    if (!b) return;
    this.inFlight = null;
    this.sentUpTo(b.fromSlot + b.slots.length);
    b.slots.fill(0);
  }

  // The server holds (or already held) every slot before end.
  sentUpTo(end: number): void {
    this.sent = Math.max(this.sent, end);
  }

  // Zeroes the slots (derived from audio, so dropped with it).
  clear(): void {
    this.slots.fill(0);
    this.slots = new Uint8Array(0);
    this.inFlight?.slots.fill(0);
    this.inFlight = null;
    this.last = -1;
    this.sent = 0;
  }

  // The first run of slots with readings at or after from, capped at MAX_BATCH_SLOTS.
  private batchFrom(from: number, final: boolean): ActivityBatch | null {
    const end = final ? this.last + 1 : this.last;
    let s = Math.max(from, this.sent);
    while (s < end && (this.slots[s] & HAS_READING) === 0) s++;
    const start = s;
    const stop = Math.min(end, start + MAX_BATCH_SLOTS);
    while (s < stop && (this.slots[s] & HAS_READING) !== 0) s++;
    if (s === start) return null;
    return { fromSlot: start, slots: this.slots.slice(start, s).map((b) => b & (PROVIDER_ACTIVE | PATIENT_ACTIVE)) };
  }

  private ensure(length: number): void {
    if (length <= this.slots.length) return;
    const grown = new Uint8Array(Math.min(MAX_SLOTS, Math.max(length, this.slots.length * 2)));
    grown.set(this.slots);
    this.slots.fill(0);
    this.slots = grown;
  }
}
