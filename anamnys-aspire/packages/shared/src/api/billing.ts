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
export type GuideStatus = "draft" | "ready" | "submitted";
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
}
export interface GuideDetail extends GuideListItem {
  sessionId: string | null;
  patientPlanId: string;
  plan: { id: string; cardNumber: string; planName: string | null; validUntil: string | null };
  cid10: string | null;
  authorizationNumber: string | null;
  authorizationDate: string | null;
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
}
export interface BatchCreated {
  id: string;
  batchNumber: number;
  guideCount: number;
}
export interface BatchIssue {
  path: string;
  message: string;
}

export const insurersKey = ["insurers"] as const;
export const pricesKey = (insurerId: string) => ["insurer-prices", insurerId] as const;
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

  guides: async (filter: GuideFilter = {}): Promise<GuideListItem[]> =>
    (await api.get<GuideListItem[]>("/phi/tiss-guides", { params: filter })).data,
  guide: async (id: string): Promise<GuideDetail> => (await api.get<GuideDetail>(`/phi/tiss-guides/${id}`)).data,
  saveGuide: async (id: string, input: GuideInput): Promise<GuideDetail> =>
    (await api.put<GuideDetail>(`/phi/tiss-guides/${id}`, input)).data,
  // 422 missing_fields: ApiError.body.missingFields.
  markReady: async (id: string): Promise<GuideDetail> => (await api.post<GuideDetail>(`/phi/tiss-guides/${id}/ready`)).data,
  backToDraft: async (id: string): Promise<GuideDetail> => (await api.post<GuideDetail>(`/phi/tiss-guides/${id}/draft`)).data,
  // 409 not_signed | no_plan | exists (body.guideId).
  createForNote: async (noteId: string): Promise<GuideDetail> =>
    (await api.post<GuideDetail>(`/phi/notes/${noteId}/tiss-guide`)).data,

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

export function missingFieldsOf(body: unknown): string[] {
  const m = (body as { missingFields?: unknown } | undefined)?.missingFields;
  return Array.isArray(m) ? m.filter((x): x is string => typeof x === "string") : [];
}
