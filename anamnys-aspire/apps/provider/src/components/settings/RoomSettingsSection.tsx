import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { roomSettingsApi } from "@anamnys/shared/api/ownRoom";
import { toast } from "@anamnys/shared/ui/Toaster";
import { ROOM_SETTINGS_KEY, useRoomSettings } from "@/components/live-session/room/roomQueries";
import Switch from "./Switch";

// "Oferecer sala Anamnys nas consultas online" (H2-1, default off). Saved on change; only when it is on do the
// confirmation and reminder e-mails of online appointments carry the room link.
export default function RoomSettingsSection() {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const { data, isError } = useRoomSettings();

  const save = useMutation({
    mutationFn: (offerOwnRoom: boolean) => roomSettingsApi.save(offerOwnRoom),
    onSuccess: (saved) => {
      queryClient.setQueryData(ROOM_SETTINGS_KEY, saved);
      toast.success(t(saved.offerOwnRoom ? "ownRoom.settings.savedOn" : "ownRoom.settings.savedOff"));
    },
    onError: () => toast.error(t("ownRoom.settings.saveFailed")),
  });

  const label = t("ownRoom.settings.toggle");

  return (
    <section className="bg-surfaceContainerLowest border border-outlineVariant rounded-radii-md p-6 flex flex-col gap-4">
      <div>
        <h2 className="text-title-md text-onSurface">{t("ownRoom.settings.title")}</h2>
        <p className="text-body-md text-onSurfaceVariant">{t("ownRoom.settings.description")}</p>
      </div>
      {isError && (
        <p role="alert" className="text-body-sm text-error">
          {t("ownRoom.settings.loadFailed")}
        </p>
      )}
      <div className="flex items-center gap-3">
        <Switch
          checked={!!data?.offerOwnRoom}
          onChange={(checked) => save.mutate(checked)}
          label={label}
          disabled={!data || save.isPending}
        />
        <span className="text-label-lg text-onSurface">{label}</span>
      </div>
      <ul className="list-disc pl-5 flex flex-col gap-1 text-body-sm text-onSurfaceVariant">
        <li>{t("ownRoom.settings.points.optional")}</li>
        <li>{t("ownRoom.settings.points.peerToPeer")}</li>
        <li>{t("ownRoom.settings.points.emails")}</li>
        <li>{t("ownRoom.settings.points.birthDate")}</li>
      </ul>
    </section>
  );
}
