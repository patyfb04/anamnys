import type { StatsLike } from "@anamnys/shared/lib/ownRoomPeer";

// Own room: pure policy for automatic audio-only degradation (design/specs/2026-11-26-own-room-resilience-design.md
// §4). The hook samples getStats every 2 s, feeds `assess`, and performs the returned action on the video sender
// (replaceTrack). Nothing is logged here and no stats value leaves this module except through the returned sample.

export interface QualitySample {
  at: number;
  lossFraction: number | null;
  rttMs: number | null;
  availableKbps: number | null;
  bandwidthLimited: boolean;
  framesStalled: boolean;
}

export interface QualityState {
  poorSince: number | null;
  goodSince: number | null;
  // Video was paused by this policy (stays true while a manual pause or the camera being off blocks the resume).
  autoPaused: boolean;
  // "Só áudio" toggled by the user: never recovers by itself.
  manual: boolean;
  cameraOff: boolean;
}

export type QualityAction = "none" | "pause_video" | "resume_video";

export const POOR_FOR_MS = 8000;
export const GOOD_FOR_MS = 20000;

const MAX_LOSS = 0.1;
const MAX_RTT_MS = 600;
const MIN_KBPS = 150;

export function isPoor(s: QualitySample): boolean {
  return (
    (s.lossFraction !== null && s.lossFraction > MAX_LOSS) ||
    (s.rttMs !== null && s.rttMs > MAX_RTT_MS) ||
    (s.availableKbps !== null && s.availableKbps < MIN_KBPS) ||
    (s.bandwidthLimited && s.framesStalled)
  );
}

export function initialQuality(): QualityState {
  return { poorSince: null, goodSince: null, autoPaused: false, manual: false, cameraOff: false };
}

export function assess(state: QualityState, sample: QualitySample): { state: QualityState; action: QualityAction } {
  const blocked = state.manual || state.cameraOff;
  if (isPoor(sample)) {
    const poorSince = state.poorSince ?? sample.at;
    const next = { ...state, poorSince, goodSince: null };
    if (!state.autoPaused && !blocked && sample.at - poorSince >= POOR_FOR_MS) {
      return { state: { ...next, autoPaused: true }, action: "pause_video" };
    }
    return { state: next, action: "none" };
  }
  const goodSince = state.goodSince ?? sample.at;
  const next = { ...state, poorSince: null, goodSince };
  if (state.autoPaused && !blocked && sample.at - goodSince >= GOOD_FOR_MS) {
    return { state: { ...next, autoPaused: false, goodSince: null }, action: "resume_video" };
  }
  return { state: next, action: "none" };
}

export function setManualAudioOnly(state: QualityState, on: boolean): { state: QualityState; action: QualityAction } {
  if (state.manual === on) return { state, action: "none" };
  const next = { ...state, manual: on };
  const videoFlowing = !state.autoPaused && !state.cameraOff;
  if (on) return { state: next, action: videoFlowing ? "pause_video" : "none" };
  return { state: next, action: videoFlowing ? "resume_video" : "none" };
}

export function setCameraOff(state: QualityState, off: boolean): QualityState {
  return state.cameraOff === off ? state : { ...state, cameraOff: off };
}

const num = (v: unknown): number | null => (typeof v === "number" && Number.isFinite(v) ? v : null);
const isKind = (r: StatsLike, kind: "audio" | "video") => r.kind === kind || r.mediaType === kind;

export function sampleFrom(
  reports: Iterable<StatsLike>,
  previousFramesSent: number | null,
  at: number,
  // True after an automatic or manual pause (replaceTrack(null)): the video stats freeze then, so loss and rtt come
  // from the audio stream and the stall, bandwidth-limitation and bitrate-estimate signals are ignored (audio-only
  // traffic cannot lift the estimate above the threshold), or auto-resume could never fire.
  videoPaused: boolean,
): { sample: QualitySample; framesSent: number | null } {
  const byId = new Map<string, StatsLike>();
  for (const r of reports) byId.set(r.id, r);
  const all = [...byId.values()];

  const outbound = all.find((r) => r.type === "outbound-rtp" && isKind(r, "video"));
  const remote = all.find((r) => r.type === "remote-inbound-rtp" && isKind(r, videoPaused ? "audio" : "video"));

  let pair: StatsLike | undefined;
  for (const r of all) {
    if (r.type === "transport" && typeof r.selectedCandidatePairId === "string") {
      pair = byId.get(r.selectedCandidatePairId);
      if (pair) break;
    }
  }
  if (!pair) {
    const pairs = all.filter((r) => r.type === "candidate-pair");
    pair = pairs.find((p) => p.selected === true) ?? pairs.find((p) => p.nominated === true && p.state === "succeeded");
  }

  const framesSent = num(outbound?.framesSent);
  const rttSeconds = num(remote?.roundTripTime) ?? num(pair?.currentRoundTripTime);
  const bitrate = num(pair?.availableOutgoingBitrate);

  return {
    sample: {
      at,
      lossFraction: num(remote?.fractionLost),
      rttMs: rttSeconds === null ? null : rttSeconds * 1000,
      availableKbps: videoPaused || bitrate === null ? null : bitrate / 1000,
      bandwidthLimited: !videoPaused && outbound?.qualityLimitationReason === "bandwidth",
      framesStalled: !videoPaused && framesSent !== null && previousFramesSent !== null && framesSent <= previousFramesSent,
    },
    framesSent,
  };
}
