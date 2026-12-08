import { useQuery } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { AudioLines } from "lucide-react";
import { noteSpeechMarkersKey, speechMarkersApi } from "@anamnys/shared/api/speechMarkers";
import { formatBaseline, formatMarker } from "@anamnys/shared/lib/speechFormat";

// "Marcadores de fala" (design/specs/2026-12-04-speech-markers-design.md §7): one line per measure with the patient's own
// earlier mean in parentheses. The measure only, never a label or an interpretation. Notes without measures show nothing
// (dictation, typed notes, older recordings), except a recording too short to measure, which says so.
export default function NoteSpeechMarkers({ noteId }: { noteId: string }) {
  const { t } = useTranslation();
  const query = useQuery({ queryKey: noteSpeechMarkersKey(noteId), queryFn: () => speechMarkersApi.forNote(noteId) });

  if (query.isError) return <p className="text-body-sm text-error">{t("speechMarkers.loadFailed")}</p>;
  const data = query.data;
  if (!data || (data.items.length === 0 && data.reason !== "too_short")) return null;

  return (
    <section aria-labelledby="note-speech-title" className="bg-surfaceContainerLowest rounded-radii-xl border border-outlineVariant p-5 shadow-sm">
      <h2 id="note-speech-title" className="mb-3 flex items-center gap-2 text-title-md text-onSurface">
        <AudioLines size={20} className="text-primary" aria-hidden />
        {t("speechMarkers.title")}
      </h2>
      {data.items.length === 0 ? (
        <p className="text-body-md text-onSurfaceVariant">{t("speechMarkers.tooShort")}</p>
      ) : (
        <>
          <ul className="flex flex-col divide-y divide-outlineVariant">
            {data.items.map((m) => (
              <li key={m.kind} className="flex flex-col gap-0.5 py-2">
                <span className="text-body-md text-onSurface">
                  {formatMarker(m.kind, m.value, m.thresholdSeconds)}{" "}
                  <span className="text-onSurfaceVariant">
                    {m.baseline
                      ? t("speechMarkers.baseline", { baseline: formatBaseline(m.kind, m.baseline.mean) })
                      : t("speechMarkers.baseline", { baseline: t("speechMarkers.noBaseline") })}
                  </span>
                </span>
                {m.attribution === "none" && (
                  <span className="text-body-sm text-onSurfaceVariant">{t("speechMarkers.noAttribution")}</span>
                )}
              </li>
            ))}
          </ul>
          <p className="mt-3 text-body-sm text-onSurfaceVariant">{t("speechMarkers.disclaimer")}</p>
        </>
      )}
    </section>
  );
}
