import { describe, expect, it } from "vitest";
import {
  assess,
  GOOD_FOR_MS,
  initialQuality,
  isPoor,
  POOR_FOR_MS,
  sampleFrom,
  setCameraOff,
  setManualAudioOnly,
  type QualitySample,
  type QualityState,
} from "./ownRoomQuality";
import type { StatsLike } from "./ownRoomPeer";

const good = (at: number): QualitySample => ({
  at,
  lossFraction: 0.01,
  rttMs: 80,
  availableKbps: 1500,
  bandwidthLimited: false,
  framesStalled: false,
});
const poor = (at: number): QualitySample => ({ ...good(at), lossFraction: 0.2 });

function feed(state: QualityState, samples: QualitySample[]) {
  let s = state;
  const actions: string[] = [];
  for (const sample of samples) {
    const r = assess(s, sample);
    s = r.state;
    actions.push(r.action);
  }
  return { state: s, actions };
}

describe("isPoor", () => {
  it("constants match the spec", () => {
    expect(POOR_FOR_MS).toBe(8000);
    expect(GOOD_FOR_MS).toBe(20000);
  });

  it("a healthy sample is not poor", () => expect(isPoor(good(0))).toBe(false));
  it("loss above 10 % is poor, exactly 10 % is not", () => {
    expect(isPoor({ ...good(0), lossFraction: 0.101 })).toBe(true);
    expect(isPoor({ ...good(0), lossFraction: 0.1 })).toBe(false);
  });
  it("rtt above 600 ms is poor, exactly 600 is not", () => {
    expect(isPoor({ ...good(0), rttMs: 601 })).toBe(true);
    expect(isPoor({ ...good(0), rttMs: 600 })).toBe(false);
  });
  it("available bitrate below 150 kbps is poor, exactly 150 is not", () => {
    expect(isPoor({ ...good(0), availableKbps: 149 })).toBe(true);
    expect(isPoor({ ...good(0), availableKbps: 150 })).toBe(false);
  });
  it("bandwidth limited needs stalled frames to be poor", () => {
    expect(isPoor({ ...good(0), bandwidthLimited: true })).toBe(false);
    expect(isPoor({ ...good(0), framesStalled: true })).toBe(false);
    expect(isPoor({ ...good(0), bandwidthLimited: true, framesStalled: true })).toBe(true);
  });
  it("missing fields are not poor", () => {
    expect(
      isPoor({ at: 0, lossFraction: null, rttMs: null, availableKbps: null, bandwidthLimited: false, framesStalled: false }),
    ).toBe(false);
  });
});

describe("assess", () => {
  it("pauses only after 8 s of poor samples, once", () => {
    const r = feed(initialQuality(), [poor(0), poor(2000), poor(7999), poor(8000), poor(10000), poor(30000)]);
    expect(r.actions).toEqual(["none", "none", "none", "pause_video", "none", "none"]);
    expect(r.state.autoPaused).toBe(true);
  });

  it("a good sample resets the poor timer", () => {
    const r = feed(initialQuality(), [poor(0), poor(6000), good(7000), poor(8000), poor(15999)]);
    expect(r.actions.every((a) => a === "none")).toBe(true);
    expect(feed(r.state, [poor(16000)]).actions).toEqual(["pause_video"]);
  });

  it("resumes after 20 s of good samples following an automatic pause", () => {
    const paused = feed(initialQuality(), [poor(0), poor(8000)]).state;
    const r = feed(paused, [good(10000), good(29999), good(30000), good(32000)]);
    expect(r.actions).toEqual(["none", "none", "resume_video", "none"]);
    expect(r.state.autoPaused).toBe(false);
  });

  it("a poor sample during recovery restarts the good timer", () => {
    const paused = feed(initialQuality(), [poor(0), poor(8000)]).state;
    const r = feed(paused, [good(10000), poor(20000), good(21000), good(40999), good(41000)]);
    expect(r.actions).toEqual(["none", "none", "none", "none", "resume_video"]);
  });

  it("can pause again in a later poor period", () => {
    const r = feed(initialQuality(), [poor(0), poor(8000), good(9000), good(29000), poor(30000), poor(38000)]);
    expect(r.actions).toEqual(["none", "pause_video", "none", "resume_video", "none", "pause_video"]);
  });

  it("never resumes while manual audio-only is on", () => {
    const paused = feed(initialQuality(), [poor(0), poor(8000)]).state;
    const manual = setManualAudioOnly(paused, true).state;
    const r = feed(manual, [good(10000), good(40000), good(60000)]);
    expect(r.actions).toEqual(["none", "none", "none"]);
    expect(r.state.autoPaused).toBe(true);
  });

  it("never resumes while the camera is off", () => {
    const paused = feed(initialQuality(), [poor(0), poor(8000)]).state;
    const r = feed(setCameraOff(paused, true), [good(10000), good(40000)]);
    expect(r.actions).toEqual(["none", "none"]);
  });

  it("does not pause when the camera is off or manual audio-only is on", () => {
    expect(feed(setCameraOff(initialQuality(), true), [poor(0), poor(9000)]).actions).toEqual(["none", "none"]);
    expect(feed(setManualAudioOnly(initialQuality(), true).state, [poor(0), poor(9000)]).actions).toEqual([
      "none",
      "none",
    ]);
  });
});

