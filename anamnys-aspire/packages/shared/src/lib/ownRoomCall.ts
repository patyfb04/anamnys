import type { RoomEndReason, RoomJoinStatus, RoomRole } from "@anamnys/shared/lib/ownRoomHub";

// Own room: the call as a pure state machine, for either side (design/specs/2026-11-21-own-room-call-design.md §1
// "In-call", §5). Use it with React's useReducer and read the screen from callPhase(). The server sends the room's
// state events (Admitted, PeerJoined…) during the Join, so they can arrive before the Join's ack: the state keeps flags
// and the phase is derived, never overwritten by a late ack.

export type HubStatus = "connecting" | "connected" | "reconnecting" | "lost";

// idle: no peer connection. negotiating: offer/answer/ICE in progress. connected: media flows. lost: the peer connection
// went disconnected or failed (H2-1: a simple retry; a full ICE restart is H2-2).
export type MediaStatus = "idle" | "negotiating" | "connected" | "lost";

// The end of this connection's story: replaced (the same person opened the room in another tab or device), ended (the
// provider ended the room), revoked (a regenerated link voided the patient's pass), left (this side left), not_open
// (outside the window), failed (not_found/forbidden: nothing to retry).
export type CallTerminal = "replaced" | "ended" | "revoked" | "left" | "not_open" | "failed";

export interface CallState {
  role: RoomRole;
  hub: HubStatus;
  // The Join of the current connection answered ok (or the server already sent the room's state).
  joined: boolean;
  // occupied / not_joined: the caller retries the Join with backoff; shown as "reconectando…".
  rejoining: boolean;
  // Patient: admitted by the provider. Kept across a reconnection (the server re-admits a returning patient).
  admitted: boolean;
  // Provider: a patient is connected and waiting to be admitted.
  patientWaiting: boolean;
  // The other side is connected and the call is on (PeerJoined until PeerLeft).
  peerPresent: boolean;
  media: MediaStatus;
  // The selected candidate pair goes through TURN; null until known.
  relay: boolean | null;
  // "Gravando para transcrição" (patient): the hub's Recording(bool) event.
  recording: boolean;
  terminal: CallTerminal | null;
}

export type CallEvent =
  | { type: "hub_connecting" }
  | { type: "hub_connected" }
  | { type: "hub_reconnecting" }
  | { type: "hub_reconnected" }
  | { type: "hub_closed" }
  | { type: "join_ack"; status: RoomJoinStatus }
  | { type: "patient_waiting" }
  | { type: "admitted" }
  | { type: "peer_joined" }
  | { type: "peer_left" }
  | { type: "replaced" }
  | { type: "ended"; reason: RoomEndReason }
  | { type: "media_state"; state: RTCPeerConnectionState }
  | { type: "relay"; relay: boolean }
  | { type: "recording"; recording: boolean }
  | { type: "leave" }
  | { type: "retry" };

export function initialCallState(role: RoomRole): CallState {
  return {
    role,
    hub: "connecting",
    joined: false,
    rejoining: false,
    admitted: false,
    patientWaiting: false,
    peerPresent: false,
    media: "idle",
    relay: null,
    recording: false,
    terminal: null,
  };
}

export function callReducer(state: CallState, event: CallEvent): CallState {
  // A terminal state only leaves through an explicit retry.
  if (state.terminal && event.type !== "retry") return state;
  switch (event.type) {
    case "hub_connecting":
      return { ...state, hub: "connecting", joined: false };
    case "hub_connected":
      return { ...state, hub: "connected" };
    case "hub_reconnecting":
      return { ...state, hub: "reconnecting", joined: false };
    case "hub_reconnected":
      // A new connection: it must Join again before it holds the seat.
      return { ...state, hub: "connected", joined: false };
    case "hub_closed":
      return { ...state, hub: "lost", joined: false, rejoining: false, peerPresent: false, patientWaiting: false, media: "idle" };
    case "join_ack":
      return joinAck(state, event.status);
    case "patient_waiting":
      return { ...state, joined: true, patientWaiting: true };
    case "admitted":
      return { ...state, joined: true, rejoining: false, admitted: true };
    case "peer_joined":
      return {
        ...state,
        joined: true,
        rejoining: false,
        admitted: state.role === "patient" ? true : state.admitted,
        patientWaiting: false,
        peerPresent: true,
        media: "negotiating",
        relay: null,
      };
    case "peer_left":
      return { ...state, peerPresent: false, patientWaiting: false, media: "idle", relay: null };
    case "replaced":
      return { ...state, terminal: "replaced" };
    case "ended":
      return { ...state, terminal: event.reason === "revoked" ? "revoked" : "ended", recording: false };
    case "media_state":
      return { ...state, media: mediaOf(event.state, state.media) };
    case "relay":
      return { ...state, relay: event.relay };
    case "recording":
      return { ...state, recording: event.recording };
    case "leave":
      return { ...state, terminal: "left", recording: false };
    case "retry":
      return { ...initialCallState(state.role), admitted: state.role === "patient" && state.terminal !== "revoked" && state.admitted };
  }
}

function joinAck(state: CallState, status: RoomJoinStatus): CallState {
  switch (status) {
    case "ok":
      return { ...state, joined: true, rejoining: false };
    case "occupied":
    case "not_joined":
      return { ...state, joined: false, rejoining: true };
    case "revoked":
      return { ...state, terminal: "revoked" };
    case "ended":
      return { ...state, terminal: "ended" };
    case "not_open":
      return { ...state, terminal: "not_open" };
    case "not_found":
    case "forbidden":
      return { ...state, terminal: "failed" };
  }
}

function mediaOf(pc: RTCPeerConnectionState, current: MediaStatus): MediaStatus {
  switch (pc) {
    case "new":
    case "connecting":
      return current === "lost" ? "lost" : "negotiating";
    case "connected":
      return "connected";
    case "disconnected":
    case "failed":
      return "lost";
    case "closed":
      return "idle";
  }
}

// The screen to show.
// connecting: hub starting or Join in flight. waiting: patient not admitted yet / provider without a patient in the
// call. admitted: patient admitted, the provider is not connected (yet). in_call: both connected. reconnecting: the hub
// is reconnecting, the Join is being retried, or the media dropped ("Conexão perdida — reconectando…").
// connection_lost: the hub gave up; offer a retry.
export type CallPhase =
  | "connecting"
  | "waiting"
  | "admitted"
  | "in_call"
  | "reconnecting"
  | "connection_lost"
  | CallTerminal;

export function callPhase(state: CallState): CallPhase {
  if (state.terminal) return state.terminal;
  if (state.hub === "lost") return "connection_lost";
  if (state.hub === "reconnecting" || state.rejoining) return "reconnecting";
  if (state.peerPresent && state.media === "lost") return "reconnecting";
  if (!state.joined) return state.hub === "connected" && (state.admitted || state.peerPresent) ? "reconnecting" : "connecting";
  if (state.peerPresent) return "in_call";
  if (state.role === "patient") return state.admitted ? "admitted" : "waiting";
  return "waiting";
}

// Whether the local media should still be live (the camera and microphone stay on through reconnections).
export function callKeepsMedia(phase: CallPhase): boolean {
  const over: CallPhase[] = ["replaced", "ended", "revoked", "left", "not_open", "failed"];
  return !over.includes(phase);
}
