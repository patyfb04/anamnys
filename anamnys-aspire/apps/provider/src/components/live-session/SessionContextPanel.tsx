import { useState } from "react";
import { Link } from "@tanstack/react-router";
import { useQuery } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { ChevronDown, NotebookText } from "lucide-react";
import { planAdherenceApi } from "@anamnys/shared/api/analysis";
import { notesApi } from "@anamnys/shared/api/notes";
import { patientsApi } from "@anamnys/shared/api/patients";
import { formatInstant, objectiveLine } from "@/components/analysis/planModel";

const STORAGE_KEY = "anamnys.liveSession.contextPanel";

function readCollapsed(): boolean {
  try {
    return localStorage.getItem(STORAGE_KEY) === "collapsed";
  } catch {
    return false;
  }
}

const linkClass = "text-label-md text-primary hover:underline";

// "Contexto da sessão": read-only pre-session context (open follow-ups, plan objectives, previous note). Every link opens
// in a new tab so a call in progress is never left.
export default function SessionContextPanel({ patientId }: { patientId: string }) {
  const { t } = useTranslation();
  const [collapsed, setCollapsed] = useState(readCollapsed);
  const patient = useQuery({ queryKey: ["patient", patientId], queryFn: () => patientsApi.get(patientId) });
  const archived = !!patient.data?.archivedAt;
  const enabled = !collapsed && !archived;
  const adherence = useQuery({
    queryKey: ["plan-adherence", patientId],
    queryFn: () => planAdherenceApi.get(patientId),
    enabled,
  });
  const lastSigned = useQuery({
    queryKey: ["notes", "last-signed", patientId],
    queryFn: async () => (await notesApi.search({ status: "signed", patientId, page: 1, pageSize: 1 })).items[0] ?? null,
    enabled,
  });

  if (archived) return null;

  const toggle = () => {
    const next = !collapsed;
    setCollapsed(next);
    try {
      localStorage.setItem(STORAGE_KEY, next ? "collapsed" : "open");
    } catch {
      // Not remembered; the panel still works.
    }
  };

  const open = (adherence.data?.followUps ?? []).filter((f) => !f.resolvedAt);
  const objectives = adherence.data?.objectives ?? [];
  const panelId = "session-context-panel";

  return (
    <section aria-labelledby="session-context-title" className="rounded-radii-lg border border-outlineVariant bg-surfaceContainerLowest">
      <h2 id="session-context-title" className="text-title-md text-onSurface">
        <button
          type="button"
          onClick={toggle}
          aria-expanded={!collapsed}
          aria-controls={panelId}
          className="flex w-full items-center gap-2 px-4 py-3 text-left"
        >
          <NotebookText size={20} aria-hidden />
          <span className="flex-1">{t("liveSession.context.title")}</span>
          <ChevronDown size={18} aria-hidden className={`transition-transform ${collapsed ? "" : "rotate-180"}`} />
        </button>
      </h2>
      {!collapsed && (
        <div id={panelId} className="flex flex-col gap-5 px-4 pb-4">
          {adherence.isError && <p className="text-body-md text-error">{t("liveSession.context.loadFailed")}</p>}

          <section aria-labelledby="session-context-followups" className="flex flex-col gap-1">
            <h3 id="session-context-followups" className="text-title-sm text-onSurface">
              {t("liveSession.context.followUps")}
            </h3>
            {adherence.isSuccess &&
              (open.length === 0 ? (
                <p className="text-body-md text-onSurfaceVariant">{t("planAdherence.noFollowUps")}</p>
              ) : (
                <ul className="flex flex-col divide-y divide-outlineVariant">
                  {open.map((f) => (
                    <li key={f.id} className="flex flex-col gap-0.5 py-2">
                      <span className="break-words text-body-md text-onSurface">{f.description}</span>
                      <span className="text-body-sm text-onSurfaceVariant">
                        {t("planAdherence.markedLine", {
                          date: formatInstant(f.createdAt),
                          since: t("planAdherence.followSince", { count: f.sessionsSince }),
                        })}
                      </span>
                      {f.noteId && f.excerpt && (
                        <Link
                          to="/notes/$noteId"
                          params={{ noteId: f.noteId }}
                          search={{ excerpt: f.excerpt.excerptId }}
                          target="_blank"
                          rel="noopener"
                          className={`self-start ${linkClass}`}
                        >
                          {t("planAdherence.viewPassage")}
                        </Link>
                      )}
                    </li>
                  ))}
                </ul>
              ))}
          </section>

          <section aria-labelledby="session-context-plan" className="flex flex-col gap-1">
            <h3 id="session-context-plan" className="text-title-sm text-onSurface">
              {t("planAdherence.title")}
            </h3>
            {adherence.isSuccess &&
              (objectives.length === 0 ? (
                <p className="text-body-md text-onSurfaceVariant">{t("planAdherence.noObjectives")}</p>
              ) : (
                <ul className="flex flex-col divide-y divide-outlineVariant">
                  {objectives.map((o) => (
                    <li key={o.objectiveId} className="flex flex-col gap-0.5 py-2">
                      <span className="break-words text-body-md text-onSurface">{o.description}</span>
                      {o.term && <span className="text-label-md text-outline">{t("planAdherence.linkedTerm", { label: o.term.label })}</span>}
                      <span className="text-body-sm text-onSurfaceVariant">{objectiveLine(o, t)}</span>
                    </li>
                  ))}
                </ul>
              ))}
          </section>

          <section aria-labelledby="session-context-previous" className="flex flex-col gap-1">
            <h3 id="session-context-previous" className="text-title-sm text-onSurface">
              {t("liveSession.context.previousNote")}
            </h3>
            {lastSigned.isError ? (
              <p className="text-body-md text-error">{t("liveSession.context.loadFailed")}</p>
            ) : lastSigned.isSuccess ? (
              lastSigned.data ? (
                <Link
                  to="/notes/$noteId"
                  params={{ noteId: lastSigned.data.id }}
                  target="_blank"
                  rel="noopener"
                  className={`self-start ${linkClass}`}
                >
                  {t("liveSession.context.openPrevious", {
                    date: formatInstant(lastSigned.data.signedAt ?? lastSigned.data.createdAt),
                  })}
                </Link>
              ) : (
                <p className="text-body-md text-onSurfaceVariant">{t("liveSession.context.noPreviousNote")}</p>
              )
            ) : null}
          </section>
        </div>
      )}
    </section>
  );
}
