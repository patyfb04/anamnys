import { useMemo, useState } from "react";
import { createFileRoute, Link } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { Download } from "lucide-react";
import type { GuideStatus } from "@anamnys/shared/api/billing";
import { financeApi, useFinanceMonth, useFinanceSettled } from "@anamnys/shared/api/finance";
import { formatBRL } from "@anamnys/shared/lib/money";
import { formatDate } from "@/components/calendar/calendarTime";
import { guideStatusLabel } from "@/components/billing/denialUi";
import MonthPicker from "@/components/finance/MonthPicker";
import PendingList from "@/components/finance/PendingList";
import { currentMonth, monthLabel, sessionDateTime, sessionMonth } from "@/components/finance/financeUi";
import { inputClass } from "@/components/patients/FormField";

export const Route = createFileRoute("/_app/financeiro")({ component: FinanceiroPage });

type Kind = "" | "pending" | "convenio" | "paid" | "exempt";

const card = "bg-surfaceContainerLowest border border-outlineVariant rounded-radii-xl p-5 shadow-sm";

// Finance is in every plan: no feature gate (design/specs/2026-12-15-session-finance-design.md §3).
function FinanceiroPage() {
  const { t, i18n } = useTranslation();
  const [month, setMonth] = useState(currentMonth);
  const query = useFinanceMonth(month);
  const data = query.data;
  // List filters, applied here to the open items the server already sent (every month).
  const [patientFilter, setPatientFilter] = useState("");
  const [kindFilter, setKindFilter] = useState<Kind>("");
  const [monthFilter, setMonthFilter] = useState("");

  const settledStatus = kindFilter === "paid" || kindFilter === "exempt" ? kindFilter : null;
  const settledQuery = useFinanceSettled(month, settledStatus ?? "paid", settledStatus !== null);
  const settled = settledStatus && settledQuery.data?.status === settledStatus ? settledQuery.data : undefined;

  const options = useMemo(() => {
    const patients = new Map<string, string>();
    const months = new Set<string>();
    data?.pending.forEach((p) => {
      patients.set(p.patientId, p.patientName);
      p.sessions.forEach((s) => months.add(sessionMonth(s.startsAt)));
    });
    data?.convenioOpen.forEach((c) => {
      patients.set(c.patientId, c.patientName);
      months.add(sessionMonth(c.startsAt));
    });
    settled?.sessions.forEach((x) => patients.set(x.patientId, x.patientName));
    return {
      patients: [...patients].sort((a, b) => a[1].localeCompare(b[1], "pt-BR")),
      months: [...months].sort().reverse(),
    };
  }, [data, settled]);

  const pending = useMemo(
    () =>
      (data?.pending ?? [])
        .filter((p) => !patientFilter || p.patientId === patientFilter)
        .map((p) => {
          const sessions = p.sessions.filter((s) => !monthFilter || sessionMonth(s.startsAt) === monthFilter);
          return { ...p, sessions, totalCents: sessions.reduce((sum, s) => sum + (s.priceCents ?? 0), 0) };
        })
        .filter((p) => p.sessions.length > 0),
    [data, patientFilter, monthFilter],
  );
  const pendingCents = pending.reduce((sum, p) => sum + p.totalCents, 0);
  const convenioOpen = (data?.convenioOpen ?? []).filter(
    (c) => (!patientFilter || c.patientId === patientFilter) && (!monthFilter || sessionMonth(c.startsAt) === monthFilter),
  );
  const settledSessions = (settled?.sessions ?? []).filter((x) => !patientFilter || x.patientId === patientFilter);
  const settledCents = settledSessions.reduce((sum, x) => sum + (x.priceCents ?? 0), 0);
  const filtered = patientFilter !== "" || monthFilter !== "";

  return (
    <div className="p-4 md:p-8 flex flex-col gap-6">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <h1 className="text-headline-sm text-onSurface">{t("finance.title")}</h1>
          <p className="text-body-md text-onSurfaceVariant">{t("finance.subtitle")}</p>
        </div>
        <a
            href={financeApi.exportUrl(month)}
            download
            className="inline-flex items-center gap-2 px-4 py-2 rounded-radii-md border border-outlineVariant text-label-lg text-onSurface hover:bg-pastelLavender"
          >
            <Download size={16} aria-hidden />
            {t("finance.export", { month: monthLabel(month, i18n.language) })}
          </a>
      </div>

      {query.isError && <p role="alert" className="text-body-md text-error">{t("finance.loadFailed")}</p>}
      {query.isPending && <p className="text-body-md text-onSurfaceVariant">{t("finance.loading")}</p>}

      {data && (
        <>
          <div className="flex flex-wrap items-center gap-2">
            <span className="text-label-lg text-onSurfaceVariant">{t("finance.totalsOf")}</span>
            <MonthPicker value={month} onChange={setMonth} />
          </div>
          <div className="grid gap-4 md:grid-cols-3">
            <div className={card}>
              <p className="text-label-md text-onSurfaceVariant">{t("finance.totals.received")}</p>
              <p className="text-headline-sm text-onSurface">{formatBRL(data.totals.receivedCents)}</p>
            </div>
            <div className={card}>
              <p className="text-label-md text-onSurfaceVariant">{t("finance.totals.pending")}</p>
              <p className="text-headline-sm text-onSurface">{formatBRL(data.totals.pendingCents)}</p>
            </div>
            <div className={card}>
              <p className="text-label-md text-onSurfaceVariant">{t("finance.totals.convenioOpen")}</p>
              <p className="text-headline-sm text-onSurface">{formatBRL(data.totals.convenioOpenCents)}</p>
              <p className="text-label-md text-onSurfaceVariant">{t("finance.totals.sessions", { count: data.totals.convenioOpenCount })}</p>
            </div>
          </div>

          <div className="flex flex-wrap items-end gap-3">
            <label className="flex flex-col gap-1 text-label-md text-onSurfaceVariant">
              {t("finance.filters.patient")}
              <select className={`${inputClass} w-56`} value={patientFilter} onChange={(e) => setPatientFilter(e.target.value)}>
                <option value="">{t("finance.filters.allPatients")}</option>
                {options.patients.map(([id, name]) => (
                  <option key={id} value={id}>{name}</option>
                ))}
              </select>
            </label>
            <label className="flex flex-col gap-1 text-label-md text-onSurfaceVariant">
              {t("finance.filters.kind")}
              <select
                className={`${inputClass} w-56`}
                value={kindFilter}
                onChange={(e) => setKindFilter(e.target.value as Kind)}
              >
                <option value="">{t("finance.filters.allKinds")}</option>
                <option value="pending">{t("finance.filters.pending")}</option>
                <option value="convenio">{t("finance.filters.convenio")}</option>
                <option value="paid">{t("finance.filters.paid")}</option>
                <option value="exempt">{t("finance.filters.exempt")}</option>
              </select>
            </label>
            {settledStatus === null && (
            <label className="flex flex-col gap-1 text-label-md text-onSurfaceVariant">
              {t("finance.filters.month")}
              <select className={`${inputClass} w-56`} value={monthFilter} onChange={(e) => setMonthFilter(e.target.value)}>
                <option value="">{t("finance.filters.allMonths")}</option>
                {options.months.map((m) => (
                  <option key={m} value={m}>{monthLabel(m, i18n.language)}</option>
                ))}
              </select>
            </label>
            )}
          </div>

          {settledStatus !== null && (
            <section className={`${card} flex flex-col gap-4`}>
              <h2 className="text-title-md text-onSurface">
                {t(`finance.settled.${settledStatus}Title`, { month: monthLabel(month, i18n.language), value: formatBRL(settledCents) })}
              </h2>
              {settledQuery.isError && <p role="alert" className="text-body-md text-error">{t("finance.loadFailed")}</p>}
              {settledQuery.isPending || (settledQuery.isPlaceholderData && !settled) ? (
                <p className="text-body-md text-onSurfaceVariant">{t("finance.loading")}</p>
              ) : settledSessions.length === 0 ? (
                <p className="text-body-md text-onSurfaceVariant">{t(`finance.settled.${settledStatus}Empty`)}</p>
              ) : (
                <ul className="flex flex-col divide-y divide-outlineVariant">
                  {settledSessions.map((x) => (
                    <li key={x.appointmentId} className="flex flex-wrap items-center justify-between gap-3 py-2 text-body-md text-onSurface">
                      <span>
                        {sessionDateTime(x.startsAt)} · {x.patientName}
                      </span>
                      <span className="flex flex-wrap items-center gap-3">
                        {x.paidOn && (
                          <span className="text-onSurfaceVariant">
                            {x.paymentMethod
                              ? t("finance.block.paidOn", { date: formatDate(x.paidOn), method: t(`finance.method.${x.paymentMethod}`) })
                              : t("finance.block.paidOnly", { date: formatDate(x.paidOn) })}
                          </span>
                        )}
                        <span>{x.priceCents == null ? "—" : formatBRL(x.priceCents)}</span>
                      </span>
                    </li>
                  ))}
                </ul>
              )}
            </section>
          )}

          {kindFilter !== "convenio" && settledStatus === null && (
          <section className={`${card} flex flex-col gap-4`}>
            <h2 className="text-title-md text-onSurface">
              {filtered
                ? t("finance.pending.titleFiltered", { value: formatBRL(pendingCents) })
                : t("finance.pending.title", { value: formatBRL(data.totals.pendingAllCents) })}
            </h2>
            <PendingList pending={pending} stale={query.isPlaceholderData} emptyText={t("finance.pending.empty")} />
          </section>
          )}

          {kindFilter !== "pending" && settledStatus === null && (
          <section className={`${card} flex flex-col gap-4`}>
            <h2 className="text-title-md text-onSurface">{t("finance.convenio.title")}</h2>
            {convenioOpen.length === 0 ? (
              <p className="text-body-md text-onSurfaceVariant">{t("finance.convenio.empty")}</p>
            ) : (
              <ul className="flex flex-col divide-y divide-outlineVariant">
                {convenioOpen.map((c) => (
                  <li key={c.appointmentId} className="flex flex-wrap items-center justify-between gap-3 py-2 text-body-md text-onSurface">
                    <span>
                      {sessionDateTime(c.startsAt)} · {c.patientName}
                    </span>
                    <span className="flex flex-wrap items-center gap-3">
                      <span className="text-onSurfaceVariant">
                        {c.guideStatus ? guideStatusLabel(t, c.guideStatus as GuideStatus, 0) : t("finance.convenio.noGuide")}
                      </span>
                      <span>{c.valueCents == null ? "—" : formatBRL(c.valueCents)}</span>
                      {c.guideId ? (
                        <Link to="/convenios/$guideId" params={{ guideId: c.guideId }} className="text-label-lg text-primary">
                          {t("finance.convenio.openGuide")}
                        </Link>
                      ) : null}
                    </span>
                  </li>
                ))}
              </ul>
            )}
          </section>
          )}
        </>
      )}
    </div>
  );
}
