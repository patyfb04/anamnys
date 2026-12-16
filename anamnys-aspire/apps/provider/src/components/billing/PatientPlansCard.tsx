import { useState, type FormEvent } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { HeartPulse, Pencil, Plus, Trash2 } from "lucide-react";
import { billingApi, insurersKey, patientAuthorizationsKey, plansKey, type PatientPlan } from "@anamnys/shared/api/billing";
import { pickActiveAuthorization, sessionsText } from "@anamnys/shared/lib/authorizationFormat";
import { toast } from "@anamnys/shared/ui/Toaster";
import DetailCard from "@/components/patients/detail/DetailCard";
import FormField, { inputClass } from "@/components/patients/FormField";
import Modal from "@/components/patients/Modal";
import ConfirmDialog from "@/components/patients/ConfirmDialog";
import { billingErrorMessage } from "./errors";
import AuthorizationBadge from "./AuthorizationBadge";
import AuthorizationsDialog from "./AuthorizationsDialog";

const linkBtn = "inline-flex items-center gap-1 px-2 py-1 text-label-lg text-primary hover:underline disabled:opacity-50";
const today = () => new Date().toLocaleDateString("sv-SE");
const dayOf = (iso: string) => new Date(`${iso}T12:00:00`).toLocaleDateString("pt-BR");

// Patient page -> "Planos de saúde": the plans a patient bills through (insurer, card, plan name, validity, primary).
export default function PatientPlansCard({ patientId, readOnly, canCreate = true }: { patientId: string; readOnly?: boolean; canCreate?: boolean }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const plans = useQuery({ queryKey: plansKey(patientId), queryFn: () => billingApi.plans(patientId) });
  const [editing, setEditing] = useState<PatientPlan | "new" | null>(null);
  const [removing, setRemoving] = useState<PatientPlan | null>(null);
  const [managing, setManaging] = useState<PatientPlan | null>(null);
  const authorizations = useQuery({ queryKey: patientAuthorizationsKey(patientId), queryFn: () => billingApi.patientAuthorizations(patientId) });

  const remove = useMutation({
    mutationFn: (p: PatientPlan) => billingApi.removePlan(patientId, p.id),
    onSuccess: async () => {
      setRemoving(null);
      toast.success(t("billing.plans.removed"));
      await queryClient.invalidateQueries({ queryKey: plansKey(patientId) });
    },
    onError: (e) => {
      setRemoving(null);
      toast.error(billingErrorMessage(t, e));
    },
  });

  return (
    <DetailCard
      title={t("billing.plans.title")}
      icon={<HeartPulse size={20} />}
      action={
        !readOnly && canCreate && (
          <button type="button" onClick={() => setEditing("new")} className={linkBtn}>
            <Plus size={16} />
            {t("billing.plans.add")}
          </button>
        )
      }
    >
      {plans.isError ? (
        <p className="text-body-md text-error">{t("billing.plans.loadFailed")}</p>
      ) : (plans.data ?? []).length === 0 && !plans.isPending ? (
        <p className="text-body-md text-onSurfaceVariant">{t("billing.plans.empty")}</p>
      ) : (
        <ul className="flex flex-col divide-y divide-outlineVariant">
          {(plans.data ?? []).map((p) => {
            const active = pickActiveAuthorization(authorizations.data ?? [], p.id);
            const expired = p.validUntil !== null && p.validUntil < today();
            return (
              <li key={p.id} className="flex flex-wrap items-center justify-between gap-2 py-3">
                <div className="min-w-0">
                  <p className="text-label-lg text-onSurface">
                    {p.insurerName}
                    {p.planName ? ` · ${p.planName}` : ""}
                    {p.isPrimary && <span className="ml-2 rounded-radii-full bg-pastelLavender px-2 py-0.5 text-label-md">{t("billing.plans.primaryBadge")}</span>}
                    {expired && <span className="ml-2 text-label-md text-error">{t("billing.plans.expired")}</span>}
                  </p>
                  <p className="text-body-sm text-onSurfaceVariant">
                    {p.cardNumber}
                    {p.validUntil ? ` · ${t("billing.plans.validUntilShort", { date: dayOf(p.validUntil) })}` : ""} ·{" "}
                    {t("billing.plans.guides", { count: p.guideCount })}
                  </p>
                  {active && (
                    <p className="text-body-sm text-onSurfaceVariant">
                      {t("billing.authorizations.activeLine", {
                        number: active.number,
                        code: active.procedureCode,
                        sessions: sessionsText(active.performed, active.sessionsAuthorized),
                        date: dayOf(active.validUntil),
                      })}{" "}
                      <AuthorizationBadge status={active.status} />
                    </p>
                  )}
                </div>
                {!readOnly && (
                  <div className="flex items-center">
                    {canCreate && (
                      <>
                        <button type="button" onClick={() => setManaging(p)} className={linkBtn}>
                          {t("billing.authorizations.manage")}
                        </button>
                        <button type="button" onClick={() => setEditing(p)} className={linkBtn} aria-label={t("common.edit")}>
                          <Pencil size={16} />
                          {t("common.edit")}
                        </button>
                      </>
                    )}
                    <button type="button" onClick={() => setRemoving(p)} className={linkBtn} aria-label={t("common.remove")}>
                      <Trash2 size={16} />
                      {t("common.remove")}
                    </button>
                  </div>
                )}
              </li>
            );
          })}
        </ul>
      )}
      {managing && <AuthorizationsDialog patientId={patientId} plan={managing} onClose={() => setManaging(null)} />}
      {editing && <PlanFormModal patientId={patientId} plan={editing === "new" ? null : editing} onClose={() => setEditing(null)} />}
      <ConfirmDialog
        open={removing !== null}
        onOpenChange={(open) => !open && setRemoving(null)}
        title={t("billing.plans.removeTitle")}
        description={t("billing.plans.removeDescription", { name: removing?.insurerName ?? "" })}
        confirmLabel={t("common.remove")}
        destructive
        pending={remove.isPending}
        onConfirm={() => removing && remove.mutate(removing)}
      />
    </DetailCard>
  );
}

