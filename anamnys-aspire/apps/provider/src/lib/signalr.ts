import * as signalR from "@microsoft/signalr";
import type { LiveLanguage, LiveNoteFormat, NoteFailureReason, NoteSnapshot, RecordingSource } from "@anamnys/shared/lib/types";
import { bindRoomHub, ROOM_HUB_PATH, type RoomHubClient, type RoomHubHandlers } from "@anamnys/shared/lib/ownRoomHub";

// Unset in normal Aspire-hosted dev/prod — relative "/hubs" resolves through vite.config.ts's
// same-origin proxy to the server resource (see also api/client.ts).
const SIGNALR_URL = import.meta.env.VITE_SIGNALR_URL ?? "/hubs";

// consent_required carries the reason (none|sent|revoked|expired|assent_missing|archived); null for every other status.
export interface BeginAck {
  status: "ok" | "invalid" | "not_found" | "forbidden" | "archived" | "consent_required" | "dictation_not_confirmed";
  reason: string | null;
}
// "session" records the session (needs a valid consent); "dictation" is the provider alone (needs the confirmation).
export type LiveMode = "session" | "dictation";
export interface ChunkAck {
  status: "accepted" | "duplicate" | "gap" | "buffer_expired" | "forbidden" | "too_long";
  lastSeq: number;
}
export interface FinalizeAck { status: "ok" | "buffer_expired"; noteId: string | null }
// invalid: unknown source or a dictation (cannot switch); expired: no buffer for the recording.
export interface SwitchAck { status: "ok" | "invalid" | "expired" | "forbidden" }
// A marked moment (session recordings only). atMs is the audio the server holds for the recording at that moment.
export type MarkStatus = "ok" | "not_found" | "not_recording" | "too_many_marks" | "invalid_label";
export interface MarkAck { status: MarkStatus; markId?: string | null; atMs?: number | null }
// Speech activity batch (design/specs/2026-12-04-speech-markers-design.md §4). gap: the batch starts before the end
// already held (ignored); too_long: past 4 h of slots.
export interface ActivityAck { status: "accepted" | "gap" | "too_long" | "forbidden" | "buffer_expired" }

// SignalR's JSON hub protocol serializes byte[] as base64 (System.Text.Json), so the client
// encodes manually.
function toBase64(bytes: Uint8Array): string {
  let binary = "";
  for (let i = 0; i < bytes.byteLength; i++) binary += String.fromCharCode(bytes[i]);
  return btoa(binary);
}

function build(path: string): signalR.HubConnection {
  return new signalR.HubConnectionBuilder()
    .withUrl(`${SIGNALR_URL}/${path}`, { withCredentials: true })
    .withAutomaticReconnect([0, 1000, 2000, 5000, 10000, 10000, 10000, 30000])
    .configureLogging(signalR.LogLevel.Warning)
    .build();
}

let live: signalR.HubConnection | null = null;

export const liveSessionHub = {
  connect: async (onReconnected: () => void, onReconnecting: () => void, onClose: () => void): Promise<void> => {
    await liveSessionHub.disconnect();
    const conn = build("transcription");
    // Callbacks of a connection that was replaced or deliberately stopped are ignored.
    conn.onreconnecting(() => { if (live === conn) onReconnecting(); });
    conn.onreconnected(() => { if (live === conn) onReconnected(); });
    conn.onclose(() => { if (live === conn) onClose(); });
    live = conn;
    try {
      await conn.start();
      // Disconnected or replaced while starting: nobody owns this connection any more.
      if (live !== conn) await conn.stop();
    } catch (e) {
      if (live === conn) live = null;
      throw e;
    }
  },
  disconnect: async (): Promise<void> => {
    const conn = live;
    live = null;
    await conn?.stop();
  },
  isConnected: (): boolean => live?.state === signalR.HubConnectionState.Connected,
  begin: (
    recordingId: string,
    patientId: string,
    appointmentId: string | null,
    format: LiveNoteFormat,
    language: LiveLanguage,
    mode: LiveMode,
    dictationConfirmed: boolean,
    // Where the audio comes from now; a resume with a new source adds it to the recording's list.
    source: RecordingSource,
  ) =>
    live!.invoke<BeginAck>("BeginRecording", recordingId, patientId, appointmentId, format, language, mode, dictationConfirmed, source),
  // Mid-recording method change (session mode only); the chunks keep their sequence.
  switchSource: (recordingId: string, source: RecordingSource) => live!.invoke<SwitchAck>("SwitchSource", recordingId, source),
  sendChunk: (recordingId: string, seq: number, bytes: Uint8Array) =>
    live!.invoke<ChunkAck>("SendAudioChunk", recordingId, seq, toBase64(bytes)),
  sendActivity: (recordingId: string, fromSlot: number, slots: Uint8Array) =>
    live!.invoke<ActivityAck>("SendActivity", recordingId, fromSlot, toBase64(slots)),
  finalize: (recordingId: string) => live!.invoke<FinalizeAck>("FinalizeStream", recordingId),
  mark: (recordingId: string, label: string | null) => live!.invoke<MarkAck>("Mark", recordingId, label),
  // While recording, the mark is held by the server (there is no note yet), so its label changes through the hub.
  relabelMark: (recordingId: string, markId: string, label: string | null) =>
    live!.invoke<MarkAck>("RelabelMark", recordingId, markId, label),
};

