import { useState } from "react";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { Loader2, Plus, Trash2 } from "lucide-react";
import { ApiError } from "@anamnys/shared/api/client";
import { safetyPlanApi, safetyPlanKey } from "@anamnys/shared/api/safetyPlan";
import { MAX_CONTACTS, MAX_CONTACT_FIELD_LENGTH, MAX_SECTION_LENGTH, validateDraft } from "@anamnys/shared/lib/safetyPlan";
import type { SafetyPlan, SafetyPlanDraftInput } from "@anamnys/shared/lib/types";
import { toast } from "@anamnys/shared/ui/Toaster";
import ConfirmDialog from "@/components/patients/ConfirmDialog";
import { todayIso } from "@/components/patients/format";

export const secondaryButton =
  "inline-flex items-center gap-1.5 rounded-radii-md border border-outlineVariant px-3 py-1.5 text-label-md text-primary hover:bg-pastelLavender disabled:opacity-60";
export const primaryButton =
  "inline-flex items-center gap-2 rounded-radii-md bg-primary px-4 py-2 text-label-lg text-onPrimary hover:opacity-90 disabled:opacity-60";
const inputClass =
  "w-full rounded-radii-md border border-outlineVariant bg-surfaceContainerLowest px-3 py-2 text-body-md text-onSurface outline-none focus:border-primary";

type Errors = Record<string, string>;

