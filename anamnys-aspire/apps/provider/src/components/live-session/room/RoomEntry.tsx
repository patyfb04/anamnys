import type { ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { MonitorPlay, RefreshCw } from "lucide-react";
import { PRACTICE_ZONE, formatTime } from "@/components/calendar/calendarTime";
import RoomLinkActions from "./RoomLinkActions";
import { roomErrorMessage } from "./roomErrors";
import { primaryButton, secondaryButton } from "./roomStyles";
import { useRoomView } from "./roomQueries";

interface Props {
  appointmentId: string;
  // The call panel is already open beside.
  open: boolean;
  // Dictation (no recording consent): the room is only the call; the recording takes the microphone alone.
  dictation?: boolean;
  // The page is fetching a fresh view (new TURN credentials) to open the call.
  opening?: boolean;
  onOpen: () => void;
}

// "Sala Anamnys" under the method choice: the room's state for the linked appointment and "Entrar na sala" while it is
// open (15 minutes before the start until 30 minutes after the end). The call itself opens beside (RoomStage).
export default function RoomEntry({ appointmentId, open, dictation = false, opening = false, onOpen }: Props) {
  const { t } = useTranslation();
  const view = useRoomView(appointmentId, true);
  const data = view.data;

  let body: ReactNode;
  if (open) {
    body = <p className="text-body-md text-onSurface">{t("ownRoom.provider.entry.openBeside")}</p>;
  } else if (view.isPending) {
    body = <p className="text-body-md text-onSurfaceVariant">{t("ownRoom.loading")}</p>;
  } else if (view.isError || !data) {
    body = (
      <div className="flex flex-wrap items-center gap-3">
        <p role="alert" className="text-body-md text-error">{roomErrorMessage(t, view.error, "ownRoom.provider.entry.loadFailed")}</p>
        <button type="button" onClick={() => void view.refetch()} className={secondaryButton}>{t("ownRoom.retry")}</button>
      </div>
    );
  } else if (data.state === "open" && data.roomId) {
    body = (
      <div className="flex flex-col gap-3">
        <p className="text-body-md text-onSurfaceVariant">
          {data.patientWaiting ? t("ownRoom.provider.entry.patientWaiting") : t("ownRoom.provider.entry.ready")}
        </p>
        <div>
          <button type="button" onClick={onOpen} disabled={opening} className={primaryButton}>
            <MonitorPlay size={16} aria-hidden />
            {t("ownRoom.provider.enterRoom")}
          </button>
        </div>
      </div>
    );
  } else if (data.state === "not_yet_open") {
    body = (
      <div className="flex flex-wrap items-center gap-3">
        <p className="text-body-md text-onSurfaceVariant">
          {data.opensAt
            ? t("ownRoom.provider.entry.opensAt", { time: formatTime(new Date(data.opensAt), PRACTICE_ZONE) })
            : t("ownRoom.provider.entry.notYetOpen")}
        </p>
        <button type="button" onClick={() => void view.refetch()} className={secondaryButton}>
          <RefreshCw size={14} aria-hidden />
          {t("ownRoom.closed.refresh")}
        </button>
      </div>
    );
  } else if (data.state === "blocked") {
    body = (
      <div className="flex flex-col gap-2">
        <p role="alert" className="text-body-md text-error">{t("ownRoom.provider.entry.blocked")}</p>
        <RoomLinkActions appointmentId={appointmentId} compact />
      </div>
    );
  } else {
    body = <p className="text-body-md text-onSurfaceVariant">{t("ownRoom.provider.entry.expired")}</p>;
  }

  return (
    <div className="mt-4 flex flex-col gap-3 rounded-radii-lg border border-outlineVariant bg-surfaceContainerLow p-4">
      <p className="flex items-center gap-2 text-label-lg text-onSurface">
        <MonitorPlay size={16} className="text-primary" aria-hidden />
        {t("ownRoom.provider.title")}
      </p>
      {dictation && <p className="text-body-sm text-onSurfaceVariant">{t("ownRoom.provider.entry.dictation")}</p>}
      {body}
      <p className="text-body-sm text-onSurfaceVariant">{t("ownRoom.provider.entry.privacy")}</p>
    </div>
  );
}
