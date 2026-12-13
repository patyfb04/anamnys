import api from "@anamnys/shared/api/client";
import type { SafetyPlan, SafetyPlanDraftInput, SafetyPlanOverview } from "@anamnys/shared/lib/types";

// Safety plan (design/specs/2026-12-12-safety-plan-design.md §4). Only ids travel in URLs; the plan text stays in bodies.
export const safetyPlanKey = (patientId: string) => ["safety-plan", patientId] as const;

const base = (patientId: string) => `/phi/patients/${patientId}/safety-plan`;

export const safetyPlanApi = {
  get: async (patientId: string): Promise<SafetyPlanOverview> => (await api.get<SafetyPlanOverview>(base(patientId))).data,
  version: async (patientId: string, id: string): Promise<SafetyPlan> =>
    (await api.get<SafetyPlan>(`${base(patientId)}/versions/${id}`)).data,
  // The route the browser opens for a version's PDF (same origin, cookie auth).
  pdfUrl: (patientId: string, id: string) => `${api.defaults.baseURL}${base(patientId)}/versions/${id}/pdf`,
  createDraft: async (patientId: string): Promise<SafetyPlan> => (await api.post<SafetyPlan>(`${base(patientId)}/draft`)).data,
  saveDraft: async (patientId: string, input: SafetyPlanDraftInput): Promise<SafetyPlan> =>
    (await api.put<SafetyPlan>(`${base(patientId)}/draft`, input)).data,
  discardDraft: async (patientId: string): Promise<void> => {
    await api.delete(`${base(patientId)}/draft`);
  },
  sign: async (patientId: string): Promise<SafetyPlan> => (await api.post<SafetyPlan>(`${base(patientId)}/draft/sign`)).data,
};