// The draft being edited: three text sections, contacts and the review date. "Assinar" saves first, then signs.
export default function SafetyPlanForm({ patientId, draft }: { patientId: string; draft: SafetyPlan }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const [input, setInput] = useState<SafetyPlanDraftInput>({
    warningSigns: draft.warningSigns,
    copingStrategies: draft.copingStrategies,
    meansRestriction: draft.meansRestriction,
    contacts: draft.contacts,
    reviewOn: draft.reviewOn,
  });
  const [errors, setErrors] = useState<Errors>({});
  const [signing, setSigning] = useState(false);
  const [discarding, setDiscarding] = useState(false);

  const refresh = () => queryClient.invalidateQueries({ queryKey: safetyPlanKey(patientId) });
  const fail = (e: unknown) => {
    if (e instanceof ApiError && e.status === 422 && e.errors) {
      setErrors(Object.fromEntries(Object.entries(e.errors).map(([k, v]) => [k, v[0]])));
      return;
    }
    toast.error(t(`safetyPlan.errors.${e instanceof ApiError && e.code ? e.code : "unknown"}`, { defaultValue: t("safetyPlan.errors.unknown") }));
    void refresh();
  };

  const save = useMutation({
    mutationFn: () => safetyPlanApi.saveDraft(patientId, input),
    onSuccess: async () => {
      await refresh();
      toast.success(t("safetyPlan.saved"));
    },
    onError: fail,
  });
  const sign = useMutation({
    mutationFn: async () => {
      await safetyPlanApi.saveDraft(patientId, input);
      return safetyPlanApi.sign(patientId);
    },
    onSuccess: async () => {
      setSigning(false);
      await refresh();
      toast.success(t("safetyPlan.signed"));
    },
    onError: (e) => {
      setSigning(false);
      fail(e);
    },
  });
  const discard = useMutation({
    mutationFn: () => safetyPlanApi.discardDraft(patientId),
    onSuccess: async () => {
      setDiscarding(false);
      await refresh();
    },
    onError: (e) => {
      setDiscarding(false);
      fail(e);
    },
  });

  // Client validation first, so a known mistake costs no request.
  const check = (): boolean => {
    const found = validateDraft(input);
    setErrors(Object.fromEntries(Object.entries(found).map(([k, v]) => [k, t(`safetyPlan.errors.${v}`)])));
    return Object.keys(found).length === 0;
  };
  const busy = save.isPending || sign.isPending || discard.isPending;
  const setContact = (i: number, patch: Partial<SafetyPlanDraftInput["contacts"][number]>) =>
    setInput({ ...input, contacts: input.contacts.map((c, j) => (j === i ? { ...c, ...patch } : c)) });

  const section = (key: "warningSigns" | "copingStrategies" | "meansRestriction") => (
    <label className="flex flex-col gap-1 text-label-md text-onSurfaceVariant">
      {t(`safetyPlan.sections.${key}`)}
      <span className="text-body-sm">{t(`safetyPlan.hints.${key}`)}</span>
      <textarea
        value={input[key]}
        onChange={(e) => setInput({ ...input, [key]: e.target.value })}
        rows={4}
        maxLength={MAX_SECTION_LENGTH}
        aria-invalid={!!errors[key]}
        className={`${inputClass} resize-y`}
      />
      {errors[key] && <span className="text-body-sm text-error">{errors[key]}</span>}
    </label>
  );

  return (
    <div className="flex flex-col gap-4">
      {section("warningSigns")}
      {section("copingStrategies")}

      <fieldset className="flex flex-col gap-2">
        <legend className="text-label-md text-onSurfaceVariant">{t("safetyPlan.sections.contacts")}</legend>
        <p className="text-body-sm text-onSurfaceVariant">{t("safetyPlan.hints.contacts")}</p>
        {input.contacts.map((c, i) => (
          <div key={i} className="flex flex-col gap-2 sm:flex-row">
            <input
              aria-label={t("safetyPlan.contact.name")}
              placeholder={t("safetyPlan.contact.name")}
              value={c.name}
              maxLength={MAX_CONTACT_FIELD_LENGTH}
              onChange={(e) => setContact(i, { name: e.target.value })}
              className={inputClass}
            />
            <input
              aria-label={t("safetyPlan.contact.phone")}
              placeholder={t("safetyPlan.contact.phone")}
              value={c.phone ?? ""}
              maxLength={MAX_CONTACT_FIELD_LENGTH}
              onChange={(e) => setContact(i, { phone: e.target.value })}
              className={inputClass}
            />
            <input
              aria-label={t("safetyPlan.contact.note")}
              placeholder={t("safetyPlan.contact.note")}
              value={c.note ?? ""}
              maxLength={MAX_CONTACT_FIELD_LENGTH}
              onChange={(e) => setContact(i, { note: e.target.value })}
              className={inputClass}
            />
            <button
              type="button"
              aria-label={t("safetyPlan.contact.remove")}
              onClick={() => setInput({ ...input, contacts: input.contacts.filter((_, j) => j !== i) })}
              className="rounded-radii-md px-2 text-onSurfaceVariant hover:bg-pastelLavender"
            >
              <Trash2 size={16} aria-hidden />
            </button>
          </div>
        ))}
        {errors.contacts && <p className="text-body-sm text-error">{errors.contacts}</p>}
        <div>
          <button
            type="button"
            disabled={input.contacts.length >= MAX_CONTACTS}
            onClick={() => setInput({ ...input, contacts: [...input.contacts, { name: "", phone: null, note: null }] })}
            className={secondaryButton}
          >
            <Plus size={14} aria-hidden />
            {t("safetyPlan.contact.add")}
          </button>
        </div>
      </fieldset>

      {section("meansRestriction")}

      <label className="flex flex-col gap-1 text-label-md text-onSurfaceVariant sm:max-w-xs">
        {t("safetyPlan.reviewOn")}
        <input
          type="date"
          value={input.reviewOn ?? ""}
          min={todayIso()}
          onChange={(e) => setInput({ ...input, reviewOn: e.target.value || null })}
          aria-invalid={!!errors.reviewOn}
          className={inputClass}
        />
        {errors.reviewOn && <span className="text-body-sm text-error">{errors.reviewOn}</span>}
      </label>
      {errors.sections && <p role="alert" className="text-body-sm text-error">{errors.sections}</p>}

      <div className="flex flex-wrap items-center gap-2">
        <button type="button" disabled={busy} onClick={() => check() && save.mutate()} className={secondaryButton}>
          {save.isPending && <Loader2 size={14} className="animate-spin" aria-hidden />}
          {t("safetyPlan.save")}
        </button>
        <button type="button" disabled={busy} onClick={() => check() && setSigning(true)} className={primaryButton}>
          {t("safetyPlan.sign")}
        </button>
        <button
          type="button"
          disabled={busy}
          onClick={() => setDiscarding(true)}
          className="rounded-radii-md px-3 py-1.5 text-label-md text-error hover:bg-errorContainer disabled:opacity-60"
        >
          {t("safetyPlan.discard")}
        </button>
      </div>

      <ConfirmDialog
        open={signing}
        onOpenChange={setSigning}
        title={t("safetyPlan.sign")}
        description={t("safetyPlan.signConfirm")}
        confirmLabel={t("safetyPlan.sign")}
        pending={sign.isPending}
        onConfirm={() => sign.mutate()}
      />
      <ConfirmDialog
        open={discarding}
        onOpenChange={setDiscarding}
        title={t("safetyPlan.discard")}
        description={t("safetyPlan.discardConfirm")}
        confirmLabel={t("safetyPlan.discard")}
        destructive
        pending={discard.isPending}
        onConfirm={() => discard.mutate()}
      />
    </div>
  );
}
