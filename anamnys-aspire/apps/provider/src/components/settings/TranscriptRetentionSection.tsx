import { useEffect, useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { transcriptRetentionApi } from "@anamnys/shared/api/transcriptRetention";
import type { TranscriptRetentionDays } from "@anamnys/shared/lib/types";
import { toast } from "@anamnys/shared/ui/Toaster";
import { inputClass } from "@/components/patients/FormField";

const OPTIONS = ["0", "30", "90", "365", "record"] as const;
type Option = (typeof OPTIONS)[number];

const toOption = (days: TranscriptRetentionDays): Option => (days === null ? "record" : (String(days) as Option));
const toDays = (o: Option): TranscriptRetentionDays => (o === "record" ? null : (Number(o) as TranscriptRetentionDays));
const formatDay = (iso: string) => new Date(iso).toLocaleDateString("pt-BR", { timeZone: "America/Sao_Paulo" });

// How long the transcript of a signed note is kept (F-28). The signed note is the record; the transcript is only its source.
export default function TranscriptRetentionSection() {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const { data, isError } = useQuery({ queryKey: ["transcript-retention"], queryFn: transcriptRetentionApi.get });
  const [choice, setChoice] = useState<Option>("90");

  useEffect(() => {
    if (data) setChoice(toOption(data.days));
  }, [data]);

  const save = useMutation({
    mutationFn: () => transcriptRetentionApi.save(toDays(choice)),
    onSuccess: (saved) => {
      queryClient.setQueryData(["transcript-retention"], saved);
      toast.success(t("transcriptRetention.saved"));
    },
    onError: () => toast.error(t("transcriptRetention.saveFailed")),
  });

  // The notice only when something will actually be deleted on the first run (never for "igual ao prontuário" or nothing pending).
  const showTransition =
    !!data &&
    new Date(data.purgeStartsAt).getTime() > Date.now() &&
    data.days !== null &&
    data.pendingCount > 0 &&
    !!data.nextPurgeAt;

  return (
    <section className="bg-surfaceContainerLowest border border-outlineVariant rounded-radii-md p-6 flex flex-col gap-4">
      <div>
        <h2 className="text-title-md text-onSurface">{t("transcriptRetention.title")}</h2>
        <p className="text-body-md text-onSurfaceVariant">{t("transcriptRetention.description")}</p>
      </div>
      {isError && (
        <p role="alert" className="text-body-sm text-error">
          {t("transcriptRetention.loadFailed")}
        </p>
      )}
      <form
        className="flex flex-col gap-4"
        onSubmit={(e) => {
          e.preventDefault();
          if (data) save.mutate();
        }}
      >
        <div className="flex flex-col gap-1 max-w-xs">
          <label className="flex flex-col gap-1">
            <span className="text-label-lg text-onSurface">{t("transcriptRetention.periodLabel")}</span>
            <select
              className={inputClass}
              value={choice}
              onChange={(e) => setChoice(e.target.value as Option)}
              disabled={!data}
              aria-describedby="transcript-retention-irreversible"
            >
              {OPTIONS.map((o) => (
                <option key={o} value={o}>
                  {t(`transcriptRetention.period.${o}`)}
                </option>
              ))}
            </select>
          </label>
          <span id="transcript-retention-irreversible" className="text-body-sm text-onSurfaceVariant">
            {t("transcriptRetention.irreversible")}
          </span>
        </div>
        {showTransition && data?.nextPurgeAt && (
          <p className="text-body-md text-onSurface">
            {t("transcriptRetention.transition", { count: data.pendingCount, date: formatDay(data.nextPurgeAt) })}
          </p>
        )}
        {!showTransition && data?.nextPurgeAt && (
          <p className="text-body-sm text-onSurfaceVariant">{t("transcriptRetention.nextPurge", { date: formatDay(data.nextPurgeAt) })}</p>
        )}
        <button
          type="submit"
          disabled={!data || save.isPending}
          className="self-start bg-primary text-onPrimary rounded-radii-md px-4 py-2 text-label-lg disabled:opacity-50"
        >
          {t("transcriptRetention.save")}
        </button>
      </form>
    </section>
  );
}
