// Own room: the pre-join check as a pure state machine (design/specs/2026-11-21-own-room-call-design.md §1 "Pre-join
// check"). Shared by the patient and provider apps; use it with React's useReducer. Rules:
// - unsupported browser: cannot enter;
// - no microphone (denied, missing, failed): cannot enter;
// - camera denied or failed with the microphone OK: enter audio-only, with a notice;
// - TURN unreachable (no relay candidate): a warning only; the call still tries direct;
// - the speaker test tone is optional.

// pending: not asked yet or being asked. denied: the user or the browser refused (NotAllowedError, SecurityError).
// not_found: no such device (NotFoundError, OverconstrainedError). failed: present but unusable (NotReadableError:
// in use by another app; AbortError; anything else).
export type DeviceStatus = "pending" | "ok" | "denied" | "not_found" | "failed";

// idle: not started (no ICE servers yet). relay: our TURN answered (a relay candidate). no_relay: only direct
// candidates (TURN unreachable). failed: the test itself could not run.
export type ConnectivityStatus = "idle" | "testing" | "relay" | "no_relay" | "failed";

export type SpeakerStatus = "untested" | "played";

export interface PrejoinState {
  // null until checked.
  supported: boolean | null;
  mic: DeviceStatus;
  camera: DeviceStatus;
  speaker: SpeakerStatus;
  connectivity: ConnectivityStatus;
}

export type PrejoinEvent =
  | { type: "support"; supported: boolean }
  | { type: "media_requested" }
  | { type: "media"; mic: DeviceStatus; camera: DeviceStatus }
  | { type: "speaker_played" }
  | { type: "connectivity_started" }
  | { type: "connectivity"; result: "relay" | "no_relay" | "failed" };

export const initialPrejoinState: PrejoinState = {
  supported: null,
  mic: "pending",
  camera: "pending",
  speaker: "untested",
  connectivity: "idle",
};

export function prejoinReducer(state: PrejoinState, event: PrejoinEvent): PrejoinState {
  switch (event.type) {
    case "support":
      return { ...state, supported: event.supported };
    case "media_requested":
      return { ...state, mic: "pending", camera: "pending" };
    case "media":
      return { ...state, mic: event.mic, camera: event.camera };
    case "speaker_played":
      return { ...state, speaker: "played" };
    case "connectivity_started":
      return { ...state, connectivity: "testing" };
    case "connectivity":
      return { ...state, connectivity: event.result };
  }
}

export type PrejoinBlocker = "unsupported" | "checking" | "mic_denied" | "mic_missing" | "mic_failed";
export type PrejoinWarning = "audio_only" | "turn_unreachable" | "connectivity_failed";

export interface PrejoinVerdict {
  canEnter: boolean;
  // Enter without a camera (it was denied, is missing or failed while the microphone works).
  audioOnly: boolean;
  // The help for the browser's permission settings applies (something was denied).
  showPermissionHelp: boolean;
  blockers: PrejoinBlocker[];
  warnings: PrejoinWarning[];
}

// What the check allows. The connectivity test never blocks, and entering does not wait for it to finish.
export function prejoinVerdict(state: PrejoinState): PrejoinVerdict {
  const blockers: PrejoinBlocker[] = [];
  const warnings: PrejoinWarning[] = [];
  if (state.supported === false) blockers.push("unsupported");
  if (state.supported === null || state.mic === "pending") blockers.push("checking");
  if (state.mic === "denied") blockers.push("mic_denied");
  if (state.mic === "not_found") blockers.push("mic_missing");
  if (state.mic === "failed") blockers.push("mic_failed");
  const audioOnly = state.mic === "ok" && state.camera !== "ok" && state.camera !== "pending";
  if (audioOnly) warnings.push("audio_only");
  if (state.connectivity === "no_relay") warnings.push("turn_unreachable");
  if (state.connectivity === "failed") warnings.push("connectivity_failed");
  return {
    canEnter: blockers.length === 0,
    audioOnly,
    showPermissionHelp: state.mic === "denied" || state.camera === "denied",
    blockers,
    warnings,
  };
}

// A getUserMedia failure as a device status (DOMException names).
export function classifyMediaError(error: unknown): Exclude<DeviceStatus, "pending" | "ok"> {
  const name = (error as { name?: unknown } | null)?.name;
  switch (name) {
    case "NotAllowedError":
    case "PermissionDeniedError":
    case "SecurityError":
      return "denied";
    case "NotFoundError":
    case "DevicesNotFoundError":
    case "OverconstrainedError":
      return "not_found";
    default:
      return "failed";
  }
}
