import { useState } from "react";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { billingApi, denialReportKey, guidesKey, type AppealInput, type Denial, type GuideDetail } from "@anamnys/shared/api/billing";
import { formatBrl, parseBrl } from "@anamnys/shared/lib/billingFormat";
import { denialTotals, guideOutcome } from "@anamnys/shared/lib/denialFormat";
import { toast } from "@anamnys/shared/ui/Toaster";
import FormField from "@/components/patients/FormField";
import ConfirmDialog from "@/components/patients/ConfirmDialog";
import ReturnDialog from "@/components/billing/ReturnDialog";
import { dayText, denialErrorMessage, guideStatusLabel } from "@/components/billing/denialUi";

const btn = "px-3 py-1.5 rounded-radii-md border border-outlineVariant text-label-md text-onSurface disabled:opacity-50";
const today = () => new Date().toLocaleDateString("sv-SE");

// The insurer's return of a submitted guide: register it, see the outcome and denial lines, work the appeals.
export default function ReturnSection({ guide }: { guide: GuideDetail }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const [registering, setRegistering] = useState(false);
  const [undoing, setUndoing] = useState(false);
  const returned = guide.returnedAt !== null;
  const appealStarted = guide.denials.some((d) => d.appealStatus !== "none");
  const outcome = guideOutcome(guide.status, guide.denials.length);
  const totals = denialTotals(guide.totalValue, guide.denials);

  const refresh = async () => {
    await queryClient.invalidateQueries({ queryKey: ["tiss-guide", guide.id] });
    await queryClient.invalidateQueries({ queryKey: guidesKey });
    await queryClient.invalidateQueries({ queryKey: denialReportKey });
  };
  const revert = useMutation({
    mutationFn: () => billingApi.revertReturn(guide.id),
    onSuccess: async () => {
      setUndoing(false);
      toast.success(t("billing.denials.return.reverted"));
      await refresh();
    },
    onError: async (e) => {
      setUndoing(false);
      toast.error(denialErrorMessage(t, e));
      await refresh();
    },
  });

  return (
    <section className="rounded-radii-md border border-outlineVariant bg-surfaceContainerLowest p-4 flex flex-col gap-3">
      <h2 className="text-label-lg text-onSurface">{t("billing.denials.section.title")}</h2>
      {!returned ? (
        <div>
          <button type="button" className="px-4 py-2 rounded-radii-md bg-primary text-label-lg text-onPrimary" onClick={() => setRegistering(true)}>
            {t("billing.denials.return.open")}
          </button>
        </div>
      ) : (
        <>
          <p className="text-body-md text-onSurface">
            {t("billing.denials.section.outcome", { status: guideStatusLabel(t, guide.status, guide.denials.length) })} ·{" "}
            {t("billing.denials.section.returnedOn", { date: dayText(guide.returnedAt as string) })}
          </p>
          <p className="text-body-sm text-onSurfaceVariant">
            {t("billing.denials.return.paidAmount", { value: formatBrl(guide.paidAmount ?? totals.paid) })} ·{" "}
            {t("billing.denials.return.deniedTotal", { value: formatBrl(totals.denied) })}
          </p>
          {outcome === "paid" && <p className="text-body-sm text-onSurfaceVariant">{t("billing.denials.section.noDenials")}</p>}
          {guide.denials.length > 0 && (
            <ul className="flex flex-col gap-3">
              {guide.denials.map((d) => (
                <DenialRow key={d.id} denial={d} returnedAt={guide.returnedAt as string} onChanged={refresh} />
              ))}
            </ul>
          )}
          <div className="flex flex-wrap items-center gap-2">
            <button type="button" className={btn} disabled={appealStarted} onClick={() => setRegistering(true)}>
              {t("billing.denials.return.edit")}
            </button>
            <button type="button" className={btn} disabled={appealStarted} onClick={() => setUndoing(true)}>
              {t("billing.denials.return.undo")}
            </button>
            {appealStarted && <span className="text-body-sm text-onSurfaceVariant">{t("billing.denials.return.undoLocked")}</span>}
          </div>
        </>
      )}
      {registering && <ReturnDialog guide={guide} onClose={() => setRegistering(false)} />}
      <ConfirmDialog
        open={undoing}
        onOpenChange={(open) => !open && setUndoing(false)}
        title={t("billing.denials.return.undoTitle")}
        description={t("billing.denials.return.undoDescription")}
        confirmLabel={t("billing.denials.return.undo")}
        destructive
        pending={revert.isPending}
        onConfirm={() => revert.mutate()}
      />
    </section>
  );
}

type Asking = "send" | "recover" | null;

