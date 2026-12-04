import { useState, type FormEvent } from "react";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { billingApi, denialReportKey, guidesKey, type GuideDetail } from "@anamnys/shared/api/billing";
import { brlInput, formatBrl, parseBrl } from "@anamnys/shared/lib/billingFormat";
import { denialTotals, returnProblems } from "@anamnys/shared/lib/denialFormat";
import { toast } from "@anamnys/shared/ui/Toaster";
import FormField, { inputClass } from "@/components/patients/FormField";
import Modal from "@/components/patients/Modal";
import ReasonPicker from "@/components/billing/ReasonPicker";
import { denialErrorMessage } from "@/components/billing/denialUi";

interface Line {
  key: number;
  code: string;
  description: string;
  amount: string;
  note: string;
}

const today = () => new Date().toLocaleDateString("sv-SE");
const primaryBtn = "px-4 py-2 rounded-radii-md bg-primary text-label-lg text-onPrimary disabled:opacity-50";

// "Registrar retorno": statement date, Paga / Glosada and the denial lines; also replaces a return while no appeal started.
export default function ReturnDialog({ guide, onClose }: { guide: GuideDetail; onClose: () => void }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const [returnedAt, setReturnedAt] = useState(guide.returnedAt ?? today());
  const [outcome, setOutcome] = useState<"paid" | "denied">(guide.status === "denied" ? "denied" : "paid");
  const [next, setNext] = useState(guide.denials.length + 1);
  const [lines, setLines] = useState<Line[]>(
    guide.denials.map((d, i) => ({
      key: i,
      code: d.reasonCode,
      description: d.reasonDescription,
      amount: brlInput(d.amount),
      note: d.note ?? "",
    })),
  );
  const [error, setError] = useState<string | null>(null);

  const parsed = lines.map((l) => ({ reasonCode: l.code, amount: l.amount.trim() === "" ? null : parseBrl(l.amount) }));
  const problems = returnProblems({
    returnedAt,
    serviceDate: guide.serviceDate,
    today: today(),
    value: guide.totalValue,
    outcome,
    lines: parsed,
  });
  const totals = denialTotals(guide.totalValue, parsed);

  const patch = (key: number, p: Partial<Line>) => setLines((ls) => ls.map((l) => (l.key === key ? { ...l, ...p } : l)));

  const register = useMutation({
    mutationFn: () =>
      billingApi.registerReturn(guide.id, {
        returnedAt,
        outcome,
        denials: lines.map((l, i) => ({
          reasonCode: l.code,
          amount: parsed[i].amount ?? 0,
          ...(l.note.trim() ? { note: l.note.trim() } : {}),
        })),
      }),
    onSuccess: async () => {
      toast.success(t("billing.denials.return.registered"));
      await queryClient.invalidateQueries({ queryKey: ["tiss-guide", guide.id] });
      await queryClient.invalidateQueries({ queryKey: guidesKey });
      await queryClient.invalidateQueries({ queryKey: denialReportKey });
      onClose();
    },
    onError: (e) => setError(denialErrorMessage(t, e)),
  });

  const submit = (e: FormEvent) => {
    e.preventDefault();
    // Never let the submit reach a form higher in the React tree.
    e.stopPropagation();
    setError(null);
    if (problems.length === 0) register.mutate();
  };

  return (
    <Modal
      title={t("billing.denials.return.title")}
      onClose={onClose}
      footer={
        <>
          <button type="button" onClick={onClose} className="px-4 py-2 text-label-lg text-onSurface">
            {t("common.cancel")}
          </button>
          <button type="submit" form="return-form" disabled={problems.length > 0 || register.isPending} className={primaryBtn}>
            {t("billing.denials.return.submit")}
          </button>
        </>
      }
    >
      <form id="return-form" onSubmit={submit} className="flex flex-col gap-4 p-5">
        <p className="text-body-md text-onSurfaceVariant">{t("billing.denials.return.hint")}</p>
        <div className="grid gap-4 sm:grid-cols-2">
          <FormField
            label={t("billing.denials.return.date")}
            type="date"
            max={today()}
            min={guide.serviceDate}
            value={returnedAt}
            onChange={(e) => setReturnedAt(e.target.value)}
          />
          <label className="flex flex-col gap-1 text-label-md text-onSurfaceVariant">
            {t("billing.denials.return.outcome")}
            <select className={inputClass} value={outcome} onChange={(e) => setOutcome(e.target.value as "paid" | "denied")}>
              <option value="paid">{t("billing.denials.return.outcomePaid")}</option>
              <option value="denied">{t("billing.denials.return.outcomeDenied")}</option>
            </select>
          </label>
        </div>
        <p className="text-body-sm text-onSurfaceVariant">{t("billing.denials.return.outcomeHint")}</p>
        <div className="flex flex-col gap-3">
          <h3 className="text-label-lg text-onSurface">{t("billing.denials.return.lines")}</h3>
          {lines.map((l) => (
            <div key={l.key} className="rounded-radii-md border border-outlineVariant p-3 flex flex-col gap-3">
              <ReasonPicker code={l.code} description={l.description} onPick={(code, description) => patch(l.key, { code, description })} />
              <div className="grid gap-3 sm:grid-cols-2">
                <FormField label={t("billing.denials.return.amount")} inputMode="decimal" value={l.amount} onChange={(e) => patch(l.key, { amount: e.target.value })} />
                <FormField label={t("billing.denials.return.note")} maxLength={200} value={l.note} onChange={(e) => patch(l.key, { note: e.target.value })} />
              </div>
              <div>
                <button type="button" className="text-label-md text-primary hover:underline" onClick={() => setLines((ls) => ls.filter((x) => x.key !== l.key))}>
                  {t("billing.denials.return.removeLine")}
                </button>
              </div>
            </div>
          ))}
          <div>
            <button
              type="button"
              disabled={lines.length >= 50}
              className="px-3 py-1.5 rounded-radii-md border border-outlineVariant text-label-md text-onSurface disabled:opacity-50"
              onClick={() => {
                setLines((ls) => [...ls, { key: next, code: "", description: "", amount: "", note: "" }]);
                setNext(next + 1);
              }}
            >
              {t("billing.denials.return.addLine")}
            </button>
          </div>
        </div>
        <div className="flex flex-col gap-1 text-body-sm text-onSurface">
          <p>{t("billing.denials.return.guideValue", { value: formatBrl(guide.totalValue) })}</p>
          <p>{t("billing.denials.return.deniedTotal", { value: formatBrl(totals.denied) })}</p>
          <p>{t("billing.denials.return.paidAmount", { value: formatBrl(totals.paid) })}</p>
        </div>
        {problems.length > 0 && (
          <ul className="list-disc pl-5 flex flex-col gap-1">
            {problems.map((p) => (
              <li key={p} className="text-body-sm text-error">
                {t(`billing.denials.return.problem.${p}`)}
              </li>
            ))}
          </ul>
        )}
        {error && (
          <p role="alert" className="text-body-md text-error">
            {error}
          </p>
        )}
      </form>
    </Modal>
  );
}
