import { useState, type FormEvent } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { Archive, ArchiveRestore, Pencil, Plus, ShieldCheck, Tags } from "lucide-react";
import { billingApi, insurersKey, type Insurer } from "@anamnys/shared/api/billing";
import { isValidAnsRegistry } from "@anamnys/shared/lib/billingFormat";
import { toast } from "@anamnys/shared/ui/Toaster";
import FormField from "@/components/patients/FormField";
import Modal from "@/components/patients/Modal";
import ConfirmDialog from "@/components/patients/ConfirmDialog";
import PriceTableModal from "./PriceTableModal";
import RulesModal from "./RulesModal";
import { billingErrorMessage } from "./errors";

const linkBtn = "inline-flex items-center gap-1 px-2 py-1 text-label-lg text-primary hover:underline disabled:opacity-50";

// Configurações → Convênios: the insurers the provider bills (name, ANS registry, provider code, portal) and each one's price table.
export default function InsurersSection({ canCreate = true }: { canCreate?: boolean }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const list = useQuery({ queryKey: insurersKey, queryFn: billingApi.insurers });
  const [editing, setEditing] = useState<Insurer | "new" | null>(null);
  const [pricing, setPricing] = useState<Insurer | null>(null);
  const [ruling, setRuling] = useState<Insurer | null>(null);
  const [removing, setRemoving] = useState<Insurer | null>(null);

  const refresh = async () => {
    await queryClient.invalidateQueries({ queryKey: insurersKey });
    await queryClient.invalidateQueries({ queryKey: ["patient-plans"] });
  };
  const restore = useMutation({
    mutationFn: (i: Insurer) => billingApi.restoreInsurer(i.id),
    onSuccess: refresh,
    onError: (e) => toast.error(billingErrorMessage(t, e)),
  });
  const remove = useMutation({
    mutationFn: (i: Insurer) => billingApi.deleteInsurer(i.id),
    onSuccess: async (archived) => {
      setRemoving(null);
      toast.success(archived ? t("billing.insurers.archivedInstead") : t("billing.insurers.removed"));
      await refresh();
    },
    onError: (e) => {
      setRemoving(null);
      toast.error(billingErrorMessage(t, e));
    },
  });

  const insurers = list.data ?? [];

  return (
    <section className="bg-surfaceContainerLowest border border-outlineVariant rounded-radii-md p-6 flex flex-col gap-4">
      <div className="flex flex-wrap items-start justify-between gap-2">
        <div>
          <h2 className="text-title-md text-onSurface">{t("billing.insurers.title")}</h2>
          <p className="text-body-md text-onSurfaceVariant">{t("billing.insurers.description")}</p>
        </div>
        {canCreate && (
          <button type="button" onClick={() => setEditing("new")} className={linkBtn}>
            <Plus size={16} />
            {t("billing.insurers.new")}
          </button>
        )}
      </div>
      {list.isError ? (
        <p className="text-body-md text-error">{t("billing.insurers.loadFailed")}</p>
      ) : insurers.length === 0 && !list.isPending ? (
        <p className="text-body-md text-onSurfaceVariant">{t("billing.insurers.empty")}</p>
      ) : (
        <ul className="flex flex-col divide-y divide-outlineVariant">
          {insurers.map((i) => (
            <li key={i.id} className="flex flex-wrap items-center justify-between gap-2 py-3">
              <div className="min-w-0">
                <p className={`text-label-lg ${i.archivedAt ? "text-onSurfaceVariant" : "text-onSurface"}`}>
                  {i.name}
                  {i.archivedAt && <span className="ml-2 text-label-md">({t("billing.insurers.archived")})</span>}
                </p>
                <p className="text-body-sm text-onSurfaceVariant">
                  {t("billing.insurers.ansShort")}: {i.ansRegistry ?? "—"} · {t("billing.insurers.providerCodeShort")}: {i.providerCode ?? "—"}
                </p>
              </div>
              <div className="flex flex-wrap items-center">
                {i.portalUrl && (
                  <a href={i.portalUrl} target="_blank" rel="noreferrer noopener" className={linkBtn}>
                    {t("billing.insurers.openPortal")}
                  </a>
                )}
                <button type="button" onClick={() => setPricing(i)} className={linkBtn}>
                  <Tags size={16} />
                  {t("billing.insurers.prices")}
                </button>
                {canCreate && (
                  <>
                    <button type="button" onClick={() => setRuling(i)} className={linkBtn}>
                      <ShieldCheck size={16} />
                      {t("billing.checks.rules.open")}
                    </button>
                    <button type="button" onClick={() => setEditing(i)} className={linkBtn}>
                      <Pencil size={16} />
                      {t("common.edit")}
                    </button>
                  </>
                )}
                {i.archivedAt ? canCreate && (
                  <button type="button" onClick={() => restore.mutate(i)} disabled={restore.isPending} className={linkBtn}>
                    <ArchiveRestore size={16} />
                    {t("billing.insurers.restore")}
                  </button>
                ) : (
                  <button type="button" onClick={() => setRemoving(i)} className={linkBtn}>
                    <Archive size={16} />
                    {t("billing.insurers.removeOrArchive")}
                  </button>
                )}
              </div>
            </li>
          ))}
        </ul>
      )}
      {editing && <InsurerFormModal insurer={editing === "new" ? null : editing} onClose={() => setEditing(null)} />}
      {pricing && <PriceTableModal insurer={pricing} onClose={() => setPricing(null)} />}
      {ruling && <RulesModal insurer={ruling} onClose={() => setRuling(null)} />}
      <ConfirmDialog
        open={removing !== null}
        onOpenChange={(open) => !open && setRemoving(null)}
        title={t("billing.insurers.removeTitle")}
        description={t("billing.insurers.removeDescription", { name: removing?.name ?? "" })}
        confirmLabel={t("billing.insurers.removeOrArchive")}
        destructive
        pending={remove.isPending}
        onConfirm={() => removing && remove.mutate(removing)}
      />
    </section>
  );
}

