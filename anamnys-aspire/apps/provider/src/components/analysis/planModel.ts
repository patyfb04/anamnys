import type { PlanAdherenceObjective } from "@anamnys/shared/lib/types";

// dd/mm/aaaa from an ISO day (no time zone shift).
export function formatShortDate(iso: string): string {
  const [y, m, d] = iso.slice(0, 10).split("-");
  return `${d}/${m}/${y}`;
}

// dd/mm/aaaa of an instant in the browser's time zone.
export function formatInstant(iso: string): string {
  return new Date(iso).toLocaleDateString("pt-BR");
}

// Local calendar days from an instant until today (never negative).
export function daysBetweenNow(iso: string): number {
  const day = (d: Date) => Date.UTC(d.getFullYear(), d.getMonth(), d.getDate());
  return Math.max(0, Math.round((day(new Date()) - day(new Date(iso))) / 86_400_000));
}

// The F-14 line of one objective: creation, last mention and sessions since.
export function objectiveLine(o: PlanAdherenceObjective, t: (key: string, options?: Record<string, unknown>) => string): string {
  const created = formatInstant(o.createdAt);
  if (!o.term || o.sessionsSince === null || o.daysSince === null) return t("planAdherence.objectiveNoTerm", { created });
  const since =
    o.sessionsSince === 0 && o.lastOn
      ? t("planAdherence.sinceLatest")
      : o.sessionsSince === 0
        ? t("planAdherence.sinceNone")
        : t("planAdherence.since", { count: o.sessionsSince, days: t("planAdherence.daysCount", { count: o.daysSince }) });
  return o.lastOn
    ? t("planAdherence.objectiveRecorded", { created, last: formatShortDate(o.lastOn), since })
    : t("planAdherence.objectiveNever", { created, since });
}
