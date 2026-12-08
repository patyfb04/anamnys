import { useTranslation } from "react-i18next";
import { Link } from "@tanstack/react-router";
import { ArrowDown, ArrowUp, AudioLines, Equal } from "lucide-react";
import type { CaseSpeechMarker } from "@anamnys/shared/lib/types";
import { formatBaseline, formatMarker, type SpeechDirection } from "@anamnys/shared/lib/speechFormat";
import DetailCard from "@/components/patients/detail/DetailCard";

const ARROW: Record<SpeechDirection, typeof ArrowUp> = { up: ArrowUp, down: ArrowDown, same: Equal };

const dateFormat = new Intl.DateTimeFormat("pt-BR", { dateStyle: "medium", timeZone: "America/Sao_Paulo" });

// Case analysis section "Marcadores de fala" (design/specs/2026-12-04-speech-markers-design.md §6): per measure, the last
// value, the patient's own earlier mean and an arrow for where it stands. Numbers and arrows only: no generated text.
export default function SpeechMarkersAnalysisCard({ markers }: { markers: CaseSpeechMarker[] }) {
  const { t } = useTranslation();

  return (
    <DetailCard collapsibleId="analysis-speech" title={t("speechMarkers.title")} icon={<AudioLines size={20} />}>
      {markers.length === 0 ? (
        <p className="text-body-md text-onSurfaceVariant">{t("speechMarkers.case.empty")}</p>
      ) : (
        <div className="flex flex-col gap-3">
          <p className="text-body-sm text-onSurfaceVariant">{t("speechMarkers.case.description")}</p>
          <ul className="flex flex-col divide-y divide-outlineVariant">
            {markers.map((m) => {
              const Arrow = m.direction ? ARROW[m.direction] : null;
              return (
                <li key={m.kind} className="flex flex-wrap items-center justify-between gap-2 py-2">
                  <div className="flex min-w-0 items-start gap-2">
                    <span
                      className="mt-0.5 w-5 shrink-0 text-onSurfaceVariant"
                      title={m.direction ? t(`speechMarkers.case.direction.${m.direction}`) : undefined}
                    >
                      {Arrow && m.direction && (
                        <>
                          <Arrow size={18} aria-hidden />
                          <span className="sr-only">{t(`speechMarkers.case.direction.${m.direction}`)}</span>
                        </>
                      )}
                    </span>
                    <div className="flex min-w-0 flex-col gap-0.5">
                      <span className="text-body-md text-onSurface">
                        {formatMarker(m.kind, m.value, m.thresholdSeconds)}{" "}
                        <span className="text-onSurfaceVariant">
                          {t("speechMarkers.baseline", {
                            baseline: m.baseline ? formatBaseline(m.kind, m.baseline.mean) : t("speechMarkers.noBaseline"),
                          })}
                        </span>
                      </span>
                      <span className="text-body-sm text-onSurfaceVariant">
                        {t("speechMarkers.case.measuredOn", {
                          place: t(`speechMarkers.places.${m.place}`),
                          date: dateFormat.format(new Date(m.measuredAt)),
                        })}
                        {m.attribution === "none" && ` · ${t("speechMarkers.noAttribution")}`}
                      </span>
                    </div>
                  </div>
                  <Link
                    to="/notes/$noteId"
                    params={{ noteId: m.noteId }}
                    className="text-label-lg text-primary hover:underline"
                  >
                    {t("speechMarkers.case.openNote")}
                  </Link>
                </li>
              );
            })}
          </ul>
          <p className="text-body-sm text-onSurfaceVariant">{t("speechMarkers.recordDisclaimer")}</p>
        </div>
      )}
    </DetailCard>
  );
}
