import { useState } from "react";
import { Link } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import Checkbox from "@anamnys/shared/ui/Checkbox";
import { toast } from "@anamnys/shared/ui/Toaster";
import { useFinanceMutations, type ReceiptSession } from "@anamnys/shared/api/finance";
import { formatCpf } from "@anamnys/shared/lib/cpf";
import { formatBRL } from "@anamnys/shared/lib/money";
import { formatDate } from "@/components/calendar/calendarTime";
import ReceiptDateDialog from "./ReceiptDateDialog";
import { financeErrorMessage, primaryBtn, secondaryBtn, sessionDateTime } from "./financeUi";

// "Recibos a emitir": paid particular sessions waiting for the Receita Saúde receipt, with the payer's CPF (when there is one) and the
// patient's CPF, each with a copy button; the selection is marked as issued with one date.
export default function ReceiptsToIssue({ sessions, stale }: { sessions: ReceiptSession[]; stale?: boolean }) {
  const { t } = useTranslation();
  const { markReceipts } = useFinanceMutations();
  const [chosen, setChosen] = useState<Set<string>>(new Set());
  const [marking, setMarking] = useState(false);

  // An archived patient's receipts are listed but cannot be marked.
  const markable = sessions.filter((s) => !s.archived);
  const selected = markable.filter((s) => chosen.has(s.appointmentId)).map((s) => s.appointmentId);

  const toggle = (id: string) =>
    setChosen((prev) => {
      const next = new Set(prev);
      if (!next.delete(id)) next.add(id);
      return next;
    });

  const copy = async (cpf: string) => {
    try {
      await navigator.clipboard.writeText(formatCpf(cpf));
      toast.success(t("finance.receipts.copied"));
    } catch {
      toast.error(t("finance.errors.generic"));
    }
  };

  const confirm = async (issuedOn: string) => {
    try {
      const updated = await markReceipts.mutateAsync({ ids: selected, issuedOn });
      toast.success(t("finance.receipt.markedBulk", { count: updated }));
      setChosen(new Set());
    } catch (e) {
      toast.error(financeErrorMessage(t, e, "badReceipts"));
    }
    setMarking(false);
  };

  if (sessions.length === 0) return <p className="text-body-md text-onSurfaceVariant">{t("finance.receipts.empty")}</p>;

  return (
    <div className="flex flex-col gap-3">
      <div>
        <button type="button" className={primaryBtn} disabled={selected.length === 0 || stale} onClick={() => setMarking(true)}>
          {selected.length > 0 ? t("finance.receipts.markIssuedCount", { count: selected.length }) : t("finance.receipts.markIssued")}
        </button>
      </div>
      <ul className="flex flex-col divide-y divide-outlineVariant">
        {sessions.map((s) => {
          const info = (
            <span>
              {s.patientName} · {sessionDateTime(s.startsAt)} · {s.priceCents == null ? "—" : formatBRL(s.priceCents)}
              <span className="text-onSurfaceVariant">
                {" · "}
                {t("finance.block.paidOn", { date: formatDate(s.paidOn), method: s.paymentMethod ? t(`finance.method.${s.paymentMethod}`) : "—" })}
              </span>
            </span>
          );
          return (
            <li key={s.appointmentId} className="flex flex-wrap items-center justify-between gap-3 py-2 text-body-md text-onSurface">
              {s.archived ? info : <Checkbox checked={chosen.has(s.appointmentId)} onToggle={() => toggle(s.appointmentId)}>{info}</Checkbox>}
              <span className="flex flex-col items-end gap-1">
                {s.payerCpf && (
                  <span className="flex items-center gap-2">
                    <span className="text-onSurfaceVariant">{t("finance.receipts.payerCpf")}: {formatCpf(s.payerCpf)}</span>
                    <button type="button" className={secondaryBtn} onClick={() => void copy(s.payerCpf!)}>{t("finance.receipts.copy")}</button>
                  </span>
                )}
                {s.patientCpf ? (
                  <span className="flex items-center gap-2">
                    <span className="text-onSurfaceVariant">{t("finance.receipts.patientCpf")}: {formatCpf(s.patientCpf)}</span>
                    <button type="button" className={secondaryBtn} onClick={() => void copy(s.patientCpf!)}>{t("finance.receipts.copy")}</button>
                  </span>
                ) : (
                  <Link to="/patients/$patientId" params={{ patientId: s.patientId }} className="text-label-lg text-primary hover:underline">
                    {t("finance.receipts.noCpf")}
                  </Link>
                )}
              </span>
            </li>
          );
        })}
      </ul>
      {marking && <ReceiptDateDialog count={selected.length} busy={markReceipts.isPending} onConfirm={(d) => void confirm(d)} onClose={() => setMarking(false)} />}
    </div>
  );
}
