import { PRACTICE_ZONE, zonedParts } from "@/components/calendar/calendarTime";

const ROOM_BEFORE_MS = 15 * 60_000;
// The room stays open until 30 minutes after the end (RoomRules on the server).
const ROOM_AFTER_MS = 30 * 60_000;

// Every card and box of the Painel: a 1px border one shade darker than the page background (spec §5).
export const boxBorder = "border border-surfaceContainerHighest";

// The id of the Pendências section, the target of the "Pendências" counter.
export const PENDING_ANCHOR = "pendencias";

export type GreetingPeriod = "morning" | "afternoon" | "evening";

// 05:00-12:00 morning, 12:00-18:00 afternoon, otherwise evening, on the practice's clock.
export function greetingPeriod(now: Date): GreetingPeriod {
  const hour = Math.floor(zonedParts(now, PRACTICE_ZONE).minutes / 60);
  return hour >= 5 && hour < 12 ? "morning" : hour >= 12 && hour < 18 ? "afternoon" : "evening";
}

export function roomWindowOpen(now: Date, startsAt: string, endsAt: string): boolean {
  return now.getTime() >= Date.parse(startsAt) - ROOM_BEFORE_MS && now.getTime() <= Date.parse(endsAt) + ROOM_AFTER_MS;
}

// "quarta-feira, 16 de dezembro"
export function dateWrittenOut(now: Date): string {
  return new Intl.DateTimeFormat("pt-BR", { weekday: "long", day: "numeric", month: "long", timeZone: PRACTICE_ZONE }).format(now);
}

const relative = new Intl.RelativeTimeFormat("pt-BR", { numeric: "auto" });

// "há 5 minutos", "há 2 horas" on the same practice day, then "ontem", "há 3 dias"; justNow under a minute.
export function relativeTime(at: string, now: Date, justNow: string): string {
  const instant = new Date(at);
  const minutes = Math.floor((now.getTime() - instant.getTime()) / 60_000);
  if (minutes < 1) return justNow;
  const day = zonedParts(instant, PRACTICE_ZONE).date;
  const today = zonedParts(now, PRACTICE_ZONE).date;
  if (day === today) return minutes < 60 ? relative.format(-minutes, "minute") : relative.format(-Math.floor(minutes / 60), "hour");
  const days = Math.round((Date.parse(today) - Date.parse(day)) / 86_400_000);
  return relative.format(-days, "day");
}
