import { useState } from "react";
import { useTranslation } from "react-i18next";
import { Receipt } from "lucide-react";
import Checkbox from "@anamnys/shared/ui/Checkbox";
import { toast } from "@anamnys/shared/ui/Toaster";
import { useFinanceMutations, usePatientPaid } from "@anamnys/shared/api/finance";
import { formatBRL } from "@anamnys/shared/lib/money";
import DetailCard from "@/components/patients/detail/DetailCard";
import { formatDate, PRACTICE_ZONE, zonedParts } from "@/components/calendar/calendarTime";
import ComprovanteDialog from "./ComprovanteDialog";
import ReceiptDateDialog from "./ReceiptDateDialog";
import { financeErrorMessage, primaryBtn, secondaryBtn } from "./financeUi";

// Patient page -> "Financeiro": the patient's paid particular sessions of the last 12 months, with the receipt state; the
// selection feeds the comprovante and "Marcar recibo como emitido".
export default function PatientPaidCard({ patientId, readOnly }: { patientId: string; readOnly?: boolean }) {
  const { t } = useTranslation();
  const query = usePatientPaid(patientId);
  const { markReceipts } = useFinanceMutations();
  const [chosen, setChosen] = useState<Set<string>>(new Set());
  const [comprovante, setComprovante] = useState(false);
  const [marking, setMarking] = useState(false);

  const sessions = query.data?.sessions ?? [];
  // A refreshed list may no longer hold a chosen session.
  const selected = sessions.filter((s) => chosen.has(s.appointmentId)).map((s) => s.appointmentId);
  const toggle = (ids: string[], on: boolean) =>
    setChosen((prev) => {
      const next = new Set(prev);
      ids.forEach((id) => (on ? next.add(id) : next.delete(id)));
      return next;
    });
  // Marking never re-dates a receipt already issued.
  const toMark = sessions.filter((s) => chosen.has(s.appointmentId) && !s.receiptIssuedOn).map((s) => s.appointmentId);
  const all = sessions.length > 0 && sessions.every((s) => chosen.has(s.appointmentId));

  const markIssued = async (issuedOn: string) => {
    try {
      const updated = await markReceipts.mutateAsync({ ids: toMark, issuedOn });
      toast.success(t("finance.receipt.markedBulk", { count: updated }));
      setChosen(new Set());
    } catch (e) {
      toast.error(financeErrorMessage(t, e, "badReceipts"));
    }
    setMarking(false);
  };

  return (
    <DetailCard title={t("finance.paid.title")} icon={<Receipt size={20} />}>
      {query.isError ? (
        <p className="text-body-md text-error">{t("finance.loadFailed")}</p>
      ) : query.isPending ? (
        <p className="text-body-md text-onSurfaceVariant">{t("finance.loading")}</p>
      ) : sessions.length === 0 ? (
        <p className="text-body-md text-onSurfaceVariant">{t("finance.paid.empty")}</p>
      ) : (
        <div className="flex flex-col gap-3">
          <div className="flex flex-wrap items-center gap-2">
            <button type="button" className={primaryBtn} disabled={selected.length === 0} onClick={() => setComprovante(true)}>
              {t("finance.receipt.comprovante")}
            </button>
            {!readOnly && (
              <button type="button" className={secondaryBtn} disabled={toMark.length === 0} onClick={() => setMarking(true)}>
                {t("finance.paid.markIssued")}
              </button>
            )}
          </div>
          <Checkbox checked={all} onToggle={() => toggle(sessions.map((s) => s.appointmentId), !all)}>
            <span className="text-label-lg text-onSurface">{t("finance.paid.selectAll")}</span>
          </Checkbox>
          <ul className="flex flex-col gap-1">
            {sessions.map((s) => (
              <li key={s.appointmentId} className="flex flex-wrap items-center justify-between gap-2 text-body-md text-onSurface">
                <Checkbox checked={chosen.has(s.appointmentId)} onToggle={() => toggle([s.appointmentId], !chosen.has(s.appointmentId))}>
                  <span>
                    {formatDate(zonedParts(new Date(s.startsAt), PRACTICE_ZONE).date)} · {s.priceCents == null ? "—" : formatBRL(s.priceCents)}
                    {s.paymentMethod && ` · ${t(`finance.method.${s.paymentMethod}`)}`}
                  </span>
                </Checkbox>
                <span
                  className={`rounded-full px-2 py-0.5 text-label-md ${s.receiptIssuedOn ? "bg-pastelLavender text-onPastelLavender" : "bg-surfaceContainerHigh text-onSurfaceVariant"}`}
                >
                  {s.receiptIssuedOn ? t("finance.paid.issued", { date: formatDate(s.receiptIssuedOn).slice(0, 5) }) : t("finance.paid.toIssue")}
                </span>
              </li>
            ))}
          </ul>
        </div>
      )}
      {comprovante && <ComprovanteDialog appointmentIds={selected} patientId={patientId} archived={readOnly} onClose={() => setComprovante(false)} />}
      {marking && <ReceiptDateDialog count={toMark.length} busy={markReceipts.isPending} onConfirm={(d) => void markIssued(d)} onClose={() => setMarking(false)} />}
    </DetailCard>
  );
}
