import { useEffect, useState, type FormEvent } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { Plus, Trash2 } from "lucide-react";
import { billingApi, pricesKey, type Insurer, type PriceRow } from "@anamnys/shared/api/billing";
import { brlInput, parseBrl } from "@anamnys/shared/lib/billingFormat";
import { toast } from "@anamnys/shared/ui/Toaster";
import { inputClass } from "@/components/patients/FormField";
import Modal from "@/components/patients/Modal";
import { billingErrorMessage } from "./errors";
import { useProcedures } from "./useProcedures";

interface Row {
  key: number;
  procedureCode: string;
  value: string;
  validFrom: string;
}

// New rows start on January 1st of this year, so sessions already held this year still find a price.
const defaultValidFrom = () => `${new Date().getFullYear()}-01-01`;

// One insurer's price table: procedure (an active catalog code) -> BRL value, valid from a date. Saved as a whole.
export default function PriceTableModal({ insurer, onClose }: { insurer: Insurer; onClose: () => void }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const prices = useQuery({ queryKey: pricesKey(insurer.id), queryFn: () => billingApi.prices(insurer.id) });
  const { procedures, needsProfile } = useProcedures();
  const [rows, setRows] = useState<Row[] | null>(null);
  const [nextKey, setNextKey] = useState(0);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (prices.data && rows === null) {
      setRows(prices.data.map((p, i) => ({ key: i, procedureCode: p.procedureCode, value: brlInput(p.unitValue), validFrom: p.validFrom })));
      setNextKey(prices.data.length);
    }
  }, [prices.data, rows]);

  const current = rows ?? [];
  const parsed = current.map((r) => ({ procedureCode: r.procedureCode, unitValue: parseBrl(r.value), validFrom: r.validFrom }));
  const valid = parsed.every((r) => r.procedureCode !== "" && r.unitValue !== null && r.validFrom !== "");

  const save = useMutation({
    mutationFn: () => billingApi.savePrices(insurer.id, parsed as PriceRow[]),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: pricesKey(insurer.id) });
      toast.success(t("billing.prices.saved"));
      onClose();
    },
    onError: (e) => setError(billingErrorMessage(t, e)),
  });

  const patch = (key: number, change: Partial<Row>) => setRows(current.map((r) => (r.key === key ? { ...r, ...change } : r)));
  const add = () => {
    setRows([...current, { key: nextKey, procedureCode: "", value: "", validFrom: defaultValidFrom() }]);
    setNextKey(nextKey + 1);
  };
  const submit = (e: FormEvent) => {
    e.preventDefault();
    setError(null);
    if (valid) save.mutate();
  };

  return (
    <Modal
      title={t("billing.prices.title", { name: insurer.name })}
      onClose={onClose}
      footer={
        <>
          <button type="button" onClick={onClose} className="px-4 py-2 text-label-lg text-onSurface">
            {t("common.cancel")}
          </button>
          <button
            type="submit"
            form="price-form"
            disabled={rows === null || !valid || save.isPending}
            className="px-4 py-2 rounded-radii-md bg-primary text-label-lg text-onPrimary disabled:opacity-50"
          >
            {t("common.save")}
          </button>
        </>
      }
    >
      <form id="price-form" onSubmit={submit} className="flex flex-col gap-4 p-5">
        <p className="text-body-md text-onSurfaceVariant">{t("billing.prices.hint")}</p>
        {needsProfile && <p className="text-body-md text-error">{t("billing.profileCouncilHint")}</p>}
        {prices.isError ? (
          <p className="text-body-md text-error">{t("billing.prices.loadFailed")}</p>
        ) : (
          <>
            {rows !== null && current.length === 0 && <p className="text-body-md text-onSurfaceVariant">{t("billing.prices.empty")}</p>}
            {current.map((r) => (
              <div key={r.key} className="grid grid-cols-1 gap-2 sm:grid-cols-[1fr_8rem_9rem_auto] sm:items-end">
                <label className="flex flex-col gap-1 text-label-md text-onSurfaceVariant">
                  {t("billing.prices.code")}
                  <select className={inputClass} value={r.procedureCode} onChange={(e) => patch(r.key, { procedureCode: e.target.value })}>
                    <option value="">{t("billing.prices.pickProcedure")}</option>
                    {r.procedureCode && !procedures.some((p) => p.code === r.procedureCode) && (
                      <option value={r.procedureCode}>{r.procedureCode}</option>
                    )}
                    {procedures.map((p) => (
                      <option key={p.code} value={p.code}>
                        {p.code} · {p.description}
                      </option>
                    ))}
                  </select>
                </label>
                <label className="flex flex-col gap-1 text-label-md text-onSurfaceVariant">
                  {t("billing.prices.value")}
                  <input
                    className={inputClass}
                    inputMode="decimal"
                    value={r.value}
                    aria-invalid={r.value !== "" && parseBrl(r.value) === null ? true : undefined}
                    onChange={(e) => patch(r.key, { value: e.target.value })}
                  />
                </label>
                <label className="flex flex-col gap-1 text-label-md text-onSurfaceVariant">
                  {t("billing.prices.validFrom")}
                  <input className={inputClass} type="date" value={r.validFrom} onChange={(e) => patch(r.key, { validFrom: e.target.value })} />
                </label>
                <button
                  type="button"
                  aria-label={t("billing.prices.removeRow")}
                  onClick={() => setRows(current.filter((x) => x.key !== r.key))}
                  className="p-2 text-onSurfaceVariant hover:text-error"
                >
                  <Trash2 size={18} />
                </button>
              </div>
            ))}
            <div>
              <button type="button" onClick={add} disabled={rows === null} className="inline-flex items-center gap-1 text-label-lg text-primary hover:underline">
                <Plus size={16} />
                {t("billing.prices.add")}
              </button>
            </div>
            {!valid && <p className="text-body-sm text-onSurfaceVariant">{t("billing.prices.invalidRow")}</p>}
          </>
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
