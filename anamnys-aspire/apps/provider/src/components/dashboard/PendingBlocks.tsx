import type { ReactNode } from "react";
import { Link } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import type { DashboardList, DashboardPending } from "@anamnys/shared/api/dashboard";
import { formatBRL } from "@anamnys/shared/lib/money";
import { PRACTICE_ZONE, formatDate, zonedParts } from "@/components/calendar/calendarTime";
import { boxBorder } from "./dashboardUi";

const CAP = 5;
const box = `${boxBorder} flex flex-col gap-2 rounded-radii-lg bg-surfaceContainerLowest p-4 shadow-sm`;
const rowClass = "flex flex-wrap items-center justify-between gap-2 rounded-radii-sm px-1 py-2 text-body-md text-onSurface hover:bg-surfaceContainerLow";
const badge = "rounded-full px-2 py-0.5 text-label-md";

function Block<T>({ title, list, seeAll, children }: { title: string; list: DashboardList<T> | null; seeAll?: ReactNode; children: (item: T) => ReactNode }) {
  if (!list || list.total === 0) return null;
  return (
    <section className={box}>
      <h3 className="flex items-center justify-between gap-2 text-label-lg text-onSurface">
        {title}
        <span className={`${badge} bg-surfaceContainerHigh text-onSurfaceVariant`}>{list.total}</span>
      </h3>
      <ul className="flex flex-col divide-y divide-surfaceContainerHighest">{list.items.map(children)}</ul>
      {list.total > CAP && seeAll && <div className="text-label-md text-primary hover:underline">{seeAll}</div>}
    </section>
  );
}

function hasPending(p: DashboardPending): boolean {
  return p.failedNotes.total > 0 || p.safetyPlans.total > 0 || (p.authorizations?.total ?? 0) > 0 || (p.denials?.total ?? 0) > 0 || (p.receipts?.total ?? 0) > 0;
}

// "Pendências" (spec §5): one bordered box per non-empty list, in the order failed notes, safety plans, authorizations, denials, receipts to issue.
export default function PendingBlocks({ pending }: { pending: DashboardPending }) {
  const { t } = useTranslation();
  if (!hasPending(pending)) return <p className={`${box} text-body-md text-onSurfaceVariant`}>{t("dashboard.pending.empty")}</p>;
  return (
    // Every non-empty block on one row while the width allows (min 16rem each).
    <div className="grid items-start gap-4 grid-cols-[repeat(auto-fit,minmax(16rem,1fr))]">
      <Block
        title={t("dashboard.pending.failedNotes")}
        list={pending.failedNotes}
        seeAll={
          <Link to="/note-editor" search={{ status: "failed" }}>
            {t("dashboard.pending.seeAll", { count: pending.failedNotes.total })}
          </Link>
        }
      >
        {(n) => (
          <li key={n.noteId}>
            <Link to="/notes/$noteId" params={{ noteId: n.noteId }} className={rowClass}>
              <span className="truncate">{n.patientName}</span>
              <span className={`${badge} bg-errorContainer text-onErrorContainer`}>
                {t("dashboard.pending.failedOn", { date: formatDate(zonedParts(new Date(n.createdAt), PRACTICE_ZONE).date) })}
              </span>
            </Link>
          </li>
        )}
      </Block>
      <Block title={t("dashboard.pending.safetyPlans")} list={pending.safetyPlans}>
        {(s) => (
          <li key={s.patientId}>
            <Link to="/patients/$patientId" params={{ patientId: s.patientId }} search={{ tab: "avaliacao" }} className={rowClass}>
              <span className="truncate">{s.patientName}</span>
              <span className={`${badge} bg-pastelPink text-onPastelPink`}>{t("dashboard.pending.reviewOn", { date: formatDate(s.reviewOn) })}</span>
            </Link>
          </li>
        )}
      </Block>
      <Block
        title={t("dashboard.pending.authorizations")}
        list={pending.authorizations}
        seeAll={
          <Link to="/convenios" search={{ tab: "autorizacoes" }}>
            {t("dashboard.pending.seeAll", { count: pending.authorizations?.total ?? 0 })}
          </Link>
        }
      >
        {(a) => (
          <li key={a.authorizationId}>
            <Link to="/convenios" search={{ tab: "autorizacoes" }} className={rowClass}>
              <span className="truncate">{a.patientName}</span>
              <span className="flex flex-wrap items-center gap-2">
                <span className={`${badge} ${a.status === "encerrada" ? "bg-errorContainer text-onErrorContainer" : "bg-pastelLavender text-onPastelLavender"}`}>
                  {t(`billing.authorizations.status.${a.status}`)}
                </span>
                <span className="text-label-md text-onSurfaceVariant">{t("dashboard.pending.validUntil", { date: formatDate(a.validUntil) })}</span>
              </span>
            </Link>
          </li>
        )}
      </Block>
      <Block
        title={t("dashboard.pending.denials")}
        list={pending.denials}
        seeAll={
          <Link to="/convenios" search={{ tab: "glosas" }}>
            {t("dashboard.pending.seeAll", { count: pending.denials?.total ?? 0 })}
          </Link>
        }
      >
        {(d) => (
          <li key={d.guideId}>
            <Link to="/convenios/$guideId" params={{ guideId: d.guideId }} className={rowClass}>
              <span className="truncate">{d.patientName}</span>
              <span className="flex flex-wrap items-center gap-2">
                <span className="text-label-md text-onSurfaceVariant">{formatDate(d.serviceDate)}</span>
                <span className={`${badge} bg-pastelBlue text-onPastelBlue`}>{formatBRL(Math.round(d.amount * 100))}</span>
              </span>
            </Link>
          </li>
        )}
      </Block>
      <Block
        title={t("dashboard.pending.receipts")}
        list={pending.receipts}
        seeAll={
          <Link to="/financeiro" search={{ situacao: "recibos" }}>
            {t("dashboard.pending.seeAll", { count: pending.receipts?.total ?? 0 })}
          </Link>
        }
      >
        {(r) => (
          <li key={r.appointmentId}>
            <Link to="/financeiro" search={{ situacao: "recibos" }} className={rowClass}>
              <span className="truncate">{r.patientName}</span>
              <span className="flex flex-wrap items-center gap-2">
                <span className="text-label-md text-onSurfaceVariant">{t("dashboard.pending.paidOn", { date: formatDate(r.paidOn) })}</span>
                {r.priceCents != null && <span className={`${badge} bg-pastelBlue text-onPastelBlue`}>{formatBRL(r.priceCents)}</span>}
              </span>
            </Link>
          </li>
        )}
      </Block>
    </div>
  );
}
