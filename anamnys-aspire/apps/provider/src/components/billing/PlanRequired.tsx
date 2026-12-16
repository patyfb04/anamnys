import type { ReactNode } from "react";
import { useFeature } from "@anamnys/shared/api/entitlements";
import { useTranslation } from "react-i18next";
import { requiredPlanLabel, type FeatureKey } from "@anamnys/shared/lib/entitlements";
import { appUrls } from "@anamnys/shared/lib/appUrls";

// Shown instead of a gated action when the plan lacks the key (spec 2026-12-13 §6). Data already recorded stays visible around it.
export default function PlanRequired({ feature, className = "" }: { feature: FeatureKey; className?: string }) {
  const { t } = useTranslation();
  return (
    <div role="note" className={`rounded-xl border border-outlineVariant bg-surfaceContainerLow p-3 text-sm text-onSurface ${className}`}>
      <p className="font-semibold">{t("billing.planRequired.title", { feature: t(`billing.featureName.${feature}`), plan: requiredPlanLabel(feature) })}</p>
      <p className="mt-1 text-onSurfaceVariant">{t("billing.planRequired.body")}</p>
      <a href={appUrls.pricing} target="_blank" rel="noopener noreferrer" className="mt-1 inline-block font-semibold text-primary underline">
        {t("billing.planRequired.link")}
      </a>
    </div>
  );
}

// Children when the plan has the key, the notice when it does not, nothing while the keys load.
export function FeatureGate({ feature, children }: { feature: FeatureKey; children: ReactNode }) {
  const { allowed, loading } = useFeature(feature);
  if (loading) return null;
  return allowed ? <>{children}</> : <PlanRequired feature={feature} />;
}
