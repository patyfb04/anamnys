import { useState, type FormEvent } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { Pencil, Plus, Trash2 } from "lucide-react";
import {
  authorizationsKey,
  billingApi,
  patientAuthorizationsKey,
  type Authorization,
  type PatientPlan,
} from "@anamnys/shared/api/billing";
import { sessionsText } from "@anamnys/shared/lib/authorizationFormat";
import { toast } from "@anamnys/shared/ui/Toaster";
import FormField, { inputClass } from "@/components/patients/FormField";
import Modal from "@/components/patients/Modal";
import ConfirmDialog from "@/components/patients/ConfirmDialog";
import { billingErrorMessage } from "./errors";
import AuthorizationBadge from "./AuthorizationBadge";
import { useProcedures } from "./useProcedures";

const linkBtn = "inline-flex items-center gap-1 px-2 py-1 text-label-lg text-primary hover:underline disabled:opacity-50";
const today = () => new Date().toLocaleDateString("sv-SE");
const dayOf = (iso: string) => new Date(`${iso}T12:00:00`).toLocaleDateString("pt-BR");

// Patient page -> plan -> "Autorizações": the insurer's authorizations (senhas) of one plan; add, edit, delete (409 in_use).
export default function AuthorizationsDialog({ patientId, plan, onClose }: { patientId: string; plan: PatientPlan; onClose: () => void }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const all = useQuery({ queryKey: patientAuthorizationsKey(patientId), queryFn: () => billingApi.patientAuthorizations(patientId) });
  const items = (all.data ?? []).filter((a) => a.patientPlanId === plan.id);
  const [editing, setEditing] = useState<Authorization | "new" | null>(null);
  const [removing, setRemoving] = useState<Authorization | null>(null);

  const refresh = async () => {
    await queryClient.invalidateQueries({ queryKey: authorizationsKey });
    await queryClient.invalidateQueries({ queryKey: ["tiss-guide"] });
  };
  const remove = useMutation({
    mutationFn: (a: Authorization) => billingApi.removeAuthorization(patientId, a.id),
    onSuccess: async () => {
      setRemoving(null);
      toast.success(t("billing.authorizations.removed"));
      await refresh();
    },
    onError: (e) => {
      setRemoving(null);
      toast.error(billingErrorMessage(t, e));
    },
  });

  if (editing) {
    return (
      <AuthorizationForm
        patientId={patientId}
        plan={plan}
        authorization={editing === "new" ? null : editing}
        onClose={() => setEditing(null)}
        onSaved={refresh}
      />
    );
  }

  return (
    <Modal
      title={t("billing.authorizations.dialogTitle", { insurer: plan.insurerName })}
      onClose={onClose}
      footer={
        <>
          <button type="button" onClick={() => setEditing("new")} className="inline-flex items-center gap-1 px-4 py-2 rounded-radii-md bg-primary text-label-lg text-onPrimary">
            <Plus size={16} />
            {t("billing.authorizations.add")}
          </button>
          <button type="button" onClick={onClose} className="px-4 py-2 text-label-lg text-onSurface">
            {t("common.close")}
          </button>
        </>
      }
    >
      <div className="p-5">
        {all.isError ? (
          <p className="text-body-md text-error">{t("billing.authorizations.loadFailed")}</p>
        ) : items.length === 0 && !all.isPending ? (
          <p className="text-body-md text-onSurfaceVariant">{t("billing.authorizations.none")}</p>
        ) : (
          <ul className="flex flex-col divide-y divide-outlineVariant">
            {items.map((a) => (
              <li key={a.id} className="flex flex-wrap items-center justify-between gap-2 py-3">
                <div className="min-w-0">
                  <p className="text-label-lg text-onSurface">
                    {t("billing.authorizations.activeLine", {
                      number: a.number,
                      code: a.procedureCode,
                      sessions: sessionsText(a.performed, a.sessionsAuthorized),
                      date: dayOf(a.validUntil),
                    })}{" "}
                    <AuthorizationBadge status={a.status} />
                  </p>
                  {a.note && <p className="text-body-sm text-onSurfaceVariant">{a.note}</p>}
                </div>
                <div className="flex items-center">
                  <button type="button" onClick={() => setEditing(a)} className={linkBtn} aria-label={t("common.edit")}>
                    <Pencil size={16} />
                    {t("common.edit")}
                  </button>
                  <button type="button" onClick={() => setRemoving(a)} className={linkBtn} aria-label={t("common.remove")}>
                    <Trash2 size={16} />
                    {t("common.remove")}
                  </button>
                </div>
              </li>
            ))}
          </ul>
        )}
      </div>
      <ConfirmDialog
        open={removing !== null}
        onOpenChange={(open) => !open && setRemoving(null)}
        title={t("billing.authorizations.removeTitle")}
        description={t("billing.authorizations.removeDescription", { number: removing?.number ?? "" })}
        confirmLabel={t("common.remove")}
        destructive
        pending={remove.isPending}
        onConfirm={() => removing && remove.mutate(removing)}
      />
    </Modal>
  );
}

