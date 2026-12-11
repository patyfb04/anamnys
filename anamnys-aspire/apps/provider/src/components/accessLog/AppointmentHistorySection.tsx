import { useQuery } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { History } from "lucide-react";
import { accessLogApi, appointmentHistoryKey } from "@anamnys/shared/api/accessLog";
import { appointmentHistoryLine, whenText } from "@anamnys/shared/lib/accessLogFormat";

// Appointment panel section "Histórico" (design/specs/2026-12-06-phi-read-logging-design.md §7): every change of this
// appointment, oldest first, worded as on the patient's "Acessos" tab. useAppointments invalidates it after each change.
export default function AppointmentHistorySection({ appointmentId }: { appointmentId: string }) {
  const { t } = useTranslation();
  const query = useQuery({
    queryKey: appointmentHistoryKey(appointmentId),
    queryFn: () => accessLogApi.forAppointment(appointmentId),
  });
  const items = query.data ?? [];
  const now = new Date();

  return (
    <section className="flex flex-col gap-2" aria-labelledby={`history-${appointmentId}`}>
      <h3 id={`history-${appointmentId}`} className="flex items-center gap-2 text-label-lg text-onSurface">
        <History size={16} className="text-primary" aria-hidden />
        {t("accessLog.historyTitle")}
      </h3>
      {query.isPending ? null : query.isError ? (
        <p className="text-body-md text-error">{t("accessLog.historyFailed")}</p>
      ) : items.length === 0 ? (
        <p className="text-body-md text-onSurfaceVariant">{t("accessLog.historyEmpty")}</p>
      ) : (
        <ol className="flex flex-col gap-1">
          {items.map((item, i) => (
            <li key={`${item.at}-${i}`} className="flex flex-wrap items-baseline justify-between gap-x-3 text-body-md text-onSurface">
              <span>{appointmentHistoryLine(item, now)}</span>
              <span className="text-label-md text-onSurfaceVariant">{whenText(item.at, now)}</span>
            </li>
          ))}
        </ol>
      )}
    </section>
  );
}
