import { useQuery } from "@tanstack/react-query";
import api from "@anamnys/shared/api/client";

// GET /api/phi/dashboard (F-73, design/specs/2026-12-16-provider-dashboard-design.md §1, revised in §5). Dates are "yyyy-MM-dd",
// instants ISO. authorizations and denials are null when the plan lacks the "tiss" key.

export interface DashboardCounts {
  // Draft or ReadyForReview ("a revisar e assinar"); Processing; the sum of every pending list's total.
  notesToReview: number;
  notesProcessing: number;
  pendingTotal: number;
  receivableCents: number;
}

export interface DashboardAppointment {
  appointmentId: string;
  patientId: string;
  patientName: string;
  startsAt: string;
  endsAt: string;
  status: string;
  modality: string;
  ownRoom: boolean;
}

export interface DashboardList<T> {
  total: number;
  items: T[];
}

export interface DashboardFailedNote {
  noteId: string;
  patientId: string;
  patientName: string;
  createdAt: string;
}

export interface DashboardSafetyPlan {
  patientId: string;
  patientName: string;
  reviewOn: string;
}

export interface DashboardAuthorization {
  authorizationId: string;
  patientId: string;
  patientName: string;
  status: string;
  balance: number;
  validUntil: string;
}

export interface DashboardDenial {
  guideId: string;
  patientId: string;
  patientName: string;
  serviceDate: string;
  amount: number;
}

export interface DashboardReceipt {
  appointmentId: string;
  patientId: string;
  patientName: string;
  paidOn: string;
  priceCents: number | null;
}

export interface DashboardPending {
  failedNotes: DashboardList<DashboardFailedNote>;
  safetyPlans: DashboardList<DashboardSafetyPlan>;
  authorizations: DashboardList<DashboardAuthorization> | null;
  denials: DashboardList<DashboardDenial> | null;
  // F-69: paid particular sessions whose Receita Saúde receipt is still to issue (5 oldest by payment date).
  receipts: DashboardList<DashboardReceipt>;
}

export type DashboardActivityKind = "note_ready" | "note_signed" | "intake_received" | "consent_signed" | "payment_registered";

// targetId: the note, intake, consent or appointment; sessionDate only for payment_registered.
export interface DashboardActivity {
  kind: DashboardActivityKind;
  at: string;
  patientId: string;
  patientName: string;
  targetId: string;
  sessionDate: string | null;
}

export interface DashboardView {
  counts: DashboardCounts;
  today: DashboardAppointment[];
  pending: DashboardPending;
  recentActivity: DashboardActivity[];
}

export const dashboardKey = ["dashboard"] as const;

export const dashboardApi = {
  get: async (): Promise<DashboardView> => (await api.get<DashboardView>("/phi/dashboard")).data,
};

export function useDashboard() {
  return useQuery({ queryKey: dashboardKey, queryFn: dashboardApi.get });
}
