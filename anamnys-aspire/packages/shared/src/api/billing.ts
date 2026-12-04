import api from "@anamnys/shared/api/client";

// Convênios / TISS (design/specs/2026-11-28-tiss-guides-design.md). Dates are "yyyy-MM-dd", money is a JSON number.
// Failures are ApiError: .status, .code (e.g. "duplicate_name", "insurer_archived") and .body (422 missingFields / errors).

export interface Insurer {
  id: string;
  name: string;
  ansRegistry: string | null;
  providerCode: string | null;
  portalUrl: string | null;
  archivedAt: string | null;
}
export interface InsurerInput {
  name: string;
  ansRegistry: string | null;
  providerCode: string | null;
  portalUrl: string | null;
}
export interface PriceRow {
  procedureCode: string;
  description?: string;
  unitValue: number;
  validFrom: string;
}
export interface TussProcedure {
  code: string;
  description: string;
  profession: string;
  minDurationMinutes: number | null;
  checkedAgainst: string;
}
export interface PatientPlan {
  id: string;
  insurerId: string;
  insurerName: string;
  insurerArchived: boolean;
  cardNumber: string;
  planName: string | null;
  validUntil: string | null;
  isPrimary: boolean;
  createdAt: string;
  guideCount: number;
}
export interface PatientPlanInput {
  insurerId: string;
  cardNumber: string;
  planName: string | null;
  validUntil: string | null;
  isPrimary: boolean;
}
export type GuideStatus = "draft" | "ready" | "submitted" | "paid" | "denied";
export type AppealStatus = "none" | "sent" | "recovered" | "kept";
export interface Denial {
  id: string;
  reasonCode: string;
  reasonDescription: string;
  amount: number;
  note: string | null;
  appealStatus: AppealStatus;
  appealSentAt: string | null;
  recoveredAmount: number | null;
  resolvedAt: string | null;
  receivedAt: string;
}
export interface GuideListItem {
  id: string;
  guideNumber: string | null;
  status: GuideStatus;
  noteId: string;
  patientId: string;
  patientName: string;
  insurerId: string;
  insurerName: string;
  procedureCode: string | null;
  procedureDescription: string | null;
  serviceDate: string;
  durationMinutes: number | null;
  quantity: number;
  unitValue: number | null;
  totalValue: number | null;
  batchId: string | null;
  readyAt: string | null;
  createdAt: string;
  warnings: GuideWarning[];
  pendingWarnings: number;
  // The insurer's statement date (null until a return is registered), its denial lines and the value minus the denied sum.
  returnedAt: string | null;
  denials: Denial[];
  paidAmount: number | null;
}
export interface GuideWarning {
  ruleKey: string;
  params: Record<string, unknown>;
  dismissed: boolean;
}
export interface InsurerRule {
  procedureCode: string;
  procedureDescription?: string;
  minDurationMinutes: number | null;
  maxSessionsPerMonth: number | null;
  maxSessionsPerYear: number | null;
  requiresAuthorization: boolean;
  requiresCid: boolean;
  cidPrefixes: string[] | null;
  requiredDocument: string | null;
}
export interface GuideDetail extends GuideListItem {
  sessionId: string | null;
  patientPlanId: string;
  plan: { id: string; cardNumber: string; planName: string | null; validUntil: string | null };
  cid10: string | null;
  authorizationNumber: string | null;
  authorizationDate: string | null;
  authorizationId: string | null;
  authorizationBalance: number | null;
  submittedAt: string | null;
  suggestedUnitValue: number | null;
  missingFields: string[];
}
export interface GuideInput {
  patientPlanId: string;
  procedureCode: string | null;
  serviceDate: string;
  durationMinutes: number | null;
  quantity: number;
  unitValue: number | null;
  cid10: string | null;
  authorizationNumber: string | null;
  authorizationDate: string | null;
  // Absent keeps the guide's link, null unlinks, an id links (400 authorization_exhausted | authorization_out_of_validity | authorization_mismatch).
  authorizationId?: string | null;
}
export interface GuideFilter {
  status?: GuideStatus;
  insurerId?: string;
  from?: string;
  to?: string;
}
export interface Batch {
  id: string;
  batchNumber: number;
  insurerId: string;
  insurerName: string;
  periodFrom: string;
  periodTo: string;
  tissVersion: string;
  hash: string;
  guideCount: number;
  createdAt: string;
  sentAt: string | null;
  filesRemovedAt: string | null;
  guidesWithDismissedWarnings: number;
}
export interface BatchCreated {
  id: string;
  batchNumber: number;
  guideCount: number;
  guidesWithDismissedWarnings: number;
}
export interface BatchIssue {
  path: string;
  message: string;
}

