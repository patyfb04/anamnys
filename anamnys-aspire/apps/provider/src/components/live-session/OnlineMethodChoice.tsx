import type { ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { Info, MonitorSpeaker, Users, Video, MonitorPlay } from "lucide-react";
import { effectiveMethod, type CaptureSupport, type OnlineMethod, type SessionPlace } from "@/lib/audioCapture";

interface Props {
  place: SessionPlace;
  onPlaceChange: (place: SessionPlace) => void;
  method: OnlineMethod;
  onMethodChange: (method: OnlineMethod) => void;
  support: CaptureSupport;
  // "Sala Anamnys" is offered: an online appointment is linked and the setting is on (H2-1).
  roomAvailable: boolean;
  // The room's call is open beside: the speaker method is off (the room already takes the patient's voice).
  roomOpen?: boolean;
  // Shown under the room option while it is chosen (its state, "Abrir a sala").
  roomDetail?: ReactNode;
  locked: boolean;
}

const optionClass = (selected: boolean, disabled = false) =>
  `flex items-start gap-3 rounded-radii-lg border p-4 ${
    selected ? "border-primary bg-surfaceContainerLow" : "border-outlineVariant"
  } ${disabled ? "opacity-70" : "cursor-pointer"}`;

const CODE: Record<OnlineMethod, string> = { capture: "online_capture", speaker: "online_speaker", room: "room" };
const ICON: Record<OnlineMethod, ReactNode> = {
  capture: <Video size={16} aria-hidden />,
  speaker: <MonitorSpeaker size={16} aria-hidden />,
  room: <MonitorPlay size={16} aria-hidden />,
};

// Session mode only: "Presencial / Online" and, online, how the patient's voice is captured: the call's tab or
// screen (where the browser can), the loudspeaker (always), or the own room's call (when offered for the linked
// appointment). Design specs 2026-11-16 §3 and 2026-11-21 §4.
export default function OnlineMethodChoice(props: Props) {
  const { place, onPlaceChange, method, onMethodChange, support, roomAvailable, roomOpen = false, roomDetail, locked } = props;
  const { t } = useTranslation();
  const effective = effectiveMethod(method, support, roomAvailable, roomOpen);
  const speakerOff = roomOpen && roomAvailable;
  const options: OnlineMethod[] = [...(support.tab ? (["capture"] as const) : []), "speaker", ...(roomAvailable ? (["room"] as const) : [])];

  return (
    <section className="bg-surfaceContainerLowest rounded-radii-xl border border-outlineVariant p-5 shadow-sm">
      <fieldset className="flex flex-col gap-3" disabled={locked}>
        <legend className="mb-1 text-title-md text-onSurface">{t("liveSession.online.placeLabel")}</legend>
        <div className="grid gap-3 sm:grid-cols-2">
          {(["in_person", "online"] as const).map((p) => (
            <label key={p} className={optionClass(place === p)}>
              <input type="radio" name="sessionPlace" checked={place === p} onChange={() => onPlaceChange(p)} className="mt-1" />
              <span className="flex flex-col gap-1">
                <span className="flex items-center gap-2 text-label-lg text-onSurface">
                  {p === "online" ? <Video size={16} aria-hidden /> : <Users size={16} aria-hidden />}
                  {t(`liveSession.online.place.${p}`)}
                </span>
                <span className="text-body-sm text-onSurfaceVariant">{t(`liveSession.online.placeHint.${p}`)}</span>
              </span>
            </label>
          ))}
        </div>

        {place === "online" && (
          <div className="flex flex-col gap-3">
            <p className="text-label-lg text-onSurface">{t("liveSession.online.methodLabel")}</p>
            {options.length > 1 &&
              options.map((m) => {
                const off = m === "speaker" && speakerOff;
                return (
                  <label key={m} className={optionClass(effective === m, off)}>
                    <input
                      type="radio"
                      name="onlineMethod"
                      checked={effective === m}
                      disabled={off}
                      onChange={() => onMethodChange(m)}
                      className="mt-1"
                    />
                    <span className="flex flex-col gap-1">
                      <span className="flex items-center gap-2 text-label-lg text-onSurface">
                        {ICON[m]}
                        {t(`liveSession.online.method.${CODE[m]}`)}
                      </span>
                      <span className="text-body-sm text-onSurfaceVariant">
                        {t(off ? "ownRoom.provider.speakerOff" : `liveSession.online.methodHint.${CODE[m]}`)}
                      </span>
                    </span>
                  </label>
                );
              })}
            {!support.tab && effective === "speaker" && (
              <p className="flex items-start gap-2 rounded-radii-lg bg-surfaceContainerLow p-3 text-body-sm text-onSurface">
                <MonitorSpeaker size={16} className="mt-0.5 shrink-0" aria-hidden />
                {t("liveSession.online.unsupported")}
              </p>
            )}

            {effective === "capture" && (
              <div className="flex items-start gap-2 rounded-radii-lg bg-surfaceContainerLow p-3 text-body-sm text-onSurface">
                <Info size={16} className="mt-0.5 shrink-0 text-primary" aria-hidden />
                <span className="flex flex-col gap-1">
                  <span className="text-label-md">{t("liveSession.online.instructionsTitle")}</span>
                  <span>{t("liveSession.online.instructionsTab")}</span>
                  {support.systemAudio && <span>{t("liveSession.online.instructionsScreen")}</span>}
                </span>
              </div>
            )}
          </div>
        )}
      </fieldset>
      {/* Outside the fieldset: the room's own buttons stay usable while recording (locked). */}
      {place === "online" && effective === "room" && roomDetail}
    </section>
  );
}
