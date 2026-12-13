import { useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { Download, LifeBuoy } from "lucide-react";
import { ApiError } from "@anamnys/shared/api/client";
import { safetyPlanApi, safetyPlanKey } from "@anamnys/shared/api/safetyPlan";
import { contactLine, isReviewOverdue } from "@anamnys/shared/lib/safetyPlan";
import type { SafetyPlan } from "@anamnys/shared/lib/types";
import Badge from "@anamnys/shared/ui/Badge";
import { toast } from "@anamnys/shared/ui/Toaster";
import DetailCard from "@/components/patients/detail/DetailCard";
import { formatDate, formatDay, todayIso } from "@/components/patients/format";
import SafetyPlanForm, { primaryButton, secondaryButton } from "./SafetyPlanForm";

// Patient page, Resumo tab (design/specs/2026-12-12-safety-plan-design.md §5). A professional act: no risk levels, no colours of risk.
export default function SafetyPlanCard({ patientId, readOnly }: { patientId: string; readOnly: boolean }) {
  const { t, i18n } = useTranslation();
  const queryClient = useQueryClient();
  const query = useQuery({ queryKey: safetyPlanKey(patientId), queryFn: () => safetyPlanApi.get(patientId), staleTime: 0 });
  const [openVersion, setOpenVersion] = useState<string | null>(null);
  const version = useQuery({
    queryKey: [...safetyPlanKey(patientId), "version", openVersion],
    queryFn: () => safetyPlanApi.version(patientId, openVersion!),
    enabled: openVersion !== null,
  });

  // "Criar plano" and "Revisar" both open a draft (a review starts from the signed text).
  const create = useMutation({
    mutationFn: () => safetyPlanApi.createDraft(patientId),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: safetyPlanKey(patientId) }),
    onError: (e) => {
      toast.error(t(`safetyPlan.errors.${e instanceof ApiError && e.code ? e.code : "unknown"}`, { defaultValue: t("safetyPlan.errors.unknown") }));
      void queryClient.invalidateQueries({ queryKey: safetyPlanKey(patientId) });
    },
  });

  const data = query.data;
  const locale = i18n.language;
  return (
    <DetailCard title={t("safetyPlan.title")} icon={<LifeBuoy size={20} />}>
      {query.isError ? (
        <p className="text-body-md text-error">{t("safetyPlan.loadFailed")}</p>
      ) : !data ? null : data.draft && !readOnly ? (
        <SafetyPlanForm key={data.draft.id} patientId={patientId} draft={data.draft} />
      ) : data.current ? (
        <div className="flex flex-col gap-4">
          <PlanView plan={data.current} locale={locale} />
          <div className="flex flex-wrap items-center gap-2">
            {!readOnly && (
              <button type="button" disabled={create.isPending} onClick={() => create.mutate()} className={secondaryButton}>
                {t("safetyPlan.review")}
              </button>
            )}
            <PdfLink patientId={patientId} id={data.current.id} />
          </div>
        </div>
      ) : (
        <div className="flex flex-col items-start gap-3">
          <p className="text-body-md text-onSurfaceVariant">{t("safetyPlan.empty")}</p>
          {!readOnly && (
            <button type="button" disabled={create.isPending} onClick={() => create.mutate()} className={primaryButton}>
              {t("safetyPlan.create")}
            </button>
          )}
        </div>
      )}

      {data && data.history.length > 0 && (
        <div className="mt-4 flex flex-col gap-2">
          <h3 className="text-label-lg text-onSurfaceVariant">{t("safetyPlan.history")}</h3>
          <ul className="flex flex-col gap-1 text-body-sm text-onSurfaceVariant">
            {data.history.map((h) => (
              <li key={h.id}>
                <button
                  type="button"
                  aria-expanded={openVersion === h.id}
                  onClick={() => setOpenVersion(openVersion === h.id ? null : h.id)}
                  className="text-primary hover:underline"
                >
                  {t("safetyPlan.versionLine", { version: h.version, date: formatDate(h.signedAt, locale) })}
                </button>
              </li>
            ))}
          </ul>
          {openVersion && version.data && (
            <div className="flex flex-col gap-3 rounded-radii-lg border border-outlineVariant p-4">
              <PlanView plan={version.data} locale={locale} />
              <div>
                <PdfLink patientId={patientId} id={version.data.id} />
              </div>
            </div>
          )}
          {openVersion && version.isError && <p className="text-body-md text-error">{t("safetyPlan.loadFailed")}</p>}
        </div>
      )}
    </DetailCard>
  );
}

function PdfLink({ patientId, id }: { patientId: string; id: string }) {
  const { t } = useTranslation();
  return (
    <a href={safetyPlanApi.pdfUrl(patientId, id)} target="_blank" rel="noreferrer" className={secondaryButton}>
      <Download size={14} aria-hidden />
      {t("safetyPlan.download")}
    </a>
  );
}

// A signed or superseded version, read-only.
function PlanView({ plan, locale }: { plan: SafetyPlan; locale: string }) {
  const { t } = useTranslation();
  const overdue = plan.status === "signed" && isReviewOverdue(plan.reviewOn, todayIso());
  const text = (key: "warningSigns" | "copingStrategies" | "meansRestriction") =>
    plan[key].trim() && (
      <div key={key}>
        <h3 className="text-label-lg text-onSurface">{t(`safetyPlan.sections.${key}`)}</h3>
        <p className="whitespace-pre-wrap text-body-md text-onSurfaceVariant">{plan[key]}</p>
      </div>
    );
  return (
    <div className="flex flex-col gap-3">
      <div className="flex flex-wrap items-center gap-2 text-body-sm text-onSurfaceVariant">
        <span>
          {t("safetyPlan.signedLine", { version: plan.version, date: formatDate(plan.signedAt, locale), name: plan.signedByName ?? "" })}
        </span>
        {plan.reviewOn && <span>{t("safetyPlan.reviewLine", { date: formatDay(plan.reviewOn, locale) })}</span>}
        {overdue && <Badge label={t("safetyPlan.overdue")} tone="neutral" />}
      </div>
      {text("warningSigns")}
      {text("copingStrategies")}
      {plan.contacts.length > 0 && (
        <div>
          <h3 className="text-label-lg text-onSurface">{t("safetyPlan.sections.contacts")}</h3>
          <ul className="list-disc pl-5 text-body-md text-onSurfaceVariant">
            {plan.contacts.map((c, i) => (
              <li key={i}>{contactLine(c)}</li>
            ))}
          </ul>
        </div>
      )}
      {text("meansRestriction")}
    </div>
  );
}
