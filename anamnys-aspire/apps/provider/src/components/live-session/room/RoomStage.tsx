import { useCallback, useEffect, useRef, useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { Video } from "lucide-react";
import type { RoomIce } from "@anamnys/shared/api/ownRoom";
import { stopStream, type LocalMedia } from "@anamnys/shared/lib/ownRoomMedia";
import RoomCallPanel, { type ExternalTarget } from "./RoomCallPanel";
import RoomPrejoin from "./RoomPrejoin";

interface Props {
  appointmentId: string;
  roomId: string;
  // Taken once when the stage opens: a later refetch of the room view must not restart the call.
  ice: RoomIce;
  patientName: string;
  recording: boolean;
  onRemoteChange: (stream: MediaStream | null) => void;
  onActiveChange: (active: boolean) => void;
  onSoundBlockedChange: (blocked: boolean) => void;
  onEnded: () => void;
  onClose: () => void;
  // F-43 and the mute (see RoomCallPanel).
  external: boolean;
  canCaptureTab: boolean;
  onMoveExternal: (target: ExternalTarget) => void;
  onBackToRoom: () => void;
  onMicMutedChange: (muted: boolean) => void;
  extraControls?: ReactNode;
}

// The left side of Sessão ao vivo while "Sala Anamnys" is open: the pre-join check, then the call. Owns the local
// camera and microphone and stops them when it goes away (leave, end, closing the panel, leaving the page).
export default function RoomStage(props: Props) {
  const { appointmentId, roomId, ice, patientName, recording, onRemoteChange, onActiveChange, onSoundBlockedChange, onEnded, onClose } = props;
  const { external, canCaptureTab, onMoveExternal, onBackToRoom, onMicMutedChange, extraControls } = props;
  const { t } = useTranslation();
  const [step, setStep] = useState<"check" | "call">("check");
  const [media, setMedia] = useState<LocalMedia | null>(null);
  const mediaRef = useRef<LocalMedia | null>(null);

  // A new request ("Tentar de novo") replaces the previous stream, which is stopped.
  const onMedia = useCallback((m: LocalMedia) => {
    const previous = mediaRef.current?.stream;
    if (previous && previous !== m.stream) stopStream(previous);
    mediaRef.current = m;
    setMedia(m);
  }, []);

  useEffect(() => {
    const held = mediaRef;
    return () => {
      stopStream(held.current?.stream);
      held.current = null;
    };
  }, []);

  if (step === "call" && media) {
    return (
      <RoomCallPanel
        appointmentId={appointmentId}
        roomId={roomId}
        ice={ice}
        media={media}
        patientName={patientName}
        recording={recording}
        onRemoteChange={onRemoteChange}
        onActiveChange={onActiveChange}
        onSoundBlockedChange={onSoundBlockedChange}
        onEnded={onEnded}
        onClose={onClose}
        external={external}
        canCaptureTab={canCaptureTab}
        onMoveExternal={onMoveExternal}
        onBackToRoom={onBackToRoom}
        onMicMutedChange={onMicMutedChange}
        extraControls={extraControls}
      />
    );
  }

  return (
    <section className="flex flex-col gap-4 rounded-radii-xl border border-outlineVariant bg-surfaceContainerLowest p-5 shadow-sm">
      <h2 className="flex items-center gap-2 text-title-md text-onSurface">
        <Video size={18} className="text-primary" aria-hidden />
        {t("ownRoom.check.title")}
      </h2>
      <RoomPrejoin ice={ice} media={media} onMedia={onMedia} onContinue={() => setStep("call")} onCancel={onClose} />
    </section>
  );
}
