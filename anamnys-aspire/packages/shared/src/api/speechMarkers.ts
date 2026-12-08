import api from "@anamnys/shared/api/client";
import type { SpeechMarkerKind } from "@anamnys/shared/lib/speechFormat";
import type { CaseSpeechMarker, SpeechBaseline } from "@anamnys/shared/lib/types";

// Speech markers (F-47a, design/specs/2026-12-04-speech-markers-design.md §6, §7). Descriptive measures of how the patient
// spoke, each compared only with the patient's own history. Only ids and the kind travel in URLs.

export type SpeechAttribution = CaseSpeechMarker["attribution"];
export type SpeechPlace = CaseSpeechMarker["place"];

export const SPEECH_MARKER_KINDS: SpeechMarkerKind[] = [
  "patient_speech_share",
  "long_pause_count",
  "long_pause_seconds",
  "speech_rate_wpm",
  "speech_rate_variation",
];

export interface NoteSpeechMarker {
  kind: SpeechMarkerKind;
  value: number;
  attribution: SpeechAttribution;
  thresholdSeconds: number;
  baseline: SpeechBaseline | null;
}

// reason only when items is empty: dictation (never measured), too_short (less than five minutes of speech), none.
export interface NoteSpeechMarkers {
  items: NoteSpeechMarker[];
  reason: "dictation" | "too_short" | "none" | null;
}

export interface SpeechSeriesPoint {
  noteId: string;
  measuredAt: string;
  value: number;
  place: SpeechPlace;
  attribution: SpeechAttribution;
}

export interface SpeechSettings {
  pauseSeconds: number;
}

export const PAUSE_SECONDS_MIN = 3;
export const PAUSE_SECONDS_MAX = 30;

export const noteSpeechMarkersKey = (noteId: string) => ["note-speech-markers", noteId] as const;
export const patientSpeechMarkersKey = (patientId: string, kind: SpeechMarkerKind) =>
  ["patient-speech-markers", patientId, kind] as const;
export const speechSettingsKey = ["speech-settings"] as const;

// Errors: 404 (not this provider's note or patient), 400 invalid_kind, 400 invalid_pause (ApiError.code).
export const speechMarkersApi = {
  forNote: async (noteId: string): Promise<NoteSpeechMarkers> => {
    const { data } = await api.get<NoteSpeechMarkers>(`/phi/notes/${noteId}/speech-markers`);
    return data;
  },
  forPatient: async (patientId: string, kind: SpeechMarkerKind): Promise<SpeechSeriesPoint[]> => {
    const { data } = await api.get<{ items: SpeechSeriesPoint[] }>(`/phi/patients/${patientId}/speech-markers`, {
      params: { kind },
    });
    return data.items;
  },
  getSettings: async (): Promise<SpeechSettings> => {
    const { data } = await api.get<SpeechSettings>("/phi/settings/speech");
    return data;
  },
  saveSettings: async (settings: SpeechSettings): Promise<SpeechSettings> => {
    const { data } = await api.put<SpeechSettings>("/phi/settings/speech", settings);
    return data;
  },
};
