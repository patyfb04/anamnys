import { toast } from "@anamnys/shared/ui/Toaster";
import { billingApi } from "@anamnys/shared/api/billing";
import { forecastWarningMessage } from "@anamnys/shared/lib/authorizationFormat";

// Non-blocking insurer-authorization warnings for the appointments just saved; any failure is ignored (it is only a hint).
export async function warnAboutAuthorization(
  patientId: string, from: string, to: string, appointmentId: string | null, t: (key: string, o?: Record<string, string>) => string,
) {
  try {
    const warnings = await billingApi.forecast(patientId, from, to);
    const seen = new Set<string>();
    for (const w of warnings) {
      if (appointmentId && w.appointmentId && w.appointmentId !== appointmentId) continue;
      const key = `${w.code}:${w.authorizationId}`;
      if (seen.has(key)) continue;
      seen.add(key);
      const message = forecastWarningMessage(w);
      if (message) toast.warning(t("billing.authorizations.forecastToast", { message }), { duration: 10000 });
    }
  } catch {
    // no authorization hint
  }
}

export const addDays = (date: string, days: number) => {
  const d = new Date(`${date}T12:00:00Z`);
  d.setUTCDate(d.getUTCDate() + days);
  return d.toISOString().slice(0, 10);
};