export const insurersKey = ["insurers"] as const;
export const rulesKey = (insurerId: string) => ["insurer-rules", insurerId] as const;
export const pricesKey = (insurerId: string) => ["insurer-prices", insurerId] as const;
export type AuthorizationStatus = "ativa" | "alerta" | "encerrada";
export interface Authorization {
  id: string;
  patientPlanId: string;
  insurerId: string;
  insurerName: string;
  planName: string | null;
  patientId: string;
  patientName: string;
  procedureCode: string;
  procedureDescription: string;
  number: string;
  authorizationDate: string;
  sessionsAuthorized: number;
  performed: number;
  balance: number;
  validFrom: string;
  validUntil: string;
  status: AuthorizationStatus;
  note: string | null;
}
export interface AuthorizationInput {
  patientPlanId: string;
  procedureCode: string;
  number: string;
  authorizationDate: string;
  sessionsAuthorized: number;
  validFrom: string;
  validUntil: string;
  note: string | null;
}
export interface ForecastWarning {
  code: "after_validity" | "over_balance";
  authorizationId: string;
  appointmentId: string | null;
  validUntil: string | null;
  balance: number | null;
}

export interface DenialReason {
  code: string;
  description: string;
}
export interface ReturnInput {
  returnedAt: string;
  outcome: "paid" | "denied";
  denials: { reasonCode: string; amount: number; note?: string }[];
}
export interface AppealInput {
  status: "sent" | "recovered" | "kept" | "none";
  sentAt?: string;
  recoveredAmount?: number;
}
export interface DenialReportFilter {
  from?: string;
  to?: string;
  insurerId?: string;
  procedureCode?: string;
}
export interface DenialReport {
  topReasons: { code: string; description: string; count: number; amountDenied: number; amountRecovered: number; recoveryRate: number }[];
  byInsurer: { insurerId: string; name: string; sentAmount: number; deniedAmount: number; deniedPercent: number }[];
  pendingAppeals: {
    denialId: string;
    guideId: string;
    guideNumber: string | null;
    patientId: string;
    patientName: string;
    insurerId: string;
    insurerName: string;
    serviceDate: string;
    returnedAt: string;
    reasonCode: string;
    reasonDescription: string;
    amount: number;
    appealStatus: "none" | "sent";
    appealSentAt: string | null;
  }[];
}
export const denialReportKey = ["denial-report"] as const;

export const authorizationsKey = ["authorizations"] as const;
export const patientAuthorizationsKey = (patientId: string) => ["authorizations", "patient", patientId] as const;
export const plansKey = (patientId: string) => ["patient-plans", patientId] as const;
export const guidesKey = ["tiss-guides"] as const;
export const batchesKey = ["tiss-batches"] as const;

