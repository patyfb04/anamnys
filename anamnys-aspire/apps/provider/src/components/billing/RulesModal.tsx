import { useEffect, useState, type FormEvent } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { billingApi, rulesKey, type Insurer, type InsurerRule } from "@anamnys/shared/api/billing";
import { toast } from "@anamnys/shared/ui/Toaster";
import { inputClass } from "@/components/patients/FormField";
import Modal from "@/components/patients/Modal";
import { billingErrorMessage } from "./errors";
import { useProcedures } from "./useProcedures";

interface Row {
  min: string;
  month: string;
  year: string;
  auth: boolean;
  cid: boolean;
  prefixes: string;
  document: string;
}

const emptyRow = (): Row => ({ min: "", month: "", year: "", auth: false, cid: false, prefixes: "", document: "" });
const toRow = (r: InsurerRule): Row => ({
  min: r.minDurationMinutes?.toString() ?? "",
  month: r.maxSessionsPerMonth?.toString() ?? "",
  year: r.maxSessionsPerYear?.toString() ?? "",
  auth: r.requiresAuthorization,
  cid: r.requiresCid,
  prefixes: (r.cidPrefixes ?? []).join(", "),
  document: r.requiredDocument ?? "",
});
const isEmpty = (r: Row) => r.min === "" && r.month === "" && r.year === "" && !r.auth && !r.cid && r.prefixes.trim() === "" && r.document.trim() === "";
const intOrNull = (v: string) => (v.trim() === "" ? null : Number(v));
const validInt = (v: string, max: number) => v.trim() === "" || (/^\d+$/.test(v.trim()) && Number(v) >= 1 && Number(v) <= max);