function InsurerFormModal({ insurer, onClose }: { insurer: Insurer | null; onClose: () => void }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const [name, setName] = useState(insurer?.name ?? "");
  const [ans, setAns] = useState(insurer?.ansRegistry ?? "");
  const [code, setCode] = useState(insurer?.providerCode ?? "");
  const [portal, setPortal] = useState(insurer?.portalUrl ?? "");
  const [error, setError] = useState<string | null>(null);

  const ansOk = ans.trim() === "" || isValidAnsRegistry(ans.trim());
  const valid = name.trim() !== "" && ansOk && code.trim().length <= 14;

  const save = useMutation({
    mutationFn: () => {
      const input = {
        name: name.trim(),
        ansRegistry: ans.trim() || null,
        providerCode: code.trim() || null,
        portalUrl: portal.trim() || null,
      };
      return insurer ? billingApi.updateInsurer(insurer.id, input) : billingApi.createInsurer(input);
    },
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: insurersKey });
      await queryClient.invalidateQueries({ queryKey: ["patient-plans"] });
      onClose();
    },
    onError: (e) => setError(billingErrorMessage(t, e)),
  });

  const submit = (e: FormEvent) => {
    e.preventDefault();
    setError(null);
    if (valid) save.mutate();
  };

  return (
    <Modal
      title={insurer ? t("billing.insurers.editTitle") : t("billing.insurers.newTitle")}
      onClose={onClose}
      footer={
        <div className="flex justify-end gap-2">
          <button type="button" onClick={onClose} className="px-4 py-2 text-label-lg text-onSurface">
            {t("common.cancel")}
          </button>
          <button
            type="submit"
            form="insurer-form"
            disabled={!valid || save.isPending}
            className="px-4 py-2 rounded-radii-md bg-primary text-label-lg text-onPrimary disabled:opacity-50"
          >
            {t("common.save")}
          </button>
        </div>
      }
    >
      <form id="insurer-form" onSubmit={submit} className="flex flex-col gap-4 p-5">
        <FormField label={t("billing.insurers.name")} value={name} maxLength={200} onChange={(e) => setName(e.target.value)} />
        <FormField
          label={t("billing.insurers.ans")}
          value={ans}
          inputMode="numeric"
          maxLength={6}
          onChange={(e) => setAns(e.target.value)}
          error={ansOk ? undefined : [t("billing.insurers.ansInvalid")]}
        />
        <FormField label={t("billing.insurers.providerCode")} value={code} maxLength={14} onChange={(e) => setCode(e.target.value)} />
        <FormField label={t("billing.insurers.portal")} type="url" value={portal} maxLength={500} onChange={(e) => setPortal(e.target.value)} />
        {error && (
          <p role="alert" className="text-body-md text-error">
            {error}
          </p>
        )}
      </form>
    </Modal>
  );
}