export const billingApi = {
  insurers: async (): Promise<Insurer[]> => (await api.get<Insurer[]>("/phi/insurers")).data,
  createInsurer: async (input: InsurerInput): Promise<Insurer> => (await api.post<Insurer>("/phi/insurers", input)).data,
  updateInsurer: async (id: string, input: InsurerInput): Promise<Insurer> =>
    (await api.put<Insurer>(`/phi/insurers/${id}`, input)).data,
  // 204 (removed) -> null; 200 (archived instead) -> the insurer.
  deleteInsurer: async (id: string): Promise<Insurer | null> => {
    const res = await api.delete<Insurer | "">(`/phi/insurers/${id}`);
    return res.status === 204 || !res.data ? null : (res.data as Insurer);
  },
  restoreInsurer: async (id: string): Promise<Insurer> => (await api.post<Insurer>(`/phi/insurers/${id}/restore`)).data,

  prices: async (insurerId: string): Promise<PriceRow[]> => (await api.get<PriceRow[]>(`/phi/insurers/${insurerId}/prices`)).data,
  savePrices: async (insurerId: string, prices: PriceRow[]): Promise<PriceRow[]> =>
    (
      await api.put<PriceRow[]>(`/phi/insurers/${insurerId}/prices`, {
        prices: prices.map((p) => ({ procedureCode: p.procedureCode, unitValue: p.unitValue, validFrom: p.validFrom })),
      })
    ).data,
  rules: async (insurerId: string): Promise<InsurerRule[]> => (await api.get<InsurerRule[]>(`/phi/insurers/${insurerId}/rules`)).data,
  // Replaces every rule of the insurer; a 400 invalid_rule | duplicate_rule | unknown_procedure | inactive_code | invalid_procedure carries .code.
  saveRules: async (insurerId: string, rules: InsurerRule[]): Promise<InsurerRule[]> =>
    (
      await api.put<InsurerRule[]>(`/phi/insurers/${insurerId}/rules`, {
        rules: rules.map((r) => ({
          procedureCode: r.procedureCode,
          minDurationMinutes: r.minDurationMinutes,
          maxSessionsPerMonth: r.maxSessionsPerMonth,
          maxSessionsPerYear: r.maxSessionsPerYear,
          requiresAuthorization: r.requiresAuthorization,
          requiresCid: r.requiresCid,
          cidPrefixes: r.cidPrefixes,
          requiredDocument: r.requiredDocument,
        })),
      })
    ).data,
  procedures: async (profession?: "psychology" | "physiotherapy"): Promise<TussProcedure[]> =>
    (await api.get<TussProcedure[]>("/phi/tuss-procedures", { params: profession ? { profession } : undefined })).data,

  plans: async (patientId: string): Promise<PatientPlan[]> => (await api.get<PatientPlan[]>(`/phi/patients/${patientId}/plans`)).data,
  addPlan: async (patientId: string, input: PatientPlanInput): Promise<PatientPlan> =>
    (await api.post<PatientPlan>(`/phi/patients/${patientId}/plans`, input)).data,
  updatePlan: async (patientId: string, id: string, input: PatientPlanInput): Promise<PatientPlan> =>
    (await api.put<PatientPlan>(`/phi/patients/${patientId}/plans/${id}`, input)).data,
  removePlan: async (patientId: string, id: string): Promise<void> => {
    await api.delete(`/phi/patients/${patientId}/plans/${id}`);
  },

  authorizations: async (filter: { status?: AuthorizationStatus; insurerId?: string } = {}): Promise<Authorization[]> =>
    (await api.get<Authorization[]>("/phi/authorizations", { params: filter })).data,
  patientAuthorizations: async (patientId: string): Promise<Authorization[]> =>
    (await api.get<Authorization[]>(`/phi/patients/${patientId}/authorizations`)).data,
  addAuthorization: async (patientId: string, input: AuthorizationInput): Promise<Authorization> =>
    (await api.post<Authorization>(`/phi/patients/${patientId}/authorizations`, input)).data,
  updateAuthorization: async (patientId: string, id: string, input: AuthorizationInput): Promise<Authorization> =>
    (await api.put<Authorization>(`/phi/patients/${patientId}/authorizations/${id}`, input)).data,
  // 409 in_use when guides are linked.
  removeAuthorization: async (patientId: string, id: string): Promise<void> => {
    await api.delete(`/phi/patients/${patientId}/authorizations/${id}`);
  },
  // Calendar warnings for the patient's upcoming appointments dated in [from, to]; never blocks.
  forecast: async (patientId: string, from: string, to: string): Promise<ForecastWarning[]> =>
    (await api.get<{ warnings: ForecastWarning[] }>(`/phi/patients/${patientId}/authorizations/forecast`, { params: { from, to } })).data.warnings,

  guides: async (filter: GuideFilter = {}): Promise<GuideListItem[]> =>
    (await api.get<GuideListItem[]>("/phi/tiss-guides", { params: filter })).data,
  guide: async (id: string): Promise<GuideDetail> => (await api.get<GuideDetail>(`/phi/tiss-guides/${id}`)).data,
  saveGuide: async (id: string, input: GuideInput): Promise<GuideDetail> =>
    (await api.put<GuideDetail>(`/phi/tiss-guides/${id}`, input)).data,
  // 422 missing_fields: ApiError.body.missingFields.
  // 409 warnings_pending: ApiError.body.warnings; retry with acknowledgeWarnings = true to dismiss them and go on.
  markReady: async (id: string, acknowledgeWarnings = false): Promise<GuideDetail> =>
    (await api.post<GuideDetail>(`/phi/tiss-guides/${id}/ready`, acknowledgeWarnings ? { acknowledgeWarnings: true } : undefined)).data,
  backToDraft: async (id: string): Promise<GuideDetail> => (await api.post<GuideDetail>(`/phi/tiss-guides/${id}/draft`)).data,
  // 409 not_signed | no_plan | exists (body.guideId).
  createForNote: async (noteId: string): Promise<GuideDetail> =>
    (await api.post<GuideDetail>(`/phi/notes/${noteId}/tiss-guide`)).data,

  // 409 not_submitted | appeal_in_progress | no_value | conflict; 400 outcome_mismatch | denials_required | invalid_reason | amount_exceeds_value ...
  registerReturn: async (id: string, input: ReturnInput): Promise<GuideDetail> =>
    (await api.post<GuideDetail>(`/phi/tiss-guides/${id}/return`, input)).data,
  // 409 not_returned | appeal_in_progress.
  revertReturn: async (id: string): Promise<GuideDetail> => (await api.delete<GuideDetail>(`/phi/tiss-guides/${id}/return`)).data,
  // 409 invalid_transition | conflict; 400 invalid_sent_at | invalid_recovered_amount.
  setAppeal: async (denialId: string, input: AppealInput): Promise<GuideDetail> =>
    (await api.put<GuideDetail>(`/phi/denials/${denialId}/appeal`, input)).data,
  denialReasons: async (q: string, limit = 20): Promise<DenialReason[]> =>
    (await api.get<DenialReason[]>("/phi/denial-reasons", { params: { q, limit } })).data,
  denialReport: async (filter: DenialReportFilter = {}): Promise<DenialReport> =>
    (await api.get<DenialReport>("/phi/denials/report", { params: filter })).data,

  batches: async (): Promise<Batch[]> => (await api.get<Batch[]>("/phi/tiss-batches")).data,
  // 422 no_ready_guides | too_many_guides | missing_values | invalid_xml: ApiError.body.errors = [{ path, message }].
  generateBatch: async (input: { insurerId: string; from: string; to: string }): Promise<BatchCreated> =>
    (await api.post<BatchCreated>("/phi/tiss-batches", input)).data,
  // The 1-hour presigned URL; open it, never proxy it.
  batchDownloadUrl: async (id: string, kind: "xml" | "pdfs"): Promise<string> =>
    (await api.get<{ url: string }>(`/phi/tiss-batches/${id}/${kind}`)).data.url,
  markBatchSent: async (id: string): Promise<Batch> => (await api.post<Batch>(`/phi/tiss-batches/${id}/sent`)).data,
  deleteBatch: async (id: string): Promise<void> => {
    await api.delete(`/phi/tiss-batches/${id}`);
  },
};

// The { path, message } list of a batch refusal (empty when the error carries none).
export function batchIssues(body: unknown): BatchIssue[] {
  const errors = (body as { errors?: unknown } | undefined)?.errors;
  return Array.isArray(errors)
    ? errors.filter((e): e is BatchIssue => typeof (e as BatchIssue)?.path === "string" && typeof (e as BatchIssue)?.message === "string")
    : [];
}

export function warningsOf(body: unknown): GuideWarning[] {
  const w = (body as { warnings?: unknown } | undefined)?.warnings;
  return Array.isArray(w) ? w.filter((x): x is GuideWarning => typeof (x as GuideWarning)?.ruleKey === "string") : [];
}

export function missingFieldsOf(body: unknown): string[] {
  const m = (body as { missingFields?: unknown } | undefined)?.missingFields;
  return Array.isArray(m) ? m.filter((x): x is string => typeof x === "string") : [];
}