function PlanFormModal({ patientId, plan, onClose }: { patientId: string; plan: PatientPlan | null; onClose: () => void }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const insurers = useQuery({ queryKey: insurersKey, queryFn: billingApi.insurers });
  const [insurerId, setInsurerId] = useState(plan?.insurerId ?? "");
  const [card, setCard] = useState(plan?.cardNumber ?? "");
  const [planName, setPlanName] = useState(plan?.planName ?? "");
  const [validUntil, setValidUntil] = useState(plan?.validUntil ?? "");
  const [primary, setPrimary] = useState(plan?.isPrimary ?? false);
  const [error, setError] = useState<string | null>(null);

  // Archived insurers take no new plan; an existing plan keeps its own (archived) insurer in the list.
  const options = (insurers.data ?? []).filter((i) => !i.archivedAt || i.id === plan?.insurerId);
  const valid = insurerId !== "" && card.trim() !== "" && card.trim().length <= 20 && planName.length <= 100;

  const save = useMutation({
    mutationFn: () => {
      const input = {
        insurerId,
        cardNumber: card.trim(),
        planName: planName.trim() || null,
        validUntil: validUntil || null,
        isPrimary: primary,
      };
      return plan ? billingApi.updatePlan(patientId, plan.id, input) : billingApi.addPlan(patientId, input);
    },
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: plansKey(patientId) });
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
      title={plan ? t("billing.plans.editTitle") : t("billing.plans.newTitle")}
      onClose={onClose}
      footer={
        <>
          <button type="button" onClick={onClose} className="px-4 py-2 text-label-lg text-onSurface">
            {t("common.cancel")}
          </button>
          <button
            type="submit"
            form="plan-form"
            disabled={!valid || save.isPending}
            className="px-4 py-2 rounded-radii-md bg-primary text-label-lg text-onPrimary disabled:opacity-50"
          >
            {t("common.save")}
          </button>
        </>
      }
    >
      <form id="plan-form" onSubmit={submit} className="flex flex-col gap-4 p-5">
        {insurers.isSuccess && options.length === 0 && <p className="text-body-md text-onSurfaceVariant">{t("billing.plans.noInsurers")}</p>}
        <label className="flex flex-col gap-1 text-label-md text-onSurfaceVariant">
          {t("billing.plans.insurer")}
          <select className={inputClass} value={insurerId} onChange={(e) => setInsurerId(e.target.value)}>
            <option value="">{t("billing.plans.pickInsurer")}</option>
            {options.map((i) => (
              <option key={i.id} value={i.id}>
                {i.name}
              </option>
            ))}
          </select>
        </label>
        <FormField label={t("billing.plans.card")} value={card} maxLength={20} onChange={(e) => setCard(e.target.value)} />
        <FormField label={t("billing.plans.planName")} value={planName} maxLength={100} onChange={(e) => setPlanName(e.target.value)} />
        <FormField label={t("billing.plans.validUntil")} type="date" value={validUntil} onChange={(e) => setValidUntil(e.target.value)} />
        <label className="flex items-start gap-2 text-body-md text-onSurface">
          <input type="checkbox" className="mt-1" checked={primary} onChange={(e) => setPrimary(e.target.checked)} />
          <span>
            {t("billing.plans.primary")}
            <span className="block text-body-sm text-onSurfaceVariant">{t("billing.plans.primaryHint")}</span>
          </span>
        </label>
        {error && (
          <p role="alert" className="text-body-md text-error">
            {error}
          </p>
        )}
      </form>
    </Modal>
  );
}
