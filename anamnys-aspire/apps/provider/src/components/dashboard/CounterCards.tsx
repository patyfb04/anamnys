import type { ReactNode } from "react";
import { Link } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { ClipboardList, FilePenLine, Hourglass, Wallet } from "lucide-react";
import type { DashboardCounts } from "@anamnys/shared/api/dashboard";
import { formatBRL } from "@anamnys/shared/lib/money";
import { boxBorder, PENDING_ANCHOR } from "./dashboardUi";

const card = `${boxBorder} flex items-center justify-between gap-3 rounded-radii-lg p-4 transition-shadow hover:shadow-sm`;
const circle = "flex h-10 w-10 shrink-0 items-center justify-center rounded-full";

function Body({ value, label, icon, iconClass }: { value: ReactNode; label: string; icon: ReactNode; iconClass: string }) {
  return (
    <>
      <div className="min-w-0">
        <p className="text-headline-md text-onSurface">{value}</p>
        <p className="text-label-md uppercase tracking-wider text-onSurfaceVariant">{label}</p>
      </div>
      <div className={`${circle} ${iconClass}`}>{icon}</div>
    </>
  );
}

// The four counters of spec §5, each a link; "Pendências" scrolls to the section of the same name.
export default function CounterCards({ counts }: { counts: DashboardCounts }) {
  const { t } = useTranslation();
  return (
    <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-4">
      <Link to="/note-editor" search={{ status: "pending" }} className={`${card} bg-errorContainer`}>
        <Body
          value={counts.notesToReview}
          label={t("dashboard.counts.review")}
          icon={<FilePenLine size={20} aria-hidden />}
          iconClass="bg-surfaceContainerLowest/60 text-onErrorContainer"
        />
      </Link>
      <Link to="/note-editor" search={{ status: "pending" }} className={`${card} bg-secondaryContainer`}>
        <Body
          value={counts.notesProcessing}
          label={t("dashboard.counts.processing")}
          icon={<Hourglass size={20} aria-hidden />}
          iconClass="bg-surfaceContainerLowest/60 text-onSecondaryContainer"
        />
      </Link>
      <a
        href={`#${PENDING_ANCHOR}`}
        onClick={(e) => {
          e.preventDefault();
          document.getElementById(PENDING_ANCHOR)?.scrollIntoView({ behavior: "smooth", block: "start" });
        }}
        className={`${card} bg-primaryFixed`}
      >
        <Body
          value={counts.pendingTotal}
          label={t("dashboard.counts.pending")}
          icon={<ClipboardList size={20} aria-hidden />}
          iconClass="bg-primaryContainer text-onPrimaryContainer"
        />
      </a>
      <Link to="/financeiro" className={`${card} bg-pastelMint`}>
        <Body
          value={formatBRL(counts.receivableCents)}
          label={t("dashboard.counts.receivable")}
          icon={<Wallet size={20} aria-hidden />}
          iconClass="bg-surfaceContainerLowest/60 text-onPastelMint"
        />
      </Link>
    </div>
  );
}
