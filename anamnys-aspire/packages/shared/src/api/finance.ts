import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import api from "@anamnys/shared/api/client";
import { dashboardKey } from "@anamnys/shared/api/dashboard";
import { accessLogRootKey, appointmentHistoryRootKey } from "@anamnys/shared/api/accessLog";

// Minimal session finance (F-72, design/specs/2026-12-15-session-finance-design.md §3). Money is integer cents; dates are
// "yyyy-MM-dd". Errors: 409 { code: "archived" | "not_billable" }, 400 field errors, bulk 400 { errors: { appointmentIds } }.

export type BillingType = "particular" | "convenio";
export type PaymentStatus = "pending" | "paid" | "exempt";
export type PaymentMethod = "pix" | "cash" | "card" | "transfer";

export const PAYMENT_METHODS: PaymentMethod[] = ["pix", "cash", "card", "transfer"];

export interface AppointmentFinance {
  appointmentId: string;
  billingType: BillingType | null;
  priceCents: number | null;
  paymentStatus: PaymentStatus | null;
  paidOn: string | null;
  paymentMethod: PaymentMethod | null;
  chargeNoShow: boolean;
  guideStatus: string | null;
  guideId: string | null;
  // F-69: yyyy-MM-dd when the Receita Saúde receipt was issued; only on paid particular sessions.
  receiptIssuedOn: string | null;
}

// A null field is left as it is.
export interface FinanceUpdate {
  billingType?: BillingType;
  priceCents?: number;
  paymentStatus?: PaymentStatus;
  paidOn?: string;
  paymentMethod?: PaymentMethod;
}

export interface FinanceTotals {
  receivedCents: number;
  // The sessions dated in the month; pendingAllCents counts every pending session, whatever the month.
  pendingCents: number;
  pendingAllCents: number;
  // Open convenio sessions dated in the month.
  convenioOpenCount: number;
  convenioOpenCents: number;
}

// priceCents is null for a session "sem valor": listed, out of the totals.
export interface PendingSession {
  appointmentId: string;
  startsAt: string;
  priceCents: number | null;
  isNoShow: boolean;
}

export interface PendingPatient {
  patientId: string;
  patientName: string;
  totalCents: number;
  sessions: PendingSession[];
  // Archived patient: listed, but its sessions cannot be changed.
  archived: boolean;
}

export interface ConvenioOpenSession {
  appointmentId: string;
  patientId: string;
  patientName: string;
  startsAt: string;
  guideId: string | null;
  guideStatus: string | null;
  valueCents: number | null;
}

export interface FinanceMonth {
  month: string;
  totals: FinanceTotals;
  pending: PendingPatient[];
  convenioOpen: ConvenioOpenSession[];
}

export type SettledStatus = "paid" | "exempt";

// GET /finance/settled: paid sessions by payment date (totalCents equals totals.receivedCents) or exempt sessions by session date
// (paidOn and paymentMethod null; totalCents is the reference value).
export interface SettledSession {
  appointmentId: string;
  patientId: string;
  patientName: string;
  startsAt: string;
  priceCents: number | null;
  paidOn: string | null;
  paymentMethod: PaymentMethod | null;
  archived: boolean;
}

export interface FinanceSettled {
  month: string;
  status: SettledStatus;
  totalCents: number;
  sessions: SettledSession[];
}

export interface MarkPaidRequest {
  appointmentIds: string[];
  paidOn: string;
  paymentMethod: PaymentMethod;
}

// F-69 (design/specs/2026-12-17-session-receipts-design.md §3). GET /finance/receipts: paid particular sessions without a
// receipt date, all of them. patientCpf/payerCpf are bare digits.
export interface ReceiptSession {
  appointmentId: string;
  patientId: string;
  patientName: string;
  startsAt: string;
  priceCents: number | null;
  paidOn: string;
  paymentMethod: PaymentMethod | null;
  patientCpf: string | null;
  payerName: string | null;
  payerCpf: string | null;
  archived: boolean;
}

export interface ReceiptList {
  total: number;
  sessions: ReceiptSession[];
}

// GET /patients/{id}/finance/paid: the patient's paid particular sessions of the last N months, newest payment first.
export interface PatientPaidSession {
  appointmentId: string;
  startsAt: string;
  priceCents: number | null;
  paidOn: string;
  paymentMethod: PaymentMethod | null;
  receiptIssuedOn: string | null;
}

export interface PatientPaid {
  archived: boolean;
  sessions: PatientPaidSession[];
}

export const financeRootKey = ["finance"] as const;
export const financeKey = (month: string, patientId?: string) =>
  patientId ? (["finance", month, patientId] as const) : (["finance", month] as const);
export const sessionPriceKey = ["session-price"] as const;

