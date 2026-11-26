// Own room: the signalling hub contract (/hubs/room, server OwnRoom/RoomHub.cs and RoomSignals.cs) as types, plus a
// binder that works on any SignalR HubConnection without importing @microsoft/signalr here (each app builds its own
// connection: the provider with "/hubs/room", the patient with "/hubs/room?role=patient"). SDP and ICE pass through
// untouched and are never logged.

export type RoomRole = "provider" | "patient";

// The hub path under the apps' "/hubs" base, and the patient's query (the room cookie is only read with it).
export const ROOM_HUB_PATH = "room";
export const ROOM_HUB_PATIENT_QUERY = "role=patient";

// Join: ok | not_found | not_open | ended (provider; the room was ended) | revoked (patient; the pass no longer works and
// the connection is closed) | occupied (someone else holds the seat; treat as "reconectando…" and retry with backoff) |
// not_joined (the connection closed during the Join) | forbidden.
export type RoomJoinStatus = "ok" | "not_found" | "not_open" | "ended" | "revoked" | "occupied" | "not_joined" | "forbidden";
export type RoomLeaveStatus = "ok" | "not_joined";
export type RoomAdmitStatus = "ok" | "not_joined" | "not_open" | "patient_not_waiting" | "not_found" | "forbidden";
export type RoomEndStatus = "ok" | "not_joined" | "not_found" | "forbidden";
// Offer, Answer, IceCandidate.
export type RoomRelayStatus = "ok" | "not_joined" | "not_admitted" | "no_peer";
export type RoomReportRelayStatus = "ok" | "not_joined" | "not_admitted";
export type RoomSetRecordingStatus = "ok" | "not_joined" | "forbidden";

export interface RoomAck<S extends string> {
  status: S;
}

// "ended": the provider ended the room. "revoked": a regenerated link voided the patient's pass.
export type RoomEndReason = "ended" | "revoked";

// RTCIceCandidate.toJSON(); the final null candidate is never sent.
export interface RoomIceCandidateDto {
  candidate: string;
  sdpMid?: string | null;
  sdpMLineIndex?: number | null;
  usernameFragment?: string | null;
}

// Server-to-client event names (RoomEvents on the server).
export const ROOM_EVENTS = {
  patientWaiting: "PatientWaiting",
  admitted: "Admitted",
  peerJoined: "PeerJoined",
  peerLeft: "PeerLeft",
  recording: "Recording",
  replaced: "Replaced",
  ended: "Ended",
  offer: "Offer",
  answer: "Answer",
  iceCandidate: "IceCandidate",
} as const;

// The part of @microsoft/signalr's HubConnection the binder needs.
export interface RoomHubConnection {
  on(name: string, handler: (...args: never[]) => void): void;
  off(name: string): void;
  invoke<T>(name: string, ...args: unknown[]): Promise<T>;
}

// Every handler is optional. PatientWaiting goes to the provider only; Admitted, Recording, Replaced and Ended("revoked")
// reach the patient only (Replaced also reaches a provider's old connection). During a call a PeerJoined means the
// other side has a new connection: close the old RTCPeerConnection and negotiate again on a new one. Rule for both
// apps: one offer per PeerJoined (the provider offers, the patient answers); the provider never renegotiates the same
// RTCPeerConnection (an ICE restart on the same connection is H2-2), so a second Offer always means a new peer.
export interface RoomHubHandlers {
  onPatientWaiting?: () => void;
  onAdmitted?: () => void;
  onPeerJoined?: (peerRole: RoomRole) => void;
  onPeerLeft?: (peerRole: RoomRole) => void;
  // Admitted patient only: sent after Admitted (admission, every rejoin or takeover) and on every change. true while the
  // provider's SetRecording(true) holds or a session recording of the appointment is open on the server.
  onRecording?: (recording: boolean) => void;
  onReplaced?: () => void;
  onEnded?: (reason: RoomEndReason) => void;
  onOffer?: (sdp: string) => void;
  onAnswer?: (sdp: string) => void;
  onIceCandidate?: (candidate: RoomIceCandidateDto) => void;
}

export interface RoomHubClient {
  join: (roomId: string) => Promise<RoomAck<RoomJoinStatus>>;
  leave: () => Promise<RoomAck<RoomLeaveStatus>>;
  // Provider only.
  admit: () => Promise<RoomAck<RoomAdmitStatus>>;
  // Provider only.
  end: () => Promise<RoomAck<RoomEndStatus>>;
  offer: (sdp: string) => Promise<RoomAck<RoomRelayStatus>>;
  answer: (sdp: string) => Promise<RoomAck<RoomRelayStatus>>;
  iceCandidate: (candidate: RoomIceCandidateDto) => Promise<RoomAck<RoomRelayStatus>>;
  reportRelay: (relay: boolean) => Promise<RoomAck<RoomReportRelayStatus>>;
  // Provider only: true on "Gravar sessão" start or resume, false on pause or stop.
  setRecording: (recording: boolean) => Promise<RoomAck<RoomSetRecordingStatus>>;
  // Removes the handlers bindRoomHub registered.
  unbind: () => void;
}

// Registers the handlers (call it before start(), so no event sent right after Join is missed) and returns typed calls.
export function bindRoomHub(conn: RoomHubConnection, handlers: RoomHubHandlers): RoomHubClient {
  const bound: string[] = [];
  const on = <A extends unknown[]>(name: string, handler: ((...args: A) => void) | undefined) => {
    if (!handler) return;
    conn.on(name, handler as unknown as (...args: never[]) => void);
    bound.push(name);
  };
  on(ROOM_EVENTS.patientWaiting, handlers.onPatientWaiting);
  on(ROOM_EVENTS.admitted, handlers.onAdmitted);
  on(ROOM_EVENTS.peerJoined, handlers.onPeerJoined);
  on(ROOM_EVENTS.peerLeft, handlers.onPeerLeft);
  on(ROOM_EVENTS.recording, handlers.onRecording);
  on(ROOM_EVENTS.replaced, handlers.onReplaced);
  on(ROOM_EVENTS.ended, handlers.onEnded);
  on(ROOM_EVENTS.offer, handlers.onOffer);
  on(ROOM_EVENTS.answer, handlers.onAnswer);
  on(ROOM_EVENTS.iceCandidate, handlers.onIceCandidate);
  return {
    join: (roomId) => conn.invoke("Join", roomId),
    leave: () => conn.invoke("Leave"),
    admit: () => conn.invoke("Admit"),
    end: () => conn.invoke("End"),
    offer: (sdp) => conn.invoke("Offer", sdp),
    answer: (sdp) => conn.invoke("Answer", sdp),
    iceCandidate: (candidate) => conn.invoke("IceCandidate", candidate),
    reportRelay: (relay) => conn.invoke("ReportRelay", relay),
    setRecording: (recording) => conn.invoke("SetRecording", recording),
    unbind: () => bound.splice(0).forEach((name) => conn.off(name)),
  };
}
