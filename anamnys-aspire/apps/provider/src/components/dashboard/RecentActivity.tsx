import type { ReactNode } from "react";
import { Link } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { Banknote, ClipboardPen, FileCheck, FilePenLine, ShieldCheck } from "lucide-react";
import type { DashboardActivity, DashboardActivityKind } from "@anamnys/shared/api/dashboard";
import { boxBorder, relativeTime } from "./dashboardUi";

const ICON: Record<DashboardActivityKind, { icon: ReactNode; className: string }> = {
  note_ready: { icon: <FilePenLine size={14} aria-hidden />, className: "bg-primaryContainer text-onPrimaryContainer" },
  note_signed: { icon: <FileCheck size={14} aria-hidden />, className: "bg-secondaryContainer text-onSecondaryContainer" },
  intake_received: { icon: <ClipboardPen size={14} aria-hidden />, className: "bg-surfaceContainerHigh text-onSurfaceVariant" },
  consent_signed: { icon: <ShieldCheck size={14} aria-hidden />, className: "bg-pastelTeal text-onPastelTeal" },
  payment_registered: { icon: <Banknote size={14} aria-hidden />, className: "bg-pastelMint text-onPastelMint" },
};

const action = "mt-1 inline-block text-label-md text-primary hover:underline";

function ActionLink({ item }: { item: DashboardActivity }) {
  const { t } = useTranslation();
  switch (item.kind) {
    case "note_ready":
      return (
        <Link to="/notes/$noteId" params={{ noteId: item.targetId }} className={action}>
          {t("dashboard.activity.review")}
        </Link>
      );
    case "note_signed":
      return (
        <Link to="/notes/$noteId" params={{ noteId: item.targetId }} className={action}>
          {t("dashboard.activity.viewNote")}
        </Link>
      );
    case "intake_received":
      return (
        <Link to="/patients/$patientId/intake/$intakeId" params={{ patientId: item.patientId, intakeId: item.targetId }} className={action}>
          {t("dashboard.activity.open")}
        </Link>
      );
    case "consent_signed":
      return (
        <Link to="/patients/$patientId" params={{ patientId: item.patientId }} search={{ tab: "avaliacao" }} className={action}>
          {t("dashboard.activity.open")}
        </Link>
      );
    case "payment_registered":
      return (
        <Link to="/calendar" search={{ view: "day", date: item.sessionDate ?? undefined }} className={action}>
          {t("dashboard.activity.open")}
        </Link>
      );
  }
}

// "Atividade recente" (spec §5): the newest events of the last 7 days, each with an icon, "<event> para <patient>", a relative
// time and its action link.
export default function RecentActivity({ items, now }: { items: DashboardActivity[]; now: Date }) {
  const { t } = useTranslation();
  const box = `${boxBorder} rounded-radii-lg bg-surfaceContainerLowest p-4 shadow-sm`;
  if (items.length === 0) return <p className={`${box} text-body-md text-onSurfaceVariant`}>{t("dashboard.activity.empty")}</p>;
  return (
    <ul className={`${box} flex flex-col divide-y divide-surfaceContainerHighest`}>
      {items.map((item) => (
        <li key={`${item.kind}-${item.targetId}-${item.at}`} className="flex gap-4 py-3 first:pt-0 last:pb-0">
          <div className={`mt-1 flex h-8 w-8 shrink-0 items-center justify-center rounded-full ${ICON[item.kind].className}`}>
            {ICON[item.kind].icon}
          </div>
          <div className="min-w-0">
            <p className="text-body-md text-onSurface">
              <span className="text-label-lg">{t(`dashboard.activity.kinds.${item.kind}`)}</span>{" "}
              {t("dashboard.activity.forPatient", { name: item.patientName })}
            </p>
            <p className="mt-0.5 text-label-md text-onSurfaceVariant">{relativeTime(item.at, now, t("dashboard.activity.justNow"))}</p>
            <ActionLink item={item} />
          </div>
        </li>
      ))}
    </ul>
  );
}
