import { createFileRoute, useLocation, useNavigate } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import BookingPolicySection from "../../../components/settings/BookingPolicySection";
import AvailabilitySection from "../../../components/settings/AvailabilitySection";
import AccountExportSection from "../../../components/settings/AccountExportSection";
import RoomSettingsSection from "../../../components/settings/RoomSettingsSection";
import DocumentSettingsSection from "../../../components/settings/DocumentSettingsSection";
import RetentionSettingsSection from "../../../components/settings/RetentionSettingsSection";
import TranscriptRetentionSection from "../../../components/settings/TranscriptRetentionSection";
import PseudonymizationBackfillSection from "../../../components/settings/PseudonymizationBackfillSection";
import PlanRequired, { FeatureGate } from "@/components/billing/PlanRequired";
import { useFeature } from "@anamnys/shared/api/entitlements";
import AnalysisSettingsSection from "../../../components/settings/AnalysisSettingsSection";
import SpeechSettingsSection from "../../../components/settings/SpeechSettingsSection";
import IntakeTemplatesSection from "../../../components/settings/IntakeTemplatesSection";
import InsurersSection from "../../../components/billing/InsurersSection";
import SessionPriceSection from "../../../components/settings/SessionPriceSection";
import FolderTabs from "../../../components/FolderTabs";

type Tab = "agenda" | "prontuario" | "geral";
const TABS: Tab[] = ["geral", "agenda", "prontuario"];

// Sections reached by a hash link (the bell's account export notice) open on their tab.
const TAB_OF_HASH: Record<string, Tab> = { "exportar-dados": "geral" };

export const Route = createFileRoute("/_app/settings/")({
  validateSearch: (search: Record<string, unknown>): { tab?: Tab } => ({
    tab: TABS.includes(search.tab as Tab) ? (search.tab as Tab) : undefined,
  }),
  component: SettingsPage,
});

function SettingsPage() {
  const tiss = useFeature("tiss");
  const { t } = useTranslation();
  const navigate = useNavigate();
  const { hash } = useLocation();
  const { tab: chosen } = Route.useSearch();
  const tab = chosen ?? TAB_OF_HASH[hash] ?? "geral";

  return (
    <div className="p-4 md:p-8 flex flex-col gap-6">
      <h1 className="text-headline-sm text-onSurface">{t("settings.pageTitle")}</h1>
      <FolderTabs
        label={t("settings.tabs.label")}
        active={tab}
        onSelect={(id) => void navigate({ to: "/settings", search: { tab: id } })}
        tabs={TABS.map((id) => ({ id, label: t(`settings.tabs.${id}`) }))}
      >
        {tab === "agenda" && (
          <>
            <AvailabilitySection />
            <BookingPolicySection />
            <FeatureGate feature="own_room">
              <RoomSettingsSection />
            </FeatureGate>
          </>
        )}
        {tab === "prontuario" && (
          <>
            <DocumentSettingsSection />
            <RetentionSettingsSection />
            <TranscriptRetentionSection />
            <FeatureGate feature="longitudinal">
              <SpeechSettingsSection />
            </FeatureGate>
            <PseudonymizationBackfillSection />
            <FeatureGate feature="longitudinal">
              <AnalysisSettingsSection />
            </FeatureGate>
            <IntakeTemplatesSection />
          </>
        )}
        {tab === "geral" && (
          <>
            {!tiss.loading && !tiss.allowed && <PlanRequired feature="tiss" />}
            <InsurersSection canCreate={tiss.loading || tiss.allowed} />
            <SessionPriceSection />
            <AccountExportSection />
          </>
        )}
      </FolderTabs>
    </div>
  );
}