function AuthorizationForm({
  patientId,
  plan,
  authorization,
  onClose,
  onSaved,
}: {
  patientId: string;
  plan: PatientPlan;
  authorization: Authorization | null;
  onClose: () => void;
  onSaved: () => Promise<void>;
}) {
  const { t } = useTranslation();
  const { procedures, needsProfile } = useProcedures();
  const [number, setNumber] = useState(authorization?.number ?? "");
  const [code, setCode] = useState(authorization?.procedureCode ?? "");
  const [authDate, setAuthDate] = useState(authorization?.authorizationDate ?? today());
  const [sessions, setSessions] = useState(String(authorization?.sessionsAuthorized ?? ""));
  const [validFrom, setValidFrom] = useState(authorization?.validFrom ?? today());
  const [validUntil, setValidUntil] = useState(authorization?.validUntil ?? "");
  const [note, setNote] = useState(authorization?.note ?? "");
  const [error, setError] = useState<string | null>(null);

  const sess = Number(sessions);
  const valid =
    number.trim() !== "" && number.trim().length <= 20 && code !== "" &&
    authDate !== "" && authDate <= today() &&
    Number.isInteger(sess) && sess >= 1 && sess <= 999 &&
    validFrom !== "" && validUntil !== "" && validUntil >= validFrom && note.length <= 200;

  const save = useMutation({
    mutationFn: () => {
      const input = {
        patientPlanId: plan.id,
        procedureCode: code,
        number: number.trim(),
        authorizationDate: authDate,
        sessionsAuthorized: sess,
        validFrom,
        validUntil,
        note: note.trim() || null,
      };
      return authorization ? billingApi.updateAuthorization(patientId, authorization.id, input) : billingApi.addAuthorization(patientId, input);
    },
    onSuccess: async () => {
      toast.success(t("billing.authorizations.saved"));
      await onSaved();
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
      title={authorization ? t("billing.authorizations.editTitle") : t("billing.authorizations.newTitle")}
      onClose={onClose}
      footer={
        <>
          <button type="button" onClick={onClose} className="px-4 py-2 text-label-lg text-onSurface">
            {t("common.cancel")}
          </button>
          <button
            type="submit"
            form="authorization-form"
            disabled={!valid || save.isPending}
            className="px-4 py-2 rounded-radii-md bg-primary text-label-lg text-onPrimary disabled:opacity-50"
          >
            {t("common.save")}
          </button>
        </>
      }
    >
      <form id="authorization-form" onSubmit={submit} className="flex flex-col gap-4 p-5">
        <FormField label={t("billing.authorizations.number")} value={number} maxLength={20} onChange={(e) => setNumber(e.target.value)} />
        <label className="flex flex-col gap-1 text-label-md text-onSurfaceVariant">
          {t("billing.authorizations.procedure")}
          {needsProfile && <span className="text-error">{t("billing.profileCouncilHint")}</span>}
          <select className={inputClass} value={code} onChange={(e) => setCode(e.target.value)}>
            <option value="">{t("billing.authorizations.pickProcedure")}</option>
            {code && !procedures.some((p) => p.code === code) && <option value={code}>{code}</option>}
            {procedures.map((p) => (
              <option key={p.code} value={p.code}>
                {p.code} · {p.description}
              </option>
            ))}
          </select>
        </label>
        <div className="grid gap-4 sm:grid-cols-2">
          <FormField label={t("billing.authorizations.authorizationDate")} type="date" max={today()} value={authDate} onChange={(e) => setAuthDate(e.target.value)} />
          <FormField label={t("billing.authorizations.sessions")} inputMode="numeric" value={sessions} onChange={(e) => setSessions(e.target.value)} />
          <FormField label={t("billing.authorizations.validFrom")} type="date" value={validFrom} onChange={(e) => setValidFrom(e.target.value)} />
          <FormField label={t("billing.authorizations.validUntil")} type="date" min={validFrom} value={validUntil} onChange={(e) => setValidUntil(e.target.value)} />
        </div>
        <FormField label={t("billing.authorizations.note")} value={note} maxLength={200} onChange={(e) => setNote(e.target.value)} />
        {error && (
          <p role="alert" className="text-body-md text-error">
            {error}
          </p>
        )}
      </form>
    </Modal>
  );
}
