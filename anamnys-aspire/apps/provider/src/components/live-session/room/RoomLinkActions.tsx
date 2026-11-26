import { useState } from "react";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { Copy, RefreshCw } from "lucide-react";
import { providerRoomApi } from "@anamnys/shared/api/ownRoom";
import { toast } from "@anamnys/shared/ui/Toaster";
import { inputClass } from "@/components/patients/FormField";
import { roomErrorMessage } from "./roomErrors";
import { roomViewKey } from "./roomQueries";

interface Props {
  appointmentId: string;
  // Smaller buttons (inside the call panel).
  compact?: boolean;
}

// "Copiar link do paciente" (the current link, the same one the e-mails carry; nothing is re-issued) and, less
// prominent, "Gerar novo link" behind a confirmation (the old link stops working at once; a patient in the room with it
// is taken out). The link carries the patient's entry token: it is only written to the clipboard, or shown here for a
// manual copy when the browser refuses the clipboard; never logged.
export default function RoomLinkActions({ appointmentId, compact = false }: Props) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const [confirming, setConfirming] = useState(false);
  // Shown only when the clipboard is not available.
  const [manualUrl, setManualUrl] = useState<string | null>(null);

  const copyToClipboard = async (url: string): Promise<boolean> => {
    try {
      await navigator.clipboard.writeText(url);
      setManualUrl(null);
      return true;
    } catch {
      setManualUrl(url);
      return false;
    }
  };

  const copy = useMutation({
    mutationFn: () => providerRoomApi.link(appointmentId, false),
    onSuccess: async ({ url }) => {
      if (await copyToClipboard(url)) toast.success(t("ownRoom.provider.link.copied"));
    },
    onError: (err) => toast.error(roomErrorMessage(t, err)),
  });

  const regenerate = useMutation({
    mutationFn: () => providerRoomApi.link(appointmentId, true),
    onSuccess: async ({ url }) => {
      setConfirming(false);
      // A regenerate unblocks the link and clears the admission: the room view changed.
      void queryClient.invalidateQueries({ queryKey: roomViewKey(appointmentId) });
      const copied = await copyToClipboard(url);
      toast.success(t(copied ? "ownRoom.provider.link.regeneratedCopied" : "ownRoom.provider.link.regenerated"));
    },
    onError: (err) => {
      setConfirming(false);
      toast.error(roomErrorMessage(t, err));
    },
  });

  const size = compact ? "px-3 py-1.5" : "px-3 py-2";
  const button = `inline-flex items-center gap-2 rounded-radii-lg border border-outlineVariant ${size} text-label-lg text-onSurface hover:bg-pastelLavender disabled:opacity-60`;

  return (
    <div className="flex flex-col gap-2">
      <div className="flex flex-wrap items-center gap-3">
        <button type="button" className={button} disabled={copy.isPending} onClick={() => copy.mutate()}>
          <Copy size={16} aria-hidden />
          {t("ownRoom.provider.link.copy")}
        </button>
        {!confirming && (
          <button
            type="button"
            className="inline-flex items-center gap-1 text-label-md text-onSurfaceVariant underline-offset-2 hover:underline disabled:opacity-60"
            disabled={regenerate.isPending}
            onClick={() => setConfirming(true)}
          >
            <RefreshCw size={14} aria-hidden />
            {t("ownRoom.provider.link.regenerate")}
          </button>
        )}
      </div>
      {confirming && (
        <div role="alert" className="flex flex-col gap-2 rounded-radii-lg border border-outlineVariant bg-surfaceContainerLow p-3">
          <span className="text-label-lg text-onSurface">{t("ownRoom.provider.link.regenerateTitle")}</span>
          <p className="text-body-md text-onSurfaceVariant">{t("ownRoom.provider.link.regenerateBody")}</p>
          <div className="flex flex-wrap gap-2">
            <button type="button" className={button} onClick={() => setConfirming(false)}>{t("common.cancel")}</button>
            <button
              type="button"
              disabled={regenerate.isPending}
              onClick={() => regenerate.mutate()}
              className={`rounded-radii-lg bg-error ${size} text-label-lg text-onError disabled:opacity-60`}
            >
              {t("ownRoom.provider.link.regenerateConfirm")}
            </button>
          </div>
        </div>
      )}
      {manualUrl && (
        <label className="flex flex-col gap-1 text-body-sm text-onSurfaceVariant">
          {t("ownRoom.provider.link.manualCopy")}
          <input
            readOnly
            value={manualUrl}
            className={inputClass}
            onFocus={(e) => e.currentTarget.select()}
            aria-label={t("ownRoom.provider.link.manualCopyLabel")}
          />
        </label>
      )}
    </div>
  );
}
