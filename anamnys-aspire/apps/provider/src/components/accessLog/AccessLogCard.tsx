import { useState } from "react";
import { Link } from "@tanstack/react-router";
import { keepPreviousData, useInfiniteQuery } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { Eye, Loader2 } from "lucide-react";
import { accessLogApi, accessLogKey, type AccessLogItem } from "@anamnys/shared/api/accessLog";
import { accessLogLine, accessLogTarget, whenText } from "@anamnys/shared/lib/accessLogFormat";
import DetailCard from "@/components/patients/detail/DetailCard";
import { inputClass } from "@/components/patients/FormField";
import { todayIso } from "@/components/patients/format";

// The server's default period (AccessLogQueries.DefaultPeriodDays).
const DEFAULT_DAYS = 90;

function minusDays(day: string, days: number): string {
  const [y, m, d] = day.split("-").map(Number);
  return new Date(Date.UTC(y, m - 1, d - days)).toISOString().slice(0, 10);
}

// Patient record tab "Acessos" (design/specs/2026-12-06-phi-read-logging-design.md §7): who read this patient's data, in
// 15-minute windows, and every appointment change, newest first, 50 per page. Ids and times only, never content.
export default function AccessLogCard({ patientId }: { patientId: string }) {
  const { t } = useTranslation();
  const today = todayIso();
  const [from, setFrom] = useState(() => minusDays(today, DEFAULT_DAYS));
  const [to, setTo] = useState(today);
  const validRange = from !== "" && to !== "" && from <= to;

  const query = useInfiniteQuery({
    queryKey: accessLogKey(patientId, from, to),
    queryFn: ({ pageParam }) => accessLogApi.forPatient(patientId, from, to, pageParam),
    initialPageParam: 1,
    placeholderData: keepPreviousData,
    getNextPageParam: (last) => (last.hasMore ? last.page + 1 : undefined),
    enabled: validRange,
  });
  const items = query.data?.pages.flatMap((p) => p.items) ?? [];
  const now = new Date();

  return (
    <DetailCard
      title={t("accessLog.title")}
      icon={<Eye size={20} />}
      action={
        <div role="group" aria-label={t("accessLog.periodLabel")} className="flex flex-wrap items-center gap-2">
          <label className="flex items-center gap-2 text-label-md text-onSurfaceVariant">
            {t("accessLog.from")}
            <input type="date" className={inputClass} value={from} max={to || today} onChange={(e) => setFrom(e.target.value)} />
          </label>
          <label className="flex items-center gap-2 text-label-md text-onSurfaceVariant">
            {t("accessLog.to")}
            <input type="date" className={inputClass} value={to} min={from} max={today} onChange={(e) => setTo(e.target.value)} />
          </label>
        </div>
      }
    >
      <div className="flex flex-col gap-4">
        <p className="text-body-md text-onSurfaceVariant">{t("accessLog.subtitle")}</p>
        {!validRange ? (
          <p className="text-body-md text-error">{t("accessLog.invalidRange")}</p>
        ) : query.isLoading ? (
          <div className="flex justify-center py-8">
            <Loader2 className="animate-spin text-primary" size={28} />
          </div>
        ) : query.isError ? (
          <p className="text-body-md text-error">{t("accessLog.loadFailed")}</p>
        ) : items.length === 0 ? (
          <p className="text-body-md text-onSurfaceVariant">{t("accessLog.empty")}</p>
        ) : (
          <ul className="flex flex-col divide-y divide-outlineVariant">
            {items.map((item, i) => (
              <AccessLogRow key={`${item.kind}-${item.lastAt}-${i}`} item={item} now={now} />
            ))}
          </ul>
        )}
        {/* While a new period loads, the rows shown are the old period's (placeholder): no "load more" for them. */}
        {validRange && query.hasNextPage && !query.isPlaceholderData && (
          <button
            type="button"
            disabled={query.isFetchingNextPage}
            onClick={() => void query.fetchNextPage()}
            className="self-center px-4 py-2 rounded-radii-lg border border-outlineVariant text-label-lg text-onSurface hover:bg-pastelLavender disabled:opacity-60"
          >
            {t("accessLog.loadMore")}
          </button>
        )}
      </div>
    </DetailCard>
  );
}

function AccessLogRow({ item, now }: { item: AccessLogItem; now: Date }) {
  const line = accessLogLine(item, now);
  const target = accessLogTarget(item);
  const linkClass = "text-primary hover:underline";
  return (
    <li className="flex flex-wrap items-baseline justify-between gap-x-4 gap-y-1 py-2 text-body-md text-onSurface">
      {target?.kind === "note" ? (
        <Link to="/notes/$noteId" params={{ noteId: target.id }} className={linkClass}>{line}</Link>
      ) : target?.kind === "document" ? (
        <Link to="/documents/$documentId" params={{ documentId: target.id }} className={linkClass}>{line}</Link>
      ) : (
        <span>{line}</span>
      )}
      {/* A read carries its own day and time in the sentence; a change shows when it happened. */}
      {item.kind === "appointment" && <span className="text-label-md text-onSurfaceVariant">{whenText(item.lastAt, now)}</span>}
    </li>
  );
}
