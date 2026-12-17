import { useEffect, useState, type ReactNode } from "react";
import { createFileRoute, Link, useNavigate } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { CalendarPlus, Mic, UserPlus } from "lucide-react";
import { useDashboard } from "@anamnys/shared/api/dashboard";
import { useAuthStore } from "@anamnys/shared/lib/store/authStore";
import { PRACTICE_ZONE, zonedParts } from "@/components/calendar/calendarTime";
import AppointmentFormModal from "@/components/calendar/AppointmentFormModal";
import PatientFormModal from "@/components/patients/PatientFormModal";
import CounterCards from "@/components/dashboard/CounterCards";
import TodaySchedule from "@/components/dashboard/TodaySchedule";
import RecentActivity from "@/components/dashboard/RecentActivity";
import PendingBlocks from "@/components/dashboard/PendingBlocks";
import { boxBorder, dateWrittenOut, greetingPeriod, PENDING_ANCHOR } from "@/components/dashboard/dashboardUi";

export const Route = createFileRoute("/_app/dashboard")({
  component: DashboardPage,
});

const actionCard = "group flex items-center gap-4 rounded-radii-lg p-4 text-left shadow-sm transition-colors";
const actionCircle = "flex h-11 w-11 shrink-0 items-center justify-center rounded-full transition-transform group-hover:scale-110";

function ActionBody({ icon, circle, title, description, light }: { icon: ReactNode; circle: string; title: string; description: string; light: boolean }) {
  return (
    <>
      <span className={`${actionCircle} ${circle}`}>{icon}</span>
      <span className="min-w-0">
        <span className={`block text-headline-sm ${light ? "text-onSurface" : ""}`}>{title}</span>
        <span className={`block truncate text-body-md ${light ? "text-onSurfaceVariant" : "text-onPrimary/80"}`}>{description}</span>
      </span>
    </>
  );
}

function SectionTitle({ children, aside }: { children: ReactNode; aside?: ReactNode }) {
  return (
    <div className="mb-3 flex items-center justify-between gap-3">
      <h2 className="text-headline-sm text-onSurface">{children}</h2>
      {aside}
    </div>
  );
}

// The provider's home (design/specs/2026-12-16-provider-dashboard-design.md §5): greeting, four counters, three actions, today's
// schedule beside the recent activity, then the pending lists.
function DashboardPage() {
  const { t } = useTranslation();
  const { user } = useAuthStore();
  const query = useDashboard();
  const [scheduling, setScheduling] = useState(false);
  const [creating, setCreating] = useState(false);
  const navigate = useNavigate();
  // Ticks so the greeting, the day, the relative times and the "Entrar na sala" window follow the clock.
  const [now, setNow] = useState(() => new Date());
  useEffect(() => {
    const id = setInterval(() => setNow(new Date()), 30_000);
    return () => clearInterval(id);
  }, []);
  const today = zonedParts(now, PRACTICE_ZONE).date;
  const data = query.data;

  return (
    <div className="flex flex-col gap-8 p-4 md:p-8">
      <div>
        <h1 className="text-headline-lg text-onSurface">
          {t(`dashboard.greetingBy.${greetingPeriod(now)}`, { name: user?.name ?? "" })}
        </h1>
        <p className="mt-1 text-body-lg text-onSurfaceVariant">{dateWrittenOut(now)}</p>
      </div>

      {query.isError && <p role="alert" className="text-body-md text-error">{t("dashboard.loadFailed")}</p>}
      {query.isPending && <p className="text-body-md text-onSurfaceVariant">{t("dashboard.loading")}</p>}

      {data && <CounterCards counts={data.counts} />}

      <div className="grid gap-4 md:grid-cols-3">
        <Link to="/live-session" className={`${actionCard} bg-gradient-to-br from-primary to-primaryContainer text-onPrimary hover:opacity-90`}>
          <ActionBody
            icon={<Mic size={20} aria-hidden />}
            circle="bg-onPrimary/20 text-onPrimary"
            title={t("dashboard.actions.liveSession")}
            description={t("dashboard.actions.liveSessionHint")}
            light={false}
          />
        </Link>
        <button type="button" className={`${actionCard} ${boxBorder} bg-surfaceContainerLow hover:bg-surfaceContainer`} onClick={() => setScheduling(true)}>
          <ActionBody
            icon={<CalendarPlus size={20} aria-hidden />}
            circle="bg-primaryFixed text-primary"
            title={t("dashboard.actions.newAppointment")}
            description={t("dashboard.actions.newAppointmentHint")}
            light
          />
        </button>
        <button type="button" className={`${actionCard} ${boxBorder} bg-surfaceContainer hover:bg-surfaceContainerHigh`} onClick={() => setCreating(true)}>
          <ActionBody
            icon={<UserPlus size={20} aria-hidden />}
            circle="bg-surfaceContainerHighest text-primary"
            title={t("dashboard.actions.newPatient")}
            description={t("dashboard.actions.newPatientHint")}
            light
          />
        </button>
      </div>

      {data && (
        <>
          <div className="grid gap-8 lg:grid-cols-3">
            {/* Both columns stretch to the taller one; each box fills its column. */}
            <section className="flex flex-col lg:col-span-2">
              <SectionTitle
                aside={
                  <Link to="/calendar" search={{ view: "day", date: today }} className="text-label-lg text-primary hover:underline">
                    {t("dashboard.today.seeCalendar")}
                  </Link>
                }
              >
                {t("dashboard.today.title")}
              </SectionTitle>
              <div className="flex-1 [&>*]:h-full">
                <TodaySchedule items={data.today} today={today} now={now} />
              </div>
            </section>
            <section className="flex flex-col">
              <SectionTitle>{t("dashboard.activity.title")}</SectionTitle>
              <div className="flex-1 [&>*]:h-full">
                <RecentActivity items={data.recentActivity} now={now} />
              </div>
            </section>
          </div>
          <section id={PENDING_ANCHOR} className="scroll-mt-4">
            <SectionTitle>{t("dashboard.pending.title")}</SectionTitle>
            <PendingBlocks pending={data.pending} />
          </section>
        </>
      )}

      {scheduling && (
        <AppointmentFormModal mode={{ kind: "create", date: today, minutes: 9 * 60 }} onClose={() => setScheduling(false)} />
      )}
      {creating && (
        <PatientFormModal
          mode={{ kind: "create" }}
          onClose={() => setCreating(false)}
          onSaved={(patientId, inviteError) => {
            setCreating(false);
            navigate({ to: "/patients/$patientId", params: { patientId }, state: { inviteError } });
          }}
        />
      )}
    </div>
  );
}
