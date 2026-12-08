import { useEffect, useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { ApiError } from "@anamnys/shared/api/client";
import {
  PAUSE_SECONDS_MAX,
  PAUSE_SECONDS_MIN,
  speechMarkersApi,
  speechSettingsKey,
} from "@anamnys/shared/api/speechMarkers";
import { toast } from "@anamnys/shared/ui/Toaster";
import { inputClass } from "@/components/patients/FormField";

// "Pausa longa a partir de [8] segundos" (design/specs/2026-12-04-speech-markers-design.md §7). Each measured session keeps
// the threshold it was measured with, so a change applies only to the sessions recorded afterwards.
export default function SpeechSettingsSection() {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const query = useQuery({ queryKey: speechSettingsKey, queryFn: speechMarkersApi.getSettings });
  const data = query.data;
  const [seconds, setSeconds] = useState("8");
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (data) setSeconds(String(data.pauseSeconds));
  }, [data]);

  const value = Number(seconds);
  const valid = seconds.trim() !== "" && Number.isInteger(value) && value >= PAUSE_SECONDS_MIN && value <= PAUSE_SECONDS_MAX;
  const rangeMessage = t("settings.speech.invalidPause", { min: PAUSE_SECONDS_MIN, max: PAUSE_SECONDS_MAX });

  const save = useMutation({
    mutationFn: () => speechMarkersApi.saveSettings({ pauseSeconds: value }),
    onSuccess: (saved) => {
      setError(null);
      queryClient.setQueryData(speechSettingsKey, saved);
      toast.success(t("settings.speech.saved"));
    },
    onError: (e) => {
      if (e instanceof ApiError && e.code === "invalid_pause") setError(rangeMessage);
      else toast.error(t("settings.speech.saveFailed"));
    },
  });

  return (
    <section className="bg-surfaceContainerLowest border border-outlineVariant rounded-radii-md p-6 flex flex-col gap-4">
      <div>
        <h2 className="text-title-md text-onSurface">{t("settings.speech.title")}</h2>
        <p className="text-body-md text-onSurfaceVariant">{t("settings.speech.description")}</p>
      </div>
      {query.isError ? (
        <p role="alert" className="text-body-md text-error">
          {t("settings.speech.loadFailed")}
        </p>
      ) : (
        <form
          className="flex flex-col gap-4"
          noValidate
          onSubmit={(e) => {
            e.preventDefault();
            if (!valid) {
              setError(rangeMessage);
              return;
            }
            save.mutate();
          }}
        >
          <div className="flex flex-col gap-1">
            <div className="flex flex-wrap items-center gap-2 text-body-md text-onSurface">
              <span aria-hidden>{t("settings.speech.pauseBefore")}</span>
              <div className="w-20">
                <input
                  type="number"
                  min={PAUSE_SECONDS_MIN}
                  max={PAUSE_SECONDS_MAX}
                  step={1}
                  aria-label={t("settings.speech.pauseLabel")}
                  aria-invalid={!!error}
                  aria-describedby="speech-pause-hint"
                  className={inputClass}
                  value={seconds}
                  onChange={(e) => {
                    setSeconds(e.target.value);
                    setError(null);
                  }}
                />
              </div>
              <span aria-hidden>{t("settings.speech.pauseAfter")}</span>
            </div>
            <span id="speech-pause-hint" className="text-body-sm text-onSurfaceVariant">
              {t("settings.speech.pauseHint", { min: PAUSE_SECONDS_MIN, max: PAUSE_SECONDS_MAX })}
            </span>
            {error && (
              <span role="alert" className="text-body-sm text-error">
                {error}
              </span>
            )}
          </div>
          <button
            type="submit"
            disabled={!data || save.isPending}
            className="self-start bg-primary text-onPrimary rounded-radii-md px-4 py-2 text-label-lg disabled:opacity-50"
          >
            {t("settings.speech.save")}
          </button>
        </form>
      )}
    </section>
  );
}