// ---------------------------------------------------------------------------------------------------------------
// Own room (/hubs/room, H2-1): the provider's connection, authenticated by the provider session cookie. One per call
// panel (not a module singleton): a second tab gets its own and takes the seat over (the old one receives Replaced).
// Warnings only in the console, never the invocation arguments (SDP/ICE).

export interface RoomLifecycle {
  onReconnecting: () => void;
  onReconnected: () => void;
  // Gone for good (stopped by the server, or the automatic reconnection gave up).
  onClose: () => void;
}

export interface ProviderRoomConnection {
  client: RoomHubClient;
  start: () => Promise<void>;
  stop: () => Promise<void>;
}

export function createProviderRoomConnection(handlers: RoomHubHandlers, lifecycle: RoomLifecycle): ProviderRoomConnection {
  const conn = new signalR.HubConnectionBuilder()
    .withUrl(`${SIGNALR_URL}/${ROOM_HUB_PATH}`, { withCredentials: true })
    .withAutomaticReconnect([0, 1000, 2000, 5000, 10000, 10000])
    .configureLogging(signalR.LogLevel.Warning)
    .build();
  const client = bindRoomHub(conn, handlers);
  let stopped = false;
  conn.onreconnecting(() => { if (!stopped) lifecycle.onReconnecting(); });
  conn.onreconnected(() => { if (!stopped) lifecycle.onReconnected(); });
  conn.onclose(() => { if (!stopped) lifecycle.onClose(); });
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

let progress: signalR.HubConnection | null = null;

export interface ProgressHandlers {
  onProgress: (noteId: string, stage: string, queuePosition: number) => void;
  onReady: (noteId: string) => void;
  onFailed: (noteId: string, reason: NoteFailureReason) => void;
}

// The connection one connect() call opened; it stays bound to that call, so a later connect()
// (e.g. React StrictMode's second effect run) cannot redirect it.
export interface ProgressConnection {
  subscribe: (noteId: string) => Promise<NoteSnapshot | null>;
}

export const progressHub = {
  // Resolves to null when disconnect() or another connect() took over while this one was starting.
  connect: async (handlers: ProgressHandlers): Promise<ProgressConnection | null> => {
    await progressHub.disconnect();
    const conn = build("progress");
    // Registered before start so no notification sent right after the subscribe is missed.
    conn.on("NoteProgress", handlers.onProgress);
    conn.on("NoteReady", handlers.onReady);
    conn.on("NoteFailed", handlers.onFailed);
    progress = conn;
    try {
      await conn.start();
    } catch (e) {
      if (progress === conn) progress = null;
      throw e;
    }
    if (progress !== conn) {
      await conn.stop();
      return null;
    }
    return { subscribe: (noteId) => conn.invoke<NoteSnapshot | null>("SubscribeToNote", noteId) };
  },
  disconnect: async (): Promise<void> => {
    const conn = progress;
    progress = null;
    await conn?.stop();
  },
};