function DenialRow({ denial: d, returnedAt, onChanged }: { denial: Denial; returnedAt: string; onChanged: () => Promise<void> }) {
  const { t } = useTranslation();
  const [asking, setAsking] = useState<Asking>(null);
  const [sentAt, setSentAt] = useState(today());
  const [recovered, setRecovered] = useState("");
  const [finalizing, setFinalizing] = useState<"recovered" | "kept" | null>(null);

  const appeal = useMutation({
    mutationFn: (input: AppealInput) => billingApi.setAppeal(d.id, input),
    onSuccess: async () => {
      setAsking(null);
      setFinalizing(null);
      toast.success(t("billing.denials.actions.saved"));
      await onChanged();
    },
    onError: async (e) => {
      setFinalizing(null);
      toast.error(denialErrorMessage(t, e));
      await onChanged();
    },
  });

  const amount = recovered.trim() === "" ? null : parseBrl(recovered);
  const amountOk = amount !== null && amount <= d.amount;
  const resolvedDay = d.resolvedAt ? new Date(d.resolvedAt).toLocaleDateString("pt-BR") : "";

  return (
    <li className="flex flex-col gap-2 border-t border-outlineVariant pt-3 first:border-t-0 first:pt-0">
      <p className="text-label-lg text-onSurface wrap-break-word">{t("billing.denials.section.line", { code: d.reasonCode, description: d.reasonDescription })}</p>
      <p className="text-body-sm text-onSurfaceVariant">
        {t("billing.denials.section.amount", { value: formatBrl(d.amount) })}
        {d.note ? ` · ${d.note}` : ""}
      </p>
      <p className="text-body-sm text-onSurface">
        {d.appealStatus === "sent" && d.appealSentAt
          ? t("billing.denials.appeal.sentOn", { date: dayText(d.appealSentAt) })
          : d.appealStatus === "recovered"
            ? t("billing.denials.appeal.recoveredOn", { amount: formatBrl(d.recoveredAmount), date: resolvedDay })
            : d.appealStatus === "kept"
              ? t("billing.denials.appeal.keptOn", { date: resolvedDay })
              : t("billing.denials.appeal.none")}
      </p>
      {asking === "send" && (
        <div className="flex flex-wrap items-end gap-2">
          <FormField label={t("billing.denials.actions.sentDate")} type="date" min={returnedAt} max={today()} value={sentAt} onChange={(e) => setSentAt(e.target.value)} />
          <button type="button" className={btn} disabled={appeal.isPending || sentAt === "" || sentAt < returnedAt || sentAt > today()} onClick={() => appeal.mutate({ status: "sent", sentAt })}>
            {t("billing.denials.actions.confirm")}
          </button>
          <button type="button" className={btn} onClick={() => setAsking(null)}>
            {t("billing.denials.actions.cancel")}
          </button>
        </div>
      )}
      {asking === "recover" && (
        <div className="flex flex-col gap-1">
          <div className="flex flex-wrap items-end gap-2">
            <FormField label={t("billing.denials.actions.recoveredAmount")} inputMode="decimal" value={recovered} onChange={(e) => setRecovered(e.target.value)} />
            <button type="button" className={btn} disabled={appeal.isPending || !amountOk} onClick={() => setFinalizing("recovered")}>
              {t("billing.denials.actions.confirm")}
            </button>
            <button type="button" className={btn} onClick={() => setAsking(null)}>
              {t("billing.denials.actions.cancel")}
            </button>
          </div>
          {recovered.trim() !== "" && !amountOk && (
            <p className="text-body-sm text-error">{t("billing.denials.actions.amountInvalid", { max: formatBrl(d.amount) })}</p>
          )}
        </div>
      )}
      {asking === null && (
        <div className="flex flex-wrap gap-2">
          {d.appealStatus === "none" && (
            <button type="button" className={btn} disabled={appeal.isPending} onClick={() => setAsking("send")}>
              {t("billing.denials.actions.send")}
            </button>
          )}
          {d.appealStatus === "sent" && (
            <>
              <button type="button" className={btn} disabled={appeal.isPending} onClick={() => setAsking("recover")}>
                {t("billing.denials.actions.recover")}
              </button>
              <button type="button" className={btn} disabled={appeal.isPending} onClick={() => setFinalizing("kept")}>
                {t("billing.denials.actions.keep")}
              </button>
              <button type="button" className={btn} disabled={appeal.isPending} onClick={() => appeal.mutate({ status: "none" })}>
                {t("billing.denials.actions.undo")}
              </button>
            </>
          )}
        </div>
      )}
      <ConfirmDialog
        open={finalizing !== null}
        onOpenChange={(open) => !open && setFinalizing(null)}
        title={t(finalizing === "recovered" ? "billing.denials.actions.recoverTitle" : "billing.denials.actions.keepTitle")}
        description={t(finalizing === "recovered" ? "billing.denials.actions.recoverDescription" : "billing.denials.actions.keepDescription")}
        confirmLabel={t(finalizing === "recovered" ? "billing.denials.actions.recover" : "billing.denials.actions.keep")}
        destructive
        pending={appeal.isPending}
        onConfirm={() => {
          if (finalizing === "kept") appeal.mutate({ status: "kept" });
          else if (finalizing === "recovered" && amount !== null) appeal.mutate({ status: "recovered", recoveredAmount: amount });
        }}
      />
    </li>
  );
}