describe("setManualAudioOnly", () => {
  it("on pauses the video", () => {
    const r = setManualAudioOnly(initialQuality(), true);
    expect(r.action).toBe("pause_video");
    expect(r.state.manual).toBe(true);
  });

  it("on while already automatically paused or camera off changes nothing on the wire", () => {
    const paused = feed(initialQuality(), [poor(0), poor(8000)]).state;
    expect(setManualAudioOnly(paused, true).action).toBe("none");
    expect(setManualAudioOnly(setCameraOff(initialQuality(), true), true).action).toBe("none");
  });

  it("off resumes when not auto-paused and the camera is on", () => {
    const on = setManualAudioOnly(initialQuality(), true).state;
    const r = setManualAudioOnly(on, false);
    expect(r.action).toBe("resume_video");
    expect(r.state.manual).toBe(false);
  });

  it("off does not resume while auto-paused or with the camera off", () => {
    const paused = setManualAudioOnly(feed(initialQuality(), [poor(0), poor(8000)]).state, true).state;
    expect(setManualAudioOnly(paused, false).action).toBe("none");
    const camOff = setManualAudioOnly(setCameraOff(initialQuality(), true), true).state;
    expect(setManualAudioOnly(camOff, false).action).toBe("none");
  });

  it("toggling to the same value does nothing", () => {
    expect(setManualAudioOnly(initialQuality(), false).action).toBe("none");
  });
});

describe("sampleFrom", () => {
  const reports: StatsLike[] = [
    { id: "o1", type: "outbound-rtp", kind: "video", framesSent: 120, qualityLimitationReason: "bandwidth" },
    { id: "o2", type: "outbound-rtp", kind: "audio" },
    { id: "r1", type: "remote-inbound-rtp", kind: "audio", fractionLost: 0.5, roundTripTime: 9 },
    { id: "r2", type: "remote-inbound-rtp", kind: "video", fractionLost: 0.07, roundTripTime: 0.25 },
    { id: "t", type: "transport", selectedCandidatePairId: "p1" },
    { id: "p0", type: "candidate-pair", availableOutgoingBitrate: 1 },
    { id: "p1", type: "candidate-pair", availableOutgoingBitrate: 800000 },
  ];

  it("reads loss, rtt in ms, kbps and bandwidth limitation", () => {
    const { sample, framesSent } = sampleFrom(reports, 100, 5000, false);
    expect(sample).toEqual({
      at: 5000,
      lossFraction: 0.07,
      rttMs: 250,
      availableKbps: 800,
      bandwidthLimited: true,
      framesStalled: false,
    });
    expect(framesSent).toBe(120);
  });

  it("flags stalled frames when the counter did not advance", () => {
    expect(sampleFrom(reports, 120, 0, false).sample.framesStalled).toBe(true);
  });

  it("does not flag stalled frames without a previous count", () => {
    expect(sampleFrom(reports, null, 0, false).sample.framesStalled).toBe(false);
  });

  it("returns nulls for missing fields", () => {
    const { sample, framesSent } = sampleFrom([{ id: "x", type: "outbound-rtp", kind: "video" }], null, 7, false);
    expect(sample).toEqual({
      at: 7,
      lossFraction: null,
      rttMs: null,
      availableKbps: null,
      bandwidthLimited: false,
      framesStalled: false,
    });
    expect(framesSent).toBeNull();
  });

  it("while video is paused ignores the frozen video stats and reads audio loss and rtt", () => {
    const { sample, framesSent } = sampleFrom(reports, 120, 5000, true);
    expect(sample).toEqual({
      at: 5000,
      lossFraction: 0.5,
      rttMs: 9000,
      availableKbps: null,
      bandwidthLimited: false,
      framesStalled: false,
    });
    expect(framesSent).toBe(120);
    expect(isPoor(sample)).toBe(true);
  });

  it("while video is paused a low bitrate estimate is ignored", () => {
    const low = reports
      .map((r) => (r.id === "r1" ? { ...r, fractionLost: 0.01, roundTripTime: 0.08 } : r))
      .map((r) => (r.id === "p1" ? { ...r, availableOutgoingBitrate: 60000 } : r));
    const paused = sampleFrom(low, 120, 5000, true).sample;
    expect(paused.availableKbps).toBeNull();
    expect(isPoor(paused)).toBe(false);
    expect(sampleFrom(low, 120, 5000, false).sample.availableKbps).toBe(60);
  });

  it("while video is paused a bandwidth reason with stalled frames is not poor", () => {
    const calm = reports.map((r) => (r.id === "r1" ? { ...r, fractionLost: 0.01, roundTripTime: 0.08 } : r));
    const { sample } = sampleFrom(calm, 120, 5000, true);
    expect(isPoor(sample)).toBe(false);
    expect(isPoor(sampleFrom(calm, 120, 5000, false).sample)).toBe(true);
  });

  it("while video is paused without audio stats loss and rtt are null", () => {
    const noAudio = reports.filter((r) => r.id !== "r1");
    const { sample } = sampleFrom(noAudio, 120, 0, true);
    expect(sample.lossFraction).toBeNull();
    expect(sample.rttMs).toBeNull();
  });

  it("handles an empty report", () => {
    expect(sampleFrom([], 5, 1, false).sample.lossFraction).toBeNull();
  });
});
