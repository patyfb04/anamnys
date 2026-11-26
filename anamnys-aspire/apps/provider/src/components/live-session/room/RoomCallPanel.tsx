import { useCallback, useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { LogOut, Mic, MicOff, PhoneOff, ShieldCheck, Video, VideoOff, Wifi } from "lucide-react";
import type { RoomIce } from "@anamnys/shared/api/ownRoom";
import { callKeepsMedia } from "@anamnys/shared/lib/ownRoomCall";
import { stopStream, type LocalMedia } from "@anamnys/shared/lib/ownRoomMedia";
import { toast } from "@anamnys/shared/ui/Toaster";
import ConfirmDialog from "@/components/patients/ConfirmDialog";
import RoomLinkActions from "./RoomLinkActions";
import StreamVideo from "./StreamVideo";
import { secondaryButton } from "./roomStyles";
import { useProviderRoom } from "./useProviderRoom";

interface Props {
  appointmentId: string;
  roomId: string;
  ice: RoomIce;
  media: LocalMedia;
  patientName: string;
  // "Gravar sessão" records the call now: the patient sees "Gravando para transcrição".
  recording: boolean;
  // The patient's incoming stream (null when there is none): the recorder mixes its audio.
  onRemoteChange: (stream: MediaStream | null) => void;
  // Whether the call is live (not an end screen): the page asks before leaving only then.
  onActiveChange: (active: boolean) => void;
  // Autoplay refused the remote sound: WebAudio then gets silence, so the recording would miss the patient.
  onSoundBlockedChange: (blocked: boolean) => void;
  // The room was ended here: the page refreshes the appointment's room view.
  onEnded: () => void;
  // Back to the method choice (after leaving, or from an end screen).
  onClose: () => void;
}

// The call side of "Sala Anamnys" in Sessão ao vivo (spec §4 provider): waiting notice with "Admitir", remote video
// large and self-view small, mic and camera, connection indicator (direta / via TURN), "Encerrar sala". The devices and
// the peer connection are released on every end of the story (ended, replaced, left, unmount).
export default function RoomCallPanel(props: Props) {
  const { appointmentId, roomId, ice, media, patientName, recording, onRemoteChange, onEnded, onClose } = props;
  const { onActiveChange, onSoundBlockedChange } = props;
  const { t } = useTranslation();
  const { state, phase, remote, patientLeft, admit, end, leave, retry, setRecording } = useProviderRoom({
    roomId,
    ice,
    localStream: media.stream,
  });
  const [micOn, setMicOn] = useState(true);
  const [camOn, setCamOn] = useState(true);
  const [confirmEnd, setConfirmEnd] = useState(false);
  const [ending, setEnding] = useState(false);
  const [admitting, setAdmitting] = useState(false);
  const [soundBlocked, setSoundBlocked] = useState(false);
  const remoteVideoRef = useRef<HTMLVideoElement>(null);
  const onSoundBlocked = useCallback(() => setSoundBlocked(true), []);
  const hasCamera = media.camera === "ok";

  // The recorder follows the patient's stream (a new one after every reconnection, null when gone). It skips a track
  // it already mixes, and the remote object changes when the stream gains a track, so both are dependencies.
  const remoteStream = remote?.stream ?? null;
  useEffect(() => {
    onRemoteChange(remoteStream);
  }, [remote, remoteStream, onRemoteChange]);
  useEffect(() => () => onRemoteChange(null), [onRemoteChange]);

  useEffect(() => {
    setRecording(recording);
  }, [recording, setRecording]);

  const active = callKeepsMedia(phase);
  useEffect(() => {
    if (!active) stopStream(media.stream);
    onActiveChange(active);
  }, [active, media.stream, onActiveChange]);
  useEffect(() => () => onActiveChange(false), [onActiveChange]);

  const inCallNow = phase === "in_call" || (state.peerPresent && phase === "reconnecting");
  const soundReallyBlocked = soundBlocked && inCallNow;
  useEffect(() => {
    onSoundBlockedChange(soundReallyBlocked);
  }, [soundReallyBlocked, onSoundBlockedChange]);
  useEffect(() => () => onSoundBlockedChange(false), [onSoundBlockedChange]);
  // A new remote stream gets its own autoplay attempt.
  useEffect(() => {
    setSoundBlocked(false);
  }, [remoteStream]);

  // "Sair da sala" closes the panel at once.
  useEffect(() => {
    if (phase === "left") onClose();
  }, [phase, onClose]);

  const toggleMic = () => {
    const next = !micOn;
    media.stream?.getAudioTracks().forEach((track) => (track.enabled = next));
    setMicOn(next);
  };
  const toggleCam = () => {
    const next = !camOn;
    media.stream?.getVideoTracks().forEach((track) => (track.enabled = next));
    setCamOn(next);
  };

  const doAdmit = async () => {
    setAdmitting(true);
    const status = await admit();
    setAdmitting(false);
    if (status === "ok") return;
    toast.error(
      t(status === "patient_not_waiting" || status === "not_open" ? `ownRoom.provider.admitErrors.${status}` : "ownRoom.provider.admitErrors.generic"),
    );
  };

  const doEnd = async () => {
    setEnding(true);
    const ok = await end();
    setEnding(false);
    setConfirmEnd(false);
    if (ok) {
      toast.success(t("ownRoom.provider.ended"));
      onEnded();
    } else {
      toast.error(t("ownRoom.provider.endFailed"));
    }
  };

  const enableSound = () => {
    remoteVideoRef.current
      ?.play()
      .then(() => setSoundBlocked(false))
      .catch(() => undefined);
  };

  const endScreen = (message: string, tone: "normal" | "error" = "normal") => (
    <section className="flex flex-col gap-4 rounded-radii-xl border border-outlineVariant bg-surfaceContainerLowest p-5 shadow-sm">
      <h2 className="text-title-md text-onSurface">{t("ownRoom.provider.title")}</h2>
      <p role="status" className={`text-body-md ${tone === "error" ? "text-error" : "text-onSurface"}`}>{message}</p>
      <div>
        <button type="button" onClick={onClose} className={secondaryButton}>{t("common.close")}</button>
      </div>
    </section>
  );

  switch (phase) {
    case "replaced":
      return endScreen(t("ownRoom.provider.replaced"));
    case "ended":
    case "revoked":
      return endScreen(t("ownRoom.provider.endedBody"));
    case "not_open":
      return endScreen(t("ownRoom.provider.notOpen"), "error");
    case "failed":
      return endScreen(t("ownRoom.provider.failed"), "error");
    case "left":
      return null;
  }

  const inCall = inCallNow;
  const problem = phase === "reconnecting" || phase === "connection_lost";
  const connectionLabel =
    state.relay === null
      ? t("ownRoom.provider.connection.checking")
      : state.relay
        ? t("ownRoom.provider.connection.relay")
        : t("ownRoom.provider.connection.direct");
  const controlClass = (on: boolean) =>
    `flex h-12 w-12 items-center justify-center rounded-full ${on ? "bg-white/15 text-white" : "bg-white text-black"} disabled:opacity-40`;

  return (
    <section
      aria-label={t("ownRoom.provider.title")}
      className="flex flex-col gap-3 rounded-radii-xl border border-outlineVariant bg-surfaceContainerLowest p-3 shadow-sm lg:sticky lg:top-4"
    >
      <div className="flex flex-wrap items-center justify-between gap-2 px-1">
        <h2 className="flex items-center gap-2 text-title-md text-onSurface">
          <Video size={18} className="text-primary" aria-hidden />
          {t("ownRoom.provider.title")}
        </h2>
        <div className="flex flex-wrap items-center gap-2">
          {recording && (
            <span className="flex items-center gap-1.5 rounded-full bg-errorContainer px-3 py-1 text-label-md text-onErrorContainer">
              <span aria-hidden className="h-2 w-2 rounded-full bg-current" />
              {t("ownRoom.provider.patientSeesRecording")}
            </span>
          )}
          <button type="button" onClick={leave} className="inline-flex items-center gap-1 text-label-md text-onSurfaceVariant hover:underline">
            <LogOut size={14} aria-hidden />
            {t("ownRoom.provider.leave")}
          </button>
        </div>
      </div>

      <div className="relative aspect-video w-full overflow-hidden rounded-radii-lg bg-black text-white">
        {inCall ? (
          <>
            <StreamVideo
              stream={remoteStream}
              label={t("ownRoom.provider.remoteView", { patient: patientName })}
              className="h-full w-full object-contain"
              videoRef={remoteVideoRef}
              onBlocked={onSoundBlocked}
            />
            {!remote?.hasVideo && (
              <div className="absolute inset-0 flex items-center justify-center">
                <span className="text-title-md text-white/80">{t("ownRoom.provider.noCamera")}</span>
              </div>
            )}
            {soundBlocked && (
              <div className="absolute inset-0 flex items-center justify-center bg-black/50">
                <button type="button" onClick={enableSound} className="rounded-radii-md bg-white px-5 py-3 text-label-lg text-black">
                  {t("ownRoom.provider.enableSound")}
                </button>
              </div>
            )}
            <div className="absolute inset-x-0 top-0 flex flex-wrap items-start justify-between gap-2 p-3">
              <span className="rounded-full bg-black/60 px-3 py-1 text-label-md">{patientName}</span>
              <span className="flex items-center gap-1.5 rounded-full bg-black/60 px-3 py-1 text-label-md" title={t("ownRoom.provider.connection.hint")}>
                {state.relay ? <ShieldCheck size={14} aria-hidden /> : <Wifi size={14} aria-hidden />}
                {connectionLabel}
              </span>
            </div>
          </>
        ) : (
          <div className="flex h-full w-full flex-col items-center justify-center gap-3 p-4 text-center">
            {phase === "waiting" && state.patientWaiting ? (
              <>
                <p role="status" aria-live="polite" className="text-title-md">
                  {t("ownRoom.provider.waiting", { patient: patientName })}
                </p>
                <button type="button" onClick={() => void doAdmit()} disabled={admitting} className="rounded-radii-md bg-white px-5 py-2 text-label-lg text-black disabled:opacity-60">
                  {t("ownRoom.provider.admit")}
                </button>
              </>
            ) : (
              <p role="status" aria-live="polite" className={`text-body-lg ${problem ? "text-white" : "text-white/85"}`}>
                {phase === "connecting"
                  ? t("ownRoom.provider.connecting")
                  : phase === "reconnecting"
                    ? t("ownRoom.call.reconnecting")
                    : phase === "connection_lost"
                      ? t("ownRoom.provider.connectionLost")
                      : patientLeft === "call"
                        ? t("ownRoom.provider.patientLeft")
                        : patientLeft === "waiting"
                          ? t("ownRoom.provider.patientLeftWaiting")
                          : t("ownRoom.provider.empty")}
              </p>
            )}
            {problem && (
              <button type="button" onClick={retry} className="rounded-radii-md bg-white px-4 py-2 text-label-lg text-black">
                {t("ownRoom.retry")}
              </button>
            )}
          </div>
        )}

        {inCall && phase === "reconnecting" && (
          <div role="alert" className="absolute inset-x-3 top-14 mx-auto flex max-w-sm flex-col items-center gap-2 rounded-radii-lg bg-black/80 p-4 text-center">
            <p className="text-body-md">{t("ownRoom.call.reconnecting")}</p>
            <button type="button" onClick={retry} className="rounded-radii-md bg-white px-4 py-2 text-label-lg text-black">
              {t("ownRoom.retry")}
            </button>
          </div>
        )}

        <div className="absolute bottom-3 right-3 aspect-video w-32 overflow-hidden rounded-radii-md border border-white/30 bg-neutral-800 sm:w-40">
          {hasCamera && camOn ? (
            <StreamVideo stream={media.stream} muted mirrored label={t("ownRoom.call.selfView")} className="h-full w-full object-cover" />
          ) : (
            <div className="flex h-full w-full items-center justify-center text-label-md text-white/80">{t("ownRoom.call.you")}</div>
          )}
        </div>
      </div>

      <div className="flex flex-wrap items-center justify-center gap-4 rounded-radii-lg bg-black px-4 py-3">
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
        <button
          type="button"
          onClick={() => setConfirmEnd(true)}
          className="inline-flex h-12 items-center gap-2 rounded-full bg-error px-5 text-label-lg text-onError"
        >
          <PhoneOff size={18} aria-hidden />
          {t("ownRoom.provider.end")}
        </button>
      </div>

      {!hasCamera && <p className="px-1 text-body-sm text-onSurfaceVariant">{t("ownRoom.provider.audioOnly")}</p>}
      {!micOn && <p className="px-1 text-body-sm text-onSurfaceVariant">{t("ownRoom.provider.micMutedNote")}</p>}

      {!inCall && (
        <div className="px-1">
          <RoomLinkActions appointmentId={appointmentId} compact />
        </div>
      )}

      <ConfirmDialog
        open={confirmEnd}
        onOpenChange={(open) => !open && !ending && setConfirmEnd(false)}
        title={t("ownRoom.provider.endTitle")}
        description={t("ownRoom.provider.endBody")}
        confirmLabel={t("ownRoom.provider.endConfirm")}
        destructive
        pending={ending}
        onConfirm={() => void doEnd()}
      />
    </section>
  );
}
