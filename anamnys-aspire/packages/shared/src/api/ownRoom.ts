import api from "@anamnys/shared/api/client";

// The own room (design/specs/2026-11-21-own-room-call-design.md §3). Public calls: the e-mailed link token is the only
// credential until the date of birth is verified; then the HttpOnly room cookie (set by verify) authenticates /ice and the
// hub. The token is never logged; the date of birth is typed, sent once and never returned.

// not_yet_open | open | expired | blocked (RoomRules.ApiState on the server).
export type RoomState = "not_yet_open" | "open" | "expired" | "blocked";

// One RTCIceServer as the browser takes it; STUN entries carry no credentials.
export interface RoomIceServer {
  urls: string[];
  username?: string;
  credential?: string;
}

// "relay" only with the development option OwnRoom:ForceRelay.
export type RoomIceTransportPolicy = "all" | "relay";

export interface RoomIce {
  iceServers: RoomIceServer[];
  iceTransportPolicy: RoomIceTransportPolicy;
}

// GET /api/public/room/{token}: nothing about the patient. opensAt is set while not_yet_open. roomId and
// recordingConsentPending are present only when the request carries a room cookie verified through this very link (a
// reload): then the birth-date step can be skipped. recordingConsentPending: no signed recording consent in force (or a
// minor's assent missing); the call happens anyway, the notice is informative only.
export interface PublicRoomView {
  state: RoomState;
  opensAt: string | null;
  providerName: string;
  roomId?: string;
  recordingConsentPending?: boolean;
  // true when the patient already joined this room before (a reload or a return after leaving).
  returning?: boolean;
}

export interface RoomVerified {
  roomId: string;
}

// Error codes of the public calls (ApiError.code), besides 410 (unknown or dead link) and 401 (/ice without this room's
// cookie): 400 birthdate_required | birthdate_mismatch (body.remainingAttempts); 409 blocked | not_yet_open | expired
// (body.state, body.opensAt).
export type PublicRoomErrorCode = "birthdate_required" | "birthdate_mismatch" | "blocked" | "not_yet_open" | "expired";

// The 409 body of verify and ice.
export interface PublicRoomConflict {
  code: PublicRoomErrorCode;
  state: RoomState;
  opensAt: string | null;
}

const BASE = "/public/room";
const enc = encodeURIComponent;

export const publicRoomApi = {
  view: async (token: string): Promise<PublicRoomView> => {
    const { data } = await api.get<PublicRoomView>(`${BASE}/${enc(token)}`);
    return data;
  },
  // Sets the room cookie on success. birthDate: yyyy-MM-dd.
  verify: async (token: string, birthDate: string): Promise<RoomVerified> => {
    const { data } = await api.post<RoomVerified>(`${BASE}/${enc(token)}/verify`, { birthDate });
    return data;
  },
  // Needs the room cookie of this link; TURN credentials valid 4 h.
  ice: async (token: string): Promise<RoomIce> => {
    const { data } = await api.get<RoomIce>(`${BASE}/${enc(token)}/ice`);
    return data;
  },
};

// ---------------------------------------------------------------------------------------------------------------
// Provider side (/api/phi, the provider's session cookie). The appointment id is opaque; nothing else goes in the URL.

// GET /api/phi/appointments/{id}/room (also the answer of admit and end). roomId is null while no room exists (an
// expired appointment never gets one); opensAt is set while not_yet_open; iceServers is empty once expired.
export interface ProviderRoomView {
  roomId: string | null;
  state: RoomState;
  opensAt: string | null;
  patientWaiting: boolean;
  patientJoinedAt: string | null;
  admittedAt: string | null;
  endedAt: string | null;
  iceServers: RoomIceServer[];
  iceTransportPolicy: RoomIceTransportPolicy;
}

export interface RoomLink {
  url: string;
}

export interface RoomSettings {
  offerOwnRoom: boolean;
}

// Error codes of the provider calls (ApiError.code): link 400 patient_birthdate_missing, 409 room_disabled | not_online |
// room_closed, 503 portal_not_configured; admit 409 no_room | room_not_open | patient_not_waiting; end 409 no_room.
export type ProviderRoomErrorCode =
  | "patient_birthdate_missing"
  | "portal_not_configured"
  | "room_disabled"
  | "not_online"
  | "room_closed"
  | "no_room"
  | "room_not_open"
  | "patient_not_waiting";

const appointmentRoom = (appointmentId: string) => `/phi/appointments/${enc(appointmentId)}/room`;

export const providerRoomApi = {
  // Creates the room row while the appointment is not expired, so roomId and the TURN credentials (4 h) exist.
  get: async (appointmentId: string): Promise<ProviderRoomView> => {
    const { data } = await api.get<ProviderRoomView>(appointmentRoom(appointmentId));
    return data;
  },
  // The patient's current link (the one the e-mails carry); regenerate: a new link, the old one stops working at once.
  link: async (appointmentId: string, regenerate = false): Promise<RoomLink> => {
    const { data } = await api.post<RoomLink>(`${appointmentRoom(appointmentId)}/link`, { regenerate });
    return data;
  },
  admit: async (appointmentId: string): Promise<ProviderRoomView> => {
    const { data } = await api.post<ProviderRoomView>(`${appointmentRoom(appointmentId)}/admit`);
    return data;
  },
  end: async (appointmentId: string): Promise<ProviderRoomView> => {
    const { data } = await api.post<ProviderRoomView>(`${appointmentRoom(appointmentId)}/end`);
    return data;
  },
};

const ROOM_SETTINGS = "/phi/providers/me/room-settings";

export const roomSettingsApi = {
  get: async (): Promise<RoomSettings> => {
    const { data } = await api.get<RoomSettings>(ROOM_SETTINGS);
    return data;
  },
  save: async (offerOwnRoom: boolean): Promise<RoomSettings> => {
    const { data } = await api.put<RoomSettings>(ROOM_SETTINGS, { offerOwnRoom });
    return data;
  },
};

// The remaining attempts a birthdate_mismatch answer carries, when present.
export function remainingAttemptsOf(body: unknown): number | null {
  const value = (body as { remainingAttempts?: unknown } | undefined)?.remainingAttempts;
  return typeof value === "number" ? value : null;
}

// The state and opening time a 409 answer carries, when present.
export function conflictOf(body: unknown): PublicRoomConflict | null {
  const b = body as Partial<PublicRoomConflict> | undefined;
  if (!b || typeof b.state !== "string" || typeof b.code !== "string") return null;
  return { code: b.code, state: b.state, opensAt: typeof b.opensAt === "string" ? b.opensAt : null };
}
