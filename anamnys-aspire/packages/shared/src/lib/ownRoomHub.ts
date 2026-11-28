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

export type RoomSetVideoPausedStatus = "ok" | "not_joined" | "not_admitted";
export type RoomMoveToExternalStatus = "ok" | "not_joined" | "not_admitted" | "forbidden";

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
  videoPaused: "VideoPaused",
  movedToExternal: "MovedToExternal",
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
// apps: one offer per PeerJoined (the provider offers, the patient answers). An Offer with restart=false is a new peer (a
// new RTCPeerConnection); an Offer with restart=true is an ICE restart on the same connection (the provider's
// recovery after a network change): the patient answers it on the connection it already has.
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
  onOffer?: (sdp: string, restart: boolean) => void;
  onAnswer?: (sdp: string) => void;
  onIceCandidate?: (candidate: RoomIceCandidateDto) => void;
  // The other seat paused or resumed its video; automatic: the pause was made by the app (poor network), not the person.
  onVideoPaused?: (paused: boolean, automatic: boolean) => void;
  // Patient only: true, the provider carries on in an external tool (show the notice; the room stays open); false, the
  // provider is back in the room (clear it).
  onMovedToExternal?: (external: boolean) => void;
}

export interface RoomHubClient {
  join: (roomId: string) => Promise<RoomAck<RoomJoinStatus>>;
  leave: () => Promise<RoomAck<RoomLeaveStatus>>;
  // Provider only.
  admit: () => Promise<RoomAck<RoomAdmitStatus>>;
  // Provider only.
  end: () => Promise<RoomAck<RoomEndStatus>>;
  // restart: true for an ICE restart on the same connection (always sent; the hub requires the argument).
  offer: (sdp: string, restart?: boolean) => Promise<RoomAck<RoomRelayStatus>>;
  answer: (sdp: string) => Promise<RoomAck<RoomRelayStatus>>;
  iceCandidate: (candidate: RoomIceCandidateDto) => Promise<RoomAck<RoomRelayStatus>>;
  reportRelay: (relay: boolean) => Promise<RoomAck<RoomReportRelayStatus>>;
  // Provider only: true on "Gravar sessão" start or resume, false on pause or stop.
  setRecording: (recording: boolean) => Promise<RoomAck<RoomSetRecordingStatus>>;
  setVideoPaused: (paused: boolean, automatic: boolean) => Promise<RoomAck<RoomSetVideoPausedStatus>>;
  // Provider only: true when moving to an external tool, false on "Voltar para a sala".
  moveToExternal: (external: boolean) => Promise<RoomAck<RoomMoveToExternalStatus>>;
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
  const onOffer = handlers.onOffer;
  on(ROOM_EVENTS.offer, onOffer && ((sdp: string, restart?: boolean) => onOffer(sdp, restart === true)));
  on(ROOM_EVENTS.answer, handlers.onAnswer);
  on(ROOM_EVENTS.iceCandidate, handlers.onIceCandidate);
  on(ROOM_EVENTS.videoPaused, handlers.onVideoPaused);
  const onMoved = handlers.onMovedToExternal;
  on(ROOM_EVENTS.movedToExternal, onMoved && ((external?: boolean) => onMoved(external !== false)));
  return {
    join: (roomId) => conn.invoke("Join", roomId),
    leave: () => conn.invoke("Leave"),
    admit: () => conn.invoke("Admit"),
    end: () => conn.invoke("End"),
    offer: (sdp, restart = false) => conn.invoke("Offer", sdp, restart),
    answer: (sdp) => conn.invoke("Answer", sdp),
    iceCandidate: (candidate) => conn.invoke("IceCandidate", candidate),
    reportRelay: (relay) => conn.invoke("ReportRelay", relay),
    setRecording: (recording) => conn.invoke("SetRecording", recording),
    setVideoPaused: (paused, automatic) => conn.invoke("SetVideoPaused", paused, automatic),
    moveToExternal: (external) => conn.invoke("MoveToExternal", external),
    unbind: () => bound.splice(0).forEach((name) => conn.off(name)),
  };
}
