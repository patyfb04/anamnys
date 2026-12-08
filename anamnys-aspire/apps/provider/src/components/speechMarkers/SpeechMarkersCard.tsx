import { useState } from "react";
import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { AudioLines } from "lucide-react";
import { patientSpeechMarkersKey, SPEECH_MARKER_KINDS, speechMarkersApi } from "@anamnys/shared/api/speechMarkers";
import { formatMean, type SpeechMarkerKind } from "@anamnys/shared/lib/speechFormat";
import DetailCard from "@/components/patients/detail/DetailCard";
import { inputClass } from "@/components/patients/FormField";
import SpeechMarkerChart, { PlaceMark } from "./SpeechMarkerChart";
import { seriesByPlace } from "./speechChartModel";

// Patient record, tab Avaliação: "Marcadores de fala" (design/specs/2026-12-04-speech-markers-design.md §7). One measure at a
// time over the recorded sessions; the measure and the patient's own means only, never a label.
export default function SpeechMarkersCard({ patientId }: { patientId: string }) {
  const { t } = useTranslation();
  const [kind, setKind] = useState<SpeechMarkerKind>("patient_speech_share");
  const query = useQuery({
    queryKey: patientSpeechMarkersKey(patientId, kind),
    queryFn: () => speechMarkersApi.forPatient(patientId, kind),
    placeholderData: keepPreviousData,
  });
  const series = seriesByPlace(query.data ?? []);
  const hasData = series.some((s) => s.points.length > 0);
  const hollow = (query.data ?? []).some((p) => p.attribution === "none");

  return (
    <DetailCard collapsibleId="patient-speech-markers" defaultOpen title={t("speechMarkers.title")} icon={<AudioLines size={20} />}>
      {query.isPending ? null : (
        <div className="flex flex-col gap-3">
          <label className="flex max-w-xs flex-col gap-1">
            <span className="text-label-lg text-onSurface">{t("speechMarkers.measure")}</span>
            <select className={inputClass} value={kind} onChange={(e) => setKind(e.target.value as SpeechMarkerKind)}>
              {SPEECH_MARKER_KINDS.map((k) => (
                <option key={k} value={k}>
                  {t(`speechMarkers.kinds.${k}`)}
                </option>
              ))}
            </select>
          </label>
          {query.isError ? (
            <p className="text-body-md text-error">{t("speechMarkers.loadFailed")}</p>
          ) : !hasData ? (
            <p className="text-body-md text-onSurfaceVariant">{t("speechMarkers.empty")}</p>
          ) : (
            <>
              <p className="text-body-sm text-onSurfaceVariant">{t("speechMarkers.recordDescription")}</p>
              <p className="text-label-md text-onSurfaceVariant">{t(`speechMarkers.units.${kind}`)}</p>
              <SpeechMarkerChart kind={kind} series={series} />
              <ul className="flex flex-wrap gap-x-6 gap-y-1 text-body-sm text-onSurfaceVariant">
                {series
                  .filter((s) => s.points.length > 0)
                  .map((s) => (
                    <li key={s.place} className="flex items-center gap-2">
                      <svg width={14} height={14} aria-hidden>
                        <PlaceMark place={s.place} cx={7} cy={7} size={4} />
                      </svg>
                      {t(`speechMarkers.places.${s.place}`)}
                      {s.mean !== null && (
                        <span>
                          {" · "}
                          {t("speechMarkers.mean", { place: t(`speechMarkers.places.${s.place}`) })}: {formatMean(kind, s.mean)}
                        </span>
                      )}
                    </li>
                  ))}
                {hollow && <li>{t("speechMarkers.pointNoAttribution")}</li>}
              </ul>
              <p className="text-body-sm text-onSurfaceVariant">{t("speechMarkers.recordDisclaimer")}</p>
            </>
          )}
        </div>
      )}
    </DetailCard>
  );
}