// One insurer's contract rules per catalog code (min duration, session limits, authorization, CID, document). Saved as a whole;
// codes with nothing filled in carry no rule.
export default function RulesModal({ insurer, onClose }: { insurer: Insurer; onClose: () => void }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const rules = useQuery({ queryKey: rulesKey(insurer.id), queryFn: () => billingApi.rules(insurer.id) });
  const { procedures, needsProfile } = useProcedures();
  const [rows, setRows] = useState<Record<string, Row> | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (rules.data && rows === null) setRows(Object.fromEntries(rules.data.map((r) => [r.procedureCode, toRow(r)])));
  }, [rules.data, rows]);

  const current = rows ?? {};
  // Rules of codes outside today's catalog stay listed, so the server's verdict on them is visible instead of silently dropped.
  const codes = [...procedures.map((p) => p.code), ...Object.keys(current).filter((c) => !procedures.some((p) => p.code === c))];
  const describe = (code: string) => procedures.find((p) => p.code === code)?.description ?? "";
  const rowOf = (code: string) => current[code] ?? emptyRow();
  const patch = (code: string, change: Partial<Row>) => setRows({ ...current, [code]: { ...rowOf(code), ...change } });

  const valid = Object.values(current).every((r) => validInt(r.min, 600) && validInt(r.month, 1000) && validInt(r.year, 1000));

  const save = useMutation({
    mutationFn: () =>
      billingApi.saveRules(
        insurer.id,
        codes
          .filter((c) => !isEmpty(rowOf(c)))
          .map((c): InsurerRule => {
            const r = rowOf(c);
            const prefixes = r.prefixes
              .split(/[\s,;]+/)
              .filter(Boolean)
              .map((p) => p.toUpperCase());
            return {
              procedureCode: c,
              minDurationMinutes: intOrNull(r.min),
              maxSessionsPerMonth: intOrNull(r.month),
              maxSessionsPerYear: intOrNull(r.year),
              requiresAuthorization: r.auth,
              requiresCid: r.cid,
              cidPrefixes: prefixes.length > 0 ? prefixes : null,
              requiredDocument: r.document.trim() || null,
            };
          }),
      ),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: rulesKey(insurer.id) });
      await queryClient.invalidateQueries({ queryKey: ["tiss-guide"] });
      await queryClient.invalidateQueries({ queryKey: ["tiss-guides"] });
      toast.success(t("billing.checks.rules.saved"));
      onClose();
    },
    onError: (e) => setError(billingErrorMessage(t, e)),
  });

  const submit = (e: FormEvent) => {
    e.preventDefault();
    setError(null);
    if (valid) save.mutate();
  };
  const numField = (code: string, key: "min" | "month" | "year", label: string, max: number) => (
    <label className="flex flex-col gap-1 text-label-md text-onSurfaceVariant">
      {label}
      <input
        className={inputClass}
        inputMode="numeric"
        value={rowOf(code)[key]}
        aria-invalid={validInt(rowOf(code)[key], max) ? undefined : true}
        onChange={(e) => patch(code, { [key]: e.target.value })}
      />
    </label>
  );

  return (
    <Modal
      title={t("billing.checks.rules.title", { name: insurer.name })}
      onClose={onClose}
      footer={
        <>
          <button type="button" onClick={onClose} className="px-4 py-2 text-label-lg text-onSurface">
            {t("common.cancel")}
          </button>
          <button
            type="submit"
            form="rules-form"
            disabled={rows === null || !valid || save.isPending}
            className="px-4 py-2 rounded-radii-md bg-primary text-label-lg text-onPrimary disabled:opacity-50"
          >
            {t("common.save")}
          </button>
        </>
      }
    >
      <form id="rules-form" onSubmit={submit} className="flex flex-col gap-4 p-5">
        <p className="text-body-md text-onSurfaceVariant">{t("billing.checks.rules.hint")}</p>
        {needsProfile && <p className="text-body-md text-error">{t("billing.profileCouncilHint")}</p>}
        {rules.isError ? (
          <p className="text-body-md text-error">{t("billing.checks.rules.loadFailed")}</p>
        ) : (
          codes.map((code) => {
            const r = rowOf(code);
            return (
              <fieldset key={code} className="flex flex-col gap-3 rounded-radii-md border border-outlineVariant p-4 min-w-0">
                <legend className="px-1 text-label-lg text-onSurface">
                  {code} · {describe(code)}
                </legend>
                <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
                  {numField(code, "min", t("billing.checks.rules.minDuration"), 600)}
                  {numField(code, "month", t("billing.checks.rules.maxMonth"), 1000)}
                  {numField(code, "year", t("billing.checks.rules.maxYear"), 1000)}
                </div>
                <div className="flex flex-wrap gap-x-6 gap-y-2">
                  <label className="inline-flex items-center gap-2 text-label-lg text-onSurface">
                    <input type="checkbox" checked={r.auth} onChange={(e) => patch(code, { auth: e.target.checked })} />
                    {t("billing.checks.rules.requiresAuthorization")}
                  </label>
                  <label className="inline-flex items-center gap-2 text-label-lg text-onSurface">
                    <input type="checkbox" checked={r.cid} onChange={(e) => patch(code, { cid: e.target.checked })} />
                    {t("billing.checks.rules.requiresCid")}
                  </label>
                </div>
                <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                  <label className="flex flex-col gap-1 text-label-md text-onSurfaceVariant">
                    {t("billing.checks.rules.cidPrefixes")}
                    <input className={inputClass} placeholder="F, Z" value={r.prefixes} onChange={(e) => patch(code, { prefixes: e.target.value })} />
                  </label>
                  <label className="flex flex-col gap-1 text-label-md text-onSurfaceVariant">
                    {t("billing.checks.rules.requiredDocument")}
                    <input
                      className={inputClass}
                      maxLength={80}
                      placeholder={t("billing.checks.rules.documentPlaceholder")}
                      value={r.document}
                      onChange={(e) => patch(code, { document: e.target.value })}
                    />
                  </label>
                </div>
              </fieldset>
            );
          })
        )}
        {!valid && <p className="text-body-sm text-onSurfaceVariant">{t("billing.checks.rules.invalid")}</p>}
        {error && (
          <p role="alert" className="text-body-md text-error">
            {error}
          </p>
        )}
      </form>
    </Modal>
  );
}
