import { useState } from "react";
import { useTranslation } from "react-i18next";
import Checkbox from "@anamnys/shared/ui/Checkbox";
import { toast } from "@anamnys/shared/ui/Toaster";
import { useFinanceMutations, type PaymentMethod, type PendingPatient } from "@anamnys/shared/api/finance";
import { formatBRL } from "@anamnys/shared/lib/money";
import PaymentDialog from "./PaymentDialog";
import { financeErrorMessage, primaryBtn, sessionDateTime } from "./financeUi";

interface Props {
  pending: PendingPatient[];
  // Archived patient: the list is shown without the payment action.
  readOnly?: boolean;
  // The patient card is already about one patient: no name header.
  hidePatientNames?: boolean;
  emptyText: string;
  // The list is the previous month's while the new one loads: no bulk action on stale data.
  stale?: boolean;
}

// Particular sessions still to receive, grouped by patient, with checkboxes and "Marcar como pagas" (one date and method).
export default function PendingList({ pending, readOnly, hidePatientNames, emptyText, stale }: Props) {
  const { t } = useTranslation();
  const { markPaid } = useFinanceMutations();
  const [chosen, setChosen] = useState<Set<string>>(new Set());
  const [paying, setPaying] = useState(false);

  // A refreshed list may no longer hold a chosen session. A session without a value cannot be marked paid.
  const present = new Set(
    pending.filter((p) => !p.archived).flatMap((p) => p.sessions.filter((s) => s.priceCents != null).map((s) => s.appointmentId)),
  );
  const selected = [...chosen].filter((id) => present.has(id));

  const toggle = (ids: string[], on: boolean) =>
    setChosen((prev) => {
      const next = new Set(prev);
      ids.forEach((id) => (on ? next.add(id) : next.delete(id)));
      return next;
    });

  const confirm = async (paidOn: string, paymentMethod: PaymentMethod) => {
    try {
      const updated = await markPaid.mutateAsync({ appointmentIds: selected, paidOn, paymentMethod });
      toast.success(t("finance.toast.markedPaid", { count: updated }));
      setChosen(new Set());
      setPaying(false);
    } catch (e) {
      toast.error(financeErrorMessage(t, e));
      setPaying(false);
    }
  };

  if (pending.length === 0) return <p className="text-body-md text-onSurfaceVariant">{emptyText}</p>;

  return (
    <div className="flex flex-col gap-4">
      {!readOnly && (
        <div className="flex flex-wrap items-center gap-3">
          <button type="button" className={primaryBtn} disabled={selected.length === 0 || stale} onClick={() => setPaying(true)}>
            {selected.length > 0 ? t("finance.pending.markPaidCount", { count: selected.length }) : t("finance.pending.markPaid")}
          </button>
        </div>
      )}
      {pending.map((p) => {
        const ids = p.sessions.filter((s) => s.priceCents != null).map((s) => s.appointmentId);
        const all = ids.length > 0 && ids.every((id) => chosen.has(id));
        // An archived patient's sessions are listed but cannot be changed: no checkboxes.
        const locked = readOnly || p.archived;
        return (
          <div key={p.patientId} className="flex flex-col gap-2 rounded-radii-lg border border-outlineVariant p-3">
            <div className="flex items-center justify-between gap-3">
              {locked || ids.length === 0 ? (
                <span className="text-label-lg text-onSurface">
                  {!hidePatientNames && p.patientName}
                  {p.archived && <span className="ml-2 text-label-md text-onSurfaceVariant">({t("finance.pending.archived")})</span>}
                </span>
              ) : (
                <Checkbox checked={all} onToggle={() => toggle(ids, !all)}>
                  <span className="text-label-lg text-onSurface">{hidePatientNames ? t("finance.pending.selectAll") : p.patientName}</span>
                </Checkbox>
              )}
              <span className="text-label-lg text-onSurface">{formatBRL(p.totalCents)}</span>
            </div>
            <ul className="flex flex-col gap-1 pl-7">
              {p.sessions.map((s) => (
                <li key={s.appointmentId} className="flex items-center justify-between gap-3 text-body-md text-onSurface">
                  {locked || s.priceCents == null ? (
                    <SessionText startsAt={s.startsAt} isNoShow={s.isNoShow} />
                  ) : (
                    <Checkbox checked={chosen.has(s.appointmentId)} onToggle={() => toggle([s.appointmentId], !chosen.has(s.appointmentId))}>
                      <SessionText startsAt={s.startsAt} isNoShow={s.isNoShow} />
                    </Checkbox>
                  )}
                  <span className={s.priceCents == null ? "text-onSurfaceVariant" : ""}>
                    {s.priceCents == null ? t("finance.pending.noValue") : formatBRL(s.priceCents)}
                  </span>
                </li>
              ))}
            </ul>
          </div>
        );
      })}
      {paying && <PaymentDialog count={selected.length} busy={markPaid.isPending} onConfirm={confirm} onClose={() => setPaying(false)} />}
    </div>
  );
}

function SessionText({ startsAt, isNoShow }: { startsAt: string; isNoShow: boolean }) {
  const { t } = useTranslation();
  return (
    <span>
      {sessionDateTime(startsAt)}
      {isNoShow && <span className="ml-2 text-label-md text-error">{t("finance.pending.noShow")}</span>}
    </span>
  );
}