export const financeApi = {
  getPrice: async (): Promise<number | null> =>
    (await api.get<{ priceCents: number | null }>("/phi/settings/session-price")).data.priceCents,
  setPrice: async (priceCents: number | null): Promise<number | null> =>
    (await api.put<{ priceCents: number | null }>("/phi/settings/session-price", { priceCents })).data.priceCents,
  chargeNoShow: async (appointmentId: string, charge: boolean): Promise<AppointmentFinance> =>
    (await api.post<AppointmentFinance>(`/phi/appointments/${appointmentId}/charge-no-show`, { charge })).data,
  update: async (appointmentId: string, request: FinanceUpdate): Promise<AppointmentFinance> =>
    (await api.put<AppointmentFinance>(`/phi/appointments/${appointmentId}/finance`, request)).data,
  markPaid: async (request: MarkPaidRequest): Promise<number> =>
    (await api.post<{ updated: number }>("/phi/finance/mark-paid", request)).data.updated,
  month: async (month: string, patientId?: string): Promise<FinanceMonth> =>
    (await api.get<FinanceMonth>("/phi/finance", { params: { month, patientId } })).data,
  settled: async (month: string, status: SettledStatus): Promise<FinanceSettled> =>
    (await api.get<FinanceSettled>("/phi/finance/settled", { params: { month, status } })).data,
  receipts: async (patientId?: string): Promise<ReceiptList> =>
    (await api.get<ReceiptList>("/phi/finance/receipts", { params: { patientId } })).data,
  patientPaid: async (patientId: string, months = 12): Promise<PatientPaid> =>
    (await api.get<PatientPaid>(`/phi/patients/${patientId}/finance/paid`, { params: { months } })).data,
  // issuedOn null clears the date.
  setReceipt: async (appointmentId: string, issuedOn: string | null): Promise<AppointmentFinance> =>
    (await api.put<AppointmentFinance>(`/phi/appointments/${appointmentId}/receipt`, { issuedOn })).data,
  markReceipts: async (appointmentIds: string[], issuedOn: string): Promise<number> =>
    (await api.post<{ updated: number }>("/phi/finance/receipts/mark", { appointmentIds, issuedOn })).data.updated,
  // POST returning application/pdf, fetched with the shared client (cookie included).
  comprovantePdf: async (appointmentIds: string[]): Promise<Blob> =>
    (await api.post<Blob>("/phi/finance/comprovante", { appointmentIds }, { responseType: "blob" })).data,
  // 204; ApiError code "no_email" / "archived" / "email_failed".
  comprovanteEmail: async (appointmentIds: string[]): Promise<void> => {
    await api.post("/phi/finance/comprovante/email", { appointmentIds });
  },
  // Same-origin cookie: a plain link downloads the file.
  exportUrl: (month: string): string => `${api.defaults.baseURL ?? "/api"}/phi/finance/export?month=${encodeURIComponent(month)}`,
};

export function useFinanceMonth(month: string, patientId?: string) {
  return useQuery({ queryKey: financeKey(month, patientId), queryFn: () => financeApi.month(month, patientId), placeholderData: keepPreviousData });
}

// Under the finance root key, so every finance change refreshes it too.
export function useFinanceSettled(month: string, status: SettledStatus, enabled: boolean) {
  return useQuery({
    queryKey: ["finance", "settled", status, month] as const,
    queryFn: () => financeApi.settled(month, status),
    enabled,
    placeholderData: keepPreviousData,
  });
}

export function useReceipts(patientId: string | undefined, enabled: boolean) {
  return useQuery({
    queryKey: ["finance", "receipts", patientId ?? ""] as const,
    queryFn: () => financeApi.receipts(patientId),
    enabled,
    placeholderData: keepPreviousData,
  });
}

export function usePatientPaid(patientId: string) {
  return useQuery({ queryKey: ["finance", "paid", patientId] as const, queryFn: () => financeApi.patientPaid(patientId) });
}

export function useSessionPrice() {
  return useQuery({ queryKey: sessionPriceKey, queryFn: financeApi.getPrice });
}

// Every finance change shows in the finance views, the calendar and details, the patient (price) and the history.
export function useFinanceMutations() {
  const queryClient = useQueryClient();
  const onSuccess = () =>
    Promise.all([
      queryClient.invalidateQueries({ queryKey: financeRootKey }),
      queryClient.invalidateQueries({ queryKey: ["appointments"] }),
      queryClient.invalidateQueries({ queryKey: appointmentHistoryRootKey }),
      queryClient.invalidateQueries({ queryKey: accessLogRootKey }),
    ]);
  return {
    update: useMutation({
      mutationFn: ({ id, request }: { id: string; request: FinanceUpdate }) => financeApi.update(id, request),
      onSuccess,
    }),
    chargeNoShow: useMutation({
      mutationFn: ({ id, charge }: { id: string; charge: boolean }) => financeApi.chargeNoShow(id, charge),
      onSuccess,
    }),
    markPaid: useMutation({ mutationFn: (request: MarkPaidRequest) => financeApi.markPaid(request), onSuccess }),
    setReceipt: useMutation({
      mutationFn: ({ id, issuedOn }: { id: string; issuedOn: string | null }) => financeApi.setReceipt(id, issuedOn),
      onSuccess: () => Promise.all([onSuccess(), queryClient.invalidateQueries({ queryKey: dashboardKey })]),
    }),
    markReceipts: useMutation({
      mutationFn: ({ ids, issuedOn }: { ids: string[]; issuedOn: string }) => financeApi.markReceipts(ids, issuedOn),
      onSuccess: () => Promise.all([onSuccess(), queryClient.invalidateQueries({ queryKey: dashboardKey })]),
    }),
  };
}
