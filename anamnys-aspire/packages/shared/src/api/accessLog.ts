import api from "@anamnys/shared/api/client";
import type { AccessLogItemLike, AppointmentHistoryItemLike } from "@anamnys/shared/lib/accessLogFormat";

// Who read the patient's data and every appointment change (S-2, design/specs/2026-12-06-phi-read-logging-design.md §6).
// Reading these is not itself logged. Only ids and dates travel in the URL.

// kind "read": resource, resourceId, count, firstAt-lastAt (one 15-minute window). kind "appointment": action, from/to,
// appointmentId (null for a whole-series row), firstAt = lastAt = when it happened. Fields of the other kind are null.
export type AccessLogItem = AccessLogItemLike;

export interface AccessLogPage {
  items: AccessLogItem[];
  page: number;
  hasMore: boolean;
}

export type AppointmentHistoryItem = AppointmentHistoryItemLike;

export const accessLogKey = (patientId: string, from: string, to: string) => ["access-log", patientId, from, to] as const;
export const appointmentHistoryKey = (appointmentId: string) => ["appointment-history", appointmentId] as const;
// Prefixes for invalidation after appointment changes.
export const accessLogRootKey = ["access-log"] as const;
export const appointmentHistoryRootKey = ["appointment-history"] as const;

// Errors: 400 invalid_range (from after to, or not yyyy-MM-dd), 404 (not this provider's patient or appointment).
export const accessLogApi = {
  // from/to: practice-calendar dates (yyyy-MM-dd), both inclusive; 50 entries per page, newest first.
  forPatient: async (patientId: string, from: string, to: string, page: number): Promise<AccessLogPage> => {
    const { data } = await api.get<AccessLogPage>(`/phi/patients/${patientId}/access-log`, { params: { from, to, page } });
    return data;
  },
  // Oldest first.
  forAppointment: async (appointmentId: string): Promise<AppointmentHistoryItem[]> => {
    const { data } = await api.get<{ items: AppointmentHistoryItem[] }>(`/phi/appointments/${appointmentId}/history`);
    return data.items;
  },
};
