import { Link } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { Check, ChevronRight, User, Video } from "lucide-react";
import type { DashboardAppointment } from "@anamnys/shared/api/dashboard";
import { PRACTICE_ZONE, formatTime } from "@/components/calendar/calendarTime";
import { boxBorder, roomWindowOpen } from "./dashboardUi";

interface Props {
  items: DashboardAppointment[];
  today: string;
  now: Date;
}

// Badge colours per status (the list never holds cancelled sessions).
const BADGE: Record<string, string> = {
  scheduled: "bg-primaryFixed text-onPrimaryFixedVariant",
  confirmed: "bg-secondaryContainer text-onSecondaryContainer",
  attended: "bg-surfaceVariant text-onSurfaceVariant",
  no_show: "bg-errorContainer text-onErrorContainer",
};

const box = `${boxBorder} overflow-hidden rounded-radii-lg bg-surfaceContainerLowest shadow-sm`;
const circle = "flex h-8 w-8 shrink-0 items-center justify-center rounded-full border border-outlineVariant text-onSurfaceVariant";

// "Agenda de hoje" (spec §5): time column, patient name, coloured status badge; attended and no-show rows are muted with a ✓.
// The whole row links to the day view (stretched link); "Entrar na sala" sits above it.
export default function TodaySchedule({ items, today, now }: Props) {
  const { t } = useTranslation();
  if (items.length === 0) {
    return <p className={`${box} p-4 text-body-md text-onSurfaceVariant`}>{t("dashboard.today.empty")}</p>;
  }
  return (
    <ul className={`${box} divide-y divide-surfaceContainerHighest`}>
      {items.map((a) => {
        const done = a.status === "attended" || a.status === "no_show";
        const ModalityIcon = a.modality === "online" ? Video : User;
        const enter = a.ownRoom && (a.status === "scheduled" || a.status === "confirmed") && roomWindowOpen(now, a.startsAt, a.endsAt);
        return (
          <li
            key={a.appointmentId}
            className={`relative flex items-center gap-4 p-4 transition-colors ${
              done ? "bg-surfaceContainerLow opacity-70" : "hover:bg-surfaceContainerLow"
            }`}
          >
            <div className="w-16 shrink-0 text-center">
              <p className={`text-label-lg ${done ? "text-onSurfaceVariant" : "text-onSurface"}`}>
                {formatTime(new Date(a.startsAt), PRACTICE_ZONE)}
              </p>
              <p className="text-label-md text-onSurfaceVariant">{formatTime(new Date(a.endsAt), PRACTICE_ZONE)}</p>
            </div>
            <div className="min-w-0 flex-1">
              <Link
                to="/calendar"
                search={{ view: "day", date: today }}
                className={`block truncate text-body-lg font-semibold after:absolute after:inset-0 ${done ? "text-onSurfaceVariant" : "text-onSurface"}`}
              >
                {a.patientName}
              </Link>
              <div className="mt-1 flex flex-wrap items-center gap-2">
                <span className={`rounded-full px-2 py-0.5 text-label-md ${BADGE[a.status] ?? BADGE.attended}`}>
                  {t(`calendar.status.${a.status}`)}
                </span>
                <span className="inline-flex items-center gap-1 text-label-md text-onSurfaceVariant">
                  <ModalityIcon size={12} aria-hidden />
                  {t(`calendar.modality.${a.modality}`)}
                </span>
              </div>
            </div>
            {enter && (
              <Link
                to="/live-session"
                search={{ patientId: a.patientId, appointmentId: a.appointmentId, method: "room" }}
                className="relative z-10 inline-flex items-center rounded-radii-lg bg-primary px-3 py-1.5 text-label-lg text-onPrimary hover:opacity-90"
              >
                {t("ownRoom.provider.enterRoom")}
              </Link>
            )}
            <span className={circle} aria-hidden>
              {done ? <Check size={14} /> : <ChevronRight size={14} />}
            </span>
          </li>
        );
      })}
    </ul>
  );
}
