import type { TFunction } from "i18next";
import { ApiError } from "@anamnys/shared/api/client";
import type { Appointment } from "@anamnys/shared/lib/types";
import { PRACTICE_ZONE, formatDate, formatTime, todayIn, zonedParts } from "@/components/calendar/calendarTime";

// A billable session (design/specs/2026-12-15-session-finance-design.md §2): attended, or a no-show the provider charged.
// The finance columns outlive leaving that state, so billingType alone does not say it.
export function isBillableSession(a: Appointment): boolean {
  return a.billingType != null && (a.status === "attended" || (a.status === "no_show" && a.chargeNoShow === true));
}

// 409 archived / not_billable and the bulk and price 400s are translated here; any other 400 shows the first field message
// (the server writes those in Portuguese); else a generic line.
export function financeErrorMessage(t: TFunction, e: unknown, badIds: "badSessions" | "badReceipts" = "badSessions"): string {
  if (e instanceof ApiError) {
    if (e.code === "archived" || e.code === "not_billable") return t(`finance.errors.${e.code}`);
    if (e.status === 400 && e.errors?.appointmentIds) return t(`finance.errors.${badIds}`);
    if (e.status === 400 && e.errors?.priceCents?.[0] === t("finance.block.needsValue")) return t("finance.block.needsValue");
    if (e.status === 400 && (e.errors?.priceCents || e.errors?.sessionPriceCents)) return t("finance.errors.invalidValue");
    if (e.status === 400 && e.errors) {
      const first = Object.values(e.errors)[0]?.[0];
      if (first) return first;
    }
  }
  return t("finance.errors.generic");
}

// "10/12/2026 14:00" in the practice zone.
export function sessionDateTime(startsAt: string): string {
  const d = new Date(startsAt);
  return `${formatDate(zonedParts(d, PRACTICE_ZONE).date)} ${formatTime(d, PRACTICE_ZONE)}`;
}

export const primaryBtn = "px-3 py-2 rounded-radii-lg bg-primary text-label-lg text-onPrimary hover:opacity-90 disabled:opacity-60";
export const secondaryBtn =
  "px-3 py-2 rounded-radii-lg border border-outlineVariant text-label-lg text-onSurface hover:bg-pastelLavender disabled:opacity-60";

// "YYYY-MM" of today in the practice zone.
export const currentMonth = () => todayIn(PRACTICE_ZONE).slice(0, 7);

// "YYYY-MM" of a session, in the practice zone.
export const sessionMonth = (startsAt: string) => zonedParts(new Date(startsAt), PRACTICE_ZONE).date.slice(0, 7);

// "dezembro de 2026" for a "YYYY-MM".
export function monthLabel(month: string, locale: string): string {
  const [y, m] = month.split("-").map(Number);
  return new Date(Date.UTC(y, m - 1, 15)).toLocaleDateString(locale, { month: "long", year: "numeric", timeZone: "UTC" });
}

// Saves a fetched file through a temporary blob URL.
export function downloadBlob(blob: Blob, fileName: string): void {
  const url = URL.createObjectURL(blob);
  const link = document.createElement("a");
  link.href = url;
  link.download = fileName;
  document.body.appendChild(link);
  link.click();
  link.remove();
  URL.revokeObjectURL(url);
}
