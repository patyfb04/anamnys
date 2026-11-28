import { useCallback, useEffect, useRef, useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { ExternalLink, LogOut, Mic, MicOff, MonitorSpeaker, PhoneOff, ScreenShare, ShieldCheck, Undo2, Video, VideoOff, Wifi } from "lucide-react";
import type { RoomIce } from "@anamnys/shared/api/ownRoom";
import { callKeepsMedia } from "@anamnys/shared/lib/ownRoomCall";
import { stopStream, type LocalMedia } from "@anamnys/shared/lib/ownRoomMedia";
import { toast } from "@anamnys/shared/ui/Toaster";
import {
  AlertDialog,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@anamnys/shared/ui/alert-dialog";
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
  // F-43: the session goes on in an external tool (the room stays open as a backup).
  external: boolean;
  // "Capturar a aba da chamada" is offered (the browser can capture a tab's audio).
  canCaptureTab: boolean;
  // A choice in the F-43 dialog: switches the recording (or the method selection). Called from the click itself, so a
  // tab-share picker keeps the click's activation.
  onMoveExternal: (target: ExternalTarget) => void;
  // "Voltar para a sala": the recording (or the method selection) goes back to the room.
  onBackToRoom: () => void;
  // The call's mic button: the recording mutes the provider's microphone too.
  onMicMutedChange: (muted: boolean) => void;
  // Beside the call controls while a session recording runs ("Marcar este momento", F-42).
  extraControls?: ReactNode;
}

export type ExternalTarget = "online_capture" | "online_speaker";

// The call side of "Sala Anamnys" in Sessão ao vivo (spec §4 provider): waiting notice with "Admitir", remote video
// large and self-view small, mic, camera and "Só áudio", connection indicator (direta / via TURN), "Encerrar sala", and
// the F-43 way out to the provider's usual tool (spec 2026-11-26 §6). The devices and the peer connection are released
// on every end of the story (ended, replaced, left, unmount).
export default function RoomCallPanel(props: Props) {
  const { appointmentId, roomId, ice, media, patientName, recording, onRemoteChange, onEnded, onClose } = props;
  const { onActiveChange, onSoundBlockedChange, external, canCaptureTab, onMoveExternal, onBackToRoom, onMicMutedChange, extraControls } = props;
  const { t } = useTranslation();
  const room = useProviderRoom({ roomId, ice, localStream: media.stream });
  const { state, phase, remote, patientLeft, admit, end, leave, retry, setRecording, moveToExternal } = room;
  const { audioOnly, setAudioOnly, setCameraOff, videoPausedAuto, remoteVideo } = room;
  const [micOn, setMicOn] = useState(true);
  const [camOn, setCamOn] = useState(true);
  const [externalChoice, setExternalChoice] = useState(false);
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

  // The mute leaves with the panel: the recording gets the microphone back.
  useEffect(() => () => onMicMutedChange(false), [onMicMutedChange]);

  const toggleMic = () => {
    const next = !micOn;
    media.stream?.getAudioTracks().forEach((track) => (track.enabled = next));
    setMicOn(next);
    onMicMutedChange(!next);
  };
  const toggleCam = () => {
    const next = !camOn;
    media.stream?.getVideoTracks().forEach((track) => (track.enabled = next));
    setCamOn(next);
    setCameraOff(!next);
  };

  // F-43: the recording (or the method) moves first, from this click (a tab-share picker needs its activation); the page
  // then sets `external`, which tells the patient (true or false, also when the page changes it itself, e.g. a switch back
  // to the room from the recording panel). The call stays.
  const chooseExternal = (target: ExternalTarget) => {
    setExternalChoice(false);
    onMoveExternal(target);
  };
  useEffect(() => {
    moveToExternal(external);
  }, [external, moveToExternal]);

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
      className="flex flex-col gap-3 rounded-radii-xl border border-outlineVariant bg-surfaceContainerLowest p-3 shadow-sm"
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
            {remoteVideo ? (
              // Paused by the patient (connection or "Só áudio"): the frozen picture is covered by the name tile.
              <div className="absolute inset-0 flex flex-col items-center justify-center gap-2 bg-neutral-900 p-4 text-center">
                <span className="text-title-md text-white">{patientName}</span>
                <span role="status" className="text-body-md text-white/80">
                  {remoteVideo.automatic
                    ? t("ownRoom.provider.remoteVideoPausedAuto", { name: patientName })
                    : t("ownRoom.provider.remoteAudioOnly", { name: patientName })}
                </span>
              </div>
            ) : (
              !remote?.hasVideo && (
                <div className="absolute inset-0 flex items-center justify-center">
                  <span className="text-title-md text-white/80">{t("ownRoom.provider.noCamera")}</span>
                </div>
              )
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

        {inCall && videoPausedAuto && phase !== "reconnecting" && (
          <p role="status" className="absolute inset-x-3 top-14 mx-auto max-w-sm rounded-radii-lg bg-black/80 p-3 text-center text-body-md">
            {t("ownRoom.call.videoPausedAuto")}
          </p>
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
        {hasCamera && (
          <button
            type="button"
            onClick={() => setAudioOnly(!audioOnly)}
            aria-pressed={audioOnly}
            className={`h-12 rounded-full px-4 text-label-lg ${audioOnly ? "bg-white text-black" : "bg-white/15 text-white"}`}
          >
            {t("ownRoom.call.audioOnly")}
          </button>
        )}
        {extraControls}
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

      {/* F-43: always in view while the patient is in the call, not inside a menu. "Voltar para a sala" stays while
          external, also after the patient left. */}
      {external ? (
        <div role="status" className="flex flex-wrap items-center justify-between gap-3 rounded-radii-lg bg-secondaryContainer px-3 py-2">
          <span className="text-body-md text-onSecondaryContainer">{t("ownRoom.provider.external.active")}</span>
          <button type="button" onClick={onBackToRoom} className={secondaryButton}>
            <Undo2 size={16} aria-hidden />
            {t("ownRoom.provider.external.back")}
          </button>
        </div>
      ) : (
        inCall && (
          <div className="px-1">
            <button
              type="button"
              onClick={() => setExternalChoice(true)}
              className="inline-flex items-center gap-2 text-label-lg text-primary hover:underline"
            >
              <ExternalLink size={16} aria-hidden />
              {t("ownRoom.provider.external.open")}
            </button>
          </div>
        )
      )}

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

      <AlertDialog open={externalChoice} onOpenChange={(open) => !open && setExternalChoice(false)}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>{t("ownRoom.provider.external.open")}</AlertDialogTitle>
            <AlertDialogDescription>{t("ownRoom.provider.external.body")}</AlertDialogDescription>
          </AlertDialogHeader>
          <div className="flex flex-col gap-2">
            {canCaptureTab && (
              <button type="button" onClick={() => chooseExternal("online_capture")} className={secondaryButton}>
                <ScreenShare size={16} aria-hidden />
                {t("ownRoom.provider.external.capture")}
              </button>
            )}
            <button type="button" onClick={() => chooseExternal("online_speaker")} className={secondaryButton}>
              <MonitorSpeaker size={16} aria-hidden />
              {t("ownRoom.provider.external.speaker")}
            </button>
          </div>
          <AlertDialogFooter>
            <AlertDialogCancel>{t("common.cancel")}</AlertDialogCancel>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </section>
  );
}
