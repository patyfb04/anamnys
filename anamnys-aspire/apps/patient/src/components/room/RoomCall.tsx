import { useCallback, useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { Mic, MicOff, PhoneOff, Video, VideoOff } from "lucide-react";
import type { RoomIce } from "@anamnys/shared/api/ownRoom";
import { callKeepsMedia } from "@anamnys/shared/lib/ownRoomCall";
import { stopStream, type LocalMedia } from "@anamnys/shared/lib/ownRoomMedia";
import { forgetDevices } from "@/lib/roomDevices";
import RoomShell, { primaryButton, secondaryButton } from "./RoomShell";
import StreamVideo from "./StreamVideo";
import { useRoomCall } from "./useRoomCall";

interface Props {
  // The link token: only to ask the link whether the pass still works after the hub failed to connect.
  token: string;
  roomId: string;
  ice: RoomIce;
  media: LocalMedia;
  providerName: string;
  // No signed recording consent in force: an informative notice in the waiting room (the call happens anyway).
  consentPending: boolean;
  // The pass no longer works (or the room is not open): start over from the link.
  onRestart: () => void;
  // After leaving: back to the check, with new devices.
  onRejoin: () => void;
  // "Verificar câmera e microfone" while reconnecting: back to the check, then straight into the room.
  onCheckDevices: () => void;
}

// Waiting room, call and the end screens (spec §4, §5). Remote video large, self-view small; mic, camera, "Só áudio",
// leave; the provider's notices (video paused, moved to an external tool).
export default function RoomCall({ token, roomId, ice, media, providerName, consentPending, onRestart, onRejoin, onCheckDevices }: Props) {
  const { t } = useTranslation();
  const { state, phase, remote, leave, retry, audioOnly, setAudioOnly, setCameraOff, videoPausedAuto, remoteVideo, movedExternal } = useRoomCall({
    token,
    roomId,
    ice,
    localStream: media.stream,
    onPassInvalid: onRestart,
  });
  const [micOn, setMicOn] = useState(true);
  const [camOn, setCamOn] = useState(true);
  // The browser refused to play the remote sound without a tap: offer one.
  const [soundBlocked, setSoundBlocked] = useState(false);
  const remoteVideoRef = useRef<HTMLVideoElement>(null);
  const onSoundBlocked = useCallback(() => setSoundBlocked(true), []);
  const hasCamera = media.camera === "ok";

  const enableSound = () => {
    remoteVideoRef.current
      ?.play()
      .then(() => setSoundBlocked(false))
      .catch(() => undefined);
  };

  // The devices are released once this connection's story is over.
  useEffect(() => {
    if (!callKeepsMedia(phase)) stopStream(media.stream);
  }, [phase, media.stream]);

  // The room is over for this link: nothing to rejoin, so the remembered devices go.
  useEffect(() => {
    if (phase === "ended" || phase === "revoked") forgetDevices(roomId);
  }, [phase, roomId]);

  const toggleMic = () => {
    const next = !micOn;
    media.stream?.getAudioTracks().forEach((track) => (track.enabled = next));
    setMicOn(next);
  };
  const toggleCam = () => {
    const next = !camOn;
    media.stream?.getVideoTracks().forEach((track) => (track.enabled = next));
    setCamOn(next);
    setCameraOff(!next);
  };

  const movedNotice = movedExternal && (
    <p role="status" className="rounded-radii-md bg-secondaryContainer px-3 py-2 text-body-md text-onSecondaryContainer">
      {t("ownRoom.call.movedExternal", { provider: providerName })}
    </p>
  );
  const checkDevicesLink = (className: string) => (
    <button type="button" onClick={onCheckDevices} className={className}>
      {t("ownRoom.rejoin.check")}
    </button>
  );

  const title = t("ownRoom.title");
  const withProvider = t("ownRoom.withProvider", { provider: providerName });

  switch (phase) {
    case "ended":
      return (
        <RoomShell title={t("ownRoom.end.ended")}>
          <p role="status" className="mt-3 text-body-md text-onSurface">{t("ownRoom.end.endedBody")}</p>
        </RoomShell>
      );
    case "left":
      return (
        <RoomShell title={title} subtitle={withProvider}>
          <p role="status" className="mt-3 text-body-md text-onSurface">{t("ownRoom.end.left")}</p>
          <div className="mt-4">
            <button type="button" onClick={onRejoin} className={primaryButton}>{t("ownRoom.end.rejoin")}</button>
          </div>
        </RoomShell>
      );
    case "replaced":
      return (
        <RoomShell title={title} subtitle={withProvider}>
          <p role="status" className="mt-3 text-body-md text-onSurface">{t("ownRoom.end.replaced")}</p>
          <p className="mt-1 text-body-md text-onSurfaceVariant">{t("ownRoom.end.replacedBody")}</p>
        </RoomShell>
      );
    case "revoked":
      return (
        <RoomShell title={title} subtitle={withProvider}>
          <p role="status" className="mt-3 text-body-md text-error">{t("ownRoom.end.revoked")}</p>
        </RoomShell>
      );
    case "not_open":
      return (
        <RoomShell title={title} subtitle={withProvider}>
          <p role="status" className="mt-3 text-body-md text-error">{t("ownRoom.end.notOpen")}</p>
          <div className="mt-4">
            <button type="button" onClick={onRestart} className={secondaryButton}>{t("ownRoom.retry")}</button>
          </div>
        </RoomShell>
      );
    case "failed":
      return (
        <RoomShell title={title} subtitle={withProvider}>
          <p role="alert" className="mt-3 text-body-md text-error">{t("ownRoom.end.failed")}</p>
          <div className="mt-4">
            <button type="button" onClick={onRestart} className={secondaryButton}>{t("ownRoom.retry")}</button>
          </div>
        </RoomShell>
      );
  }

  const inCall = phase === "in_call" || (state.peerPresent && phase === "reconnecting");

  if (!inCall) {
    const message =
      phase === "waiting"
        ? t("ownRoom.waiting.body", { provider: providerName })
        : phase === "admitted"
          ? t("ownRoom.waiting.admitted", { provider: providerName })
          : phase === "reconnecting"
            ? t("ownRoom.call.reconnecting")
            : phase === "connection_lost"
              ? t("ownRoom.call.connectionLost")
              : t("ownRoom.waiting.connecting");
    const problem = phase === "reconnecting" || phase === "connection_lost";
    return (
      <RoomShell title={t("ownRoom.waiting.title")} subtitle={withProvider}>
        <div className="mt-4 flex flex-col gap-4">
          {state.recording && (
            <span role="status" className="flex w-fit items-center gap-1.5 rounded-full bg-error px-3 py-1 text-label-md text-onError">
              <span aria-hidden className="h-2 w-2 rounded-full bg-onError" />
              {t("ownRoom.call.recording")}
            </span>
          )}
          {hasCamera && (
            <div className="mx-auto aspect-video w-full max-w-xs overflow-hidden rounded-radii-lg bg-inverseSurface">
              <StreamVideo stream={media.stream} muted mirrored label={t("ownRoom.call.selfView")} className="h-full w-full object-cover" />
            </div>
          )}
          <p role="status" aria-live="polite" className={`text-body-lg ${problem ? "text-error" : "text-onSurface"}`}>{message}</p>
          {phase === "waiting" && <p className="text-body-md text-onSurfaceVariant">{t("ownRoom.waiting.hint")}</p>}
          {movedNotice}
          {consentPending && (
            <p className="rounded-radii-md bg-secondaryContainer px-3 py-2 text-body-md text-onSecondaryContainer">
              {t("ownRoom.waiting.consentPending")}
            </p>
          )}
          {!hasCamera && <p className="text-body-md text-onSurfaceVariant">{t("ownRoom.call.noCamera")}</p>}
          <div className="flex flex-col gap-3 sm:flex-row">
            {problem && (
              <button type="button" onClick={retry} className={primaryButton}>{t("ownRoom.retry")}</button>
            )}
            <button type="button" onClick={() => void leave()} className={secondaryButton}>{t("ownRoom.call.leave")}</button>
          </div>
          {phase === "reconnecting" && <div>{checkDevicesLink("text-label-lg text-primary underline underline-offset-2")}</div>}
        </div>
      </RoomShell>
    );
  }

  const controlClass = (on: boolean) =>
    `flex h-14 w-14 items-center justify-center rounded-full ${on ? "bg-white/15 text-white" : "bg-white text-black"} disabled:opacity-40`;

  return (
    <div className="fixed inset-0 flex flex-col bg-black text-white">
      <div className="relative flex-1 overflow-hidden">
        <StreamVideo
          stream={remote?.stream ?? null}
          label={t("ownRoom.call.remoteView", { provider: providerName })}
          className="h-full w-full object-contain"
          videoRef={remoteVideoRef}
          onBlocked={onSoundBlocked}
        />
        {remoteVideo ? (
          // Paused by the provider (connection or "Só áudio"): the frozen picture is covered by the name tile.
          <div className="absolute inset-0 flex flex-col items-center justify-center gap-2 bg-neutral-900 p-4 text-center">
            <span className="text-title-md text-white">{providerName}</span>
            <span role="status" className="text-body-md text-white/80">
              {remoteVideo.automatic
                ? t("ownRoom.call.remoteVideoPausedAuto", { name: providerName })
                : t("ownRoom.call.remoteAudioOnly", { name: providerName })}
            </span>
          </div>
        ) : (
          !remote?.hasVideo && (
            <div className="absolute inset-0 flex items-center justify-center">
              <span className="text-title-md text-white/80">{t("ownRoom.call.noVideo", { provider: providerName })}</span>
            </div>
          )
        )}
        {soundBlocked && (
          <div className="absolute inset-0 flex items-center justify-center bg-black/50">
            <button type="button" onClick={enableSound} className="rounded-radii-md bg-white px-5 py-3 text-label-lg text-black">
              {t("ownRoom.call.enableSound")}
            </button>
          </div>
        )}

        <div className="absolute inset-x-0 top-0 flex items-start justify-between gap-2 p-3">
          <span className="rounded-full bg-black/60 px-3 py-1 text-label-md">{providerName}</span>
          {state.recording && (
            <span role="status" className="flex items-center gap-1.5 rounded-full bg-error px-3 py-1 text-label-md text-onError">
              <span aria-hidden className="h-2 w-2 rounded-full bg-onError" />
              {t("ownRoom.call.recording")}
            </span>
          )}
        </div>

        {phase === "reconnecting" && (
          <div role="alert" className="absolute inset-x-3 top-14 mx-auto flex max-w-sm flex-col items-center gap-2 rounded-radii-lg bg-black/80 p-4 text-center">
            <p className="text-body-md">{t("ownRoom.call.reconnecting")}</p>
            <button type="button" onClick={retry} className="rounded-radii-md bg-white px-4 py-2 text-label-lg text-black">
              {t("ownRoom.retry")}
            </button>
            {checkDevicesLink("text-label-md text-white underline underline-offset-2")}
          </div>
        )}

        {(movedExternal || videoPausedAuto) && phase !== "reconnecting" && (
          <div className="absolute inset-x-3 top-14 mx-auto flex max-w-sm flex-col gap-2">
            {movedExternal && (
              <p role="status" className="rounded-radii-lg bg-black/80 p-3 text-center text-body-md">
                {t("ownRoom.call.movedExternal", { provider: providerName })}
              </p>
            )}
            {videoPausedAuto && (
              <p role="status" className="rounded-radii-lg bg-black/80 p-3 text-center text-body-md">
                {t("ownRoom.call.videoPausedAuto")}
              </p>
            )}
          </div>
        )}

        <div className="absolute bottom-3 right-3 aspect-3/4 w-24 overflow-hidden rounded-radii-md border border-white/30 bg-neutral-800 sm:aspect-video sm:w-44">
          {hasCamera && camOn ? (
            <StreamVideo stream={media.stream} muted mirrored label={t("ownRoom.call.selfView")} className="h-full w-full object-cover" />
          ) : (
            <div className="flex h-full w-full items-center justify-center text-label-md text-white/80">{t("ownRoom.call.you")}</div>
          )}
        </div>

        {!hasCamera && (
          <p className="absolute bottom-3 left-3 max-w-[55%] rounded-radii-md bg-black/60 px-3 py-1 text-body-sm">{t("ownRoom.call.noCamera")}</p>
        )}
      </div>

      <div className="flex items-center justify-center gap-5 bg-black px-4 pt-3 pb-[max(1rem,env(safe-area-inset-bottom))]">
        <button type="button" onClick={toggleMic} aria-pressed={!micOn} aria-label={micOn ? t("ownRoom.call.micOff") : t("ownRoom.call.micOn")} className={controlClass(micOn)}>
          {micOn ? <Mic aria-hidden /> : <MicOff aria-hidden />}
        </button>
        <button
          type="button"
          onClick={toggleCam}
          disabled={!hasCamera}
          aria-pressed={hasCamera && !camOn}
          aria-label={!hasCamera ? t("ownRoom.call.cameraUnavailable") : camOn ? t("ownRoom.call.cameraOff") : t("ownRoom.call.cameraOn")}
          className={controlClass(hasCamera && camOn)}
        >
          {hasCamera && camOn ? <Video aria-hidden /> : <VideoOff aria-hidden />}
        </button>
        {hasCamera && (
          <button
            type="button"
            onClick={() => setAudioOnly(!audioOnly)}
            aria-pressed={audioOnly}
            className={`h-14 rounded-full px-4 text-label-lg ${audioOnly ? "bg-white text-black" : "bg-white/15 text-white"}`}
          >
            {t("ownRoom.call.audioOnly")}
          </button>
        )}
        <button
          type="button"
          onClick={() => void leave()}
          aria-label={t("ownRoom.call.leave")}
          className="flex h-14 w-14 items-center justify-center rounded-full bg-error text-onError"
        >
          <PhoneOff aria-hidden />
        </button>
      </div>
    </div>
  );
}
