import * as signalR from "@microsoft/signalr";
import {
  bindRoomHub,
  ROOM_HUB_PATH,
  ROOM_HUB_PATIENT_QUERY,
  type RoomHubClient,
  type RoomHubHandlers,
} from "@anamnys/shared/lib/ownRoomHub";

// Unset in normal Aspire-hosted dev/prod: relative "/hubs" resolves through vite.config.ts's same-origin proxy.
const SIGNALR_URL = import.meta.env.VITE_SIGNALR_URL ?? "/hubs";

export interface RoomLifecycle {
  onReconnecting: () => void;
  onReconnected: () => void;
  // The connection is gone for good (stopped, the server disconnected it, or the automatic reconnection gave up).
  onClose: () => void;
}

export interface PatientRoomConnection {
  client: RoomHubClient;
  start: () => Promise<void>;
  stop: () => Promise<void>;
}

// The patient's connection to /hubs/room: authenticated by the HttpOnly room cookie that verify set, read only with
// ?role=patient (no PHI, no token in the URL). Warnings only in the console, never the invocation arguments (SDP/ICE).
export function createPatientRoomConnection(handlers: RoomHubHandlers, lifecycle: RoomLifecycle): PatientRoomConnection {
  const conn = new signalR.HubConnectionBuilder()
    .withUrl(`${SIGNALR_URL}/${ROOM_HUB_PATH}?${ROOM_HUB_PATIENT_QUERY}`, { withCredentials: true })
    .withAutomaticReconnect([0, 1000, 2000, 5000, 10000, 10000])
    .configureLogging(signalR.LogLevel.Warning)
    .build();
  const client = bindRoomHub(conn, handlers);
  let stopped = false;
  conn.onreconnecting(() => {
    if (!stopped) lifecycle.onReconnecting();
  });
  conn.onreconnected(() => {
    if (!stopped) lifecycle.onReconnected();
  });
  conn.onclose(() => {
    if (!stopped) lifecycle.onClose();
  });
  return {
    client,
    start: () => conn.start(),
    stop: async () => {
      stopped = true;
      client.unbind();
      await conn.stop().catch(() => undefined);
    },
  };
}
