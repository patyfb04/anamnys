import { useEffect, useMemo, useReducer, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import type { RoomIce } from "@anamnys/shared/api/ownRoom";
import {
  checkRoomSupport,
  detectRoomBrowser,
  detectRoomPlatform,
  readRoomCapabilities,
} from "@anamnys/shared/lib/ownRoomBrowser";
import {
  acquireLocalMedia,
  createLevelMeter,
  devicesOf,
  playTestTone,
  stopStream,
  type LevelMeter,
  type LocalMedia,
} from "@anamnys/shared/lib/ownRoomMedia";
import { probeConnectivity, toRtcIceServers } from "@anamnys/shared/lib/ownRoomPeer";
import { initialPrejoinState, prejoinReducer, prejoinVerdict, type DeviceStatus } from "@anamnys/shared/lib/ownRoomPrejoin";
import { rememberDevices } from "@/lib/roomDevices";
import PermissionHelpBox from "./PermissionHelpBox";
import { primaryButton, secondaryButton } from "./RoomShell";
import StreamVideo from "./StreamVideo";

interface Props {
  roomId: string;
  ice: RoomIce;
  media: LocalMedia | null;
  // The page owns the stream (it carries it into the call and stops it); this step only asks for it.
  onMedia: (media: LocalMedia) => void;
  onContinue: () => void;
}

const CAMERA_TEXT: Record<DeviceStatus, string> = {
  pending: "ownRoom.check.asking",
  ok: "ownRoom.check.cameraOk",
  denied: "ownRoom.check.cameraDenied",
  not_found: "ownRoom.check.cameraMissing",
  failed: "ownRoom.check.cameraFailed",
};

const MIC_TEXT: Record<DeviceStatus, string> = {
  pending: "ownRoom.check.asking",
  ok: "ownRoom.check.micHint",
  denied: "ownRoom.check.micDenied",
  not_found: "ownRoom.check.micMissing",
  failed: "ownRoom.check.micFailed",
};

// The pre-join check (spec §1): unsupported-browser notice, camera preview, microphone level, speaker test tone and the
// connectivity test against our TURN. No microphone: cannot enter. Camera refused or broken: audio-only, with a notice.
export default function PrejoinCheck({ roomId, ice, media, onMedia, onContinue }: Props) {
  const { t } = useTranslation();
  const [support] = useState(() => checkRoomSupport(readRoomCapabilities()));
  const [state, dispatch] = useReducer(prejoinReducer, initialPrejoinState, (s) =>
    prejoinReducer(s, { type: "support", supported: support.supported }),
  );
  const ua = typeof navigator === "undefined" ? "" : navigator.userAgent;
  const hints = useMemo(() => ({ maxTouchPoints: typeof navigator === "undefined" ? 0 : navigator.maxTouchPoints }), []);
  const browser = useMemo(() => detectRoomBrowser(ua, hints), [ua, hints]);
  const platform = useMemo(() => detectRoomPlatform(ua, hints), [ua, hints]);
  const [request, setRequest] = useState(0);
  const [playing, setPlaying] = useState(false);
  const barRef = useRef<HTMLDivElement>(null);
  const meterRef = useRef<LevelMeter | null>(null);
  const [meterRunning, setMeterRunning] = useState(true);
  const onMediaRef = useRef(onMedia);

  useEffect(() => {
    onMediaRef.current = onMedia;
  }, [onMedia]);

  // Asks for the devices (again on "Tentar de novo").
  useEffect(() => {
    if (!support.supported) return;
    let cancelled = false;
    dispatch({ type: "media_requested" });
    void acquireLocalMedia().then((m) => {
      if (cancelled) {
        stopStream(m.stream);
        return;
      }
      onMediaRef.current(m);
      dispatch({ type: "media", mic: m.mic, camera: m.camera });
    });
    return () => {
      cancelled = true;
    };
  }, [support.supported, request]);

  // The microphone level, drawn straight on the bar (no re-render per frame).
  // A context started outside a tap can stay suspended (reload, iOS): then the bar cannot move, so a tap anywhere on the
  // check (or the hint button, or the test tone) resumes it.
  const stream = media?.stream ?? null;
  useEffect(() => {
    if (!stream || !support.levelMeter) return;
    const meter = createLevelMeter(
      stream,
      (level) => {
        if (barRef.current) barRef.current.style.width = `${Math.round(level * 100)}%`;
      },
      setMeterRunning,
    );
    meterRef.current = meter;
    return () => {
      meterRef.current = null;
      meter?.stop();
    };
  }, [stream, support.levelMeter]);
  const resumeMeter = () => void meterRef.current?.resume();

  // The connectivity test, once per set of ICE servers.
  useEffect(() => {
    if (!support.supported) return;
    let cancelled = false;
    dispatch({ type: "connectivity_started" });
    probeConnectivity(toRtcIceServers(ice.iceServers))
      .then((r) => !cancelled && dispatch({ type: "connectivity", result: r.relay ? "relay" : "no_relay" }))
      .catch(() => !cancelled && dispatch({ type: "connectivity", result: "failed" }));
    return () => {
      cancelled = true;
    };
  }, [ice, support.supported]);

  const verdict = prejoinVerdict(state);

  // The devices this check ends with are remembered for a fast rejoin to this room (spec 2026-11-26 §2).
  const proceed = () => {
    rememberDevices(roomId, devicesOf(stream, verdict.audioOnly));
    onContinue();
  };

  const testSpeaker = async () => {
    resumeMeter();
    setPlaying(true);
    try {
      await playTestTone();
      dispatch({ type: "speaker_played" });
    } finally {
      setPlaying(false);
    }
  };

  if (!support.supported) {
    return (
      <div className="mt-4 flex flex-col gap-3" role="alert">
        <h2 className="text-title-md text-onSurface">{t("ownRoom.check.unsupported.title")}</h2>
        <p className="text-body-md text-onSurface">{t(`ownRoom.check.unsupported.recommend.${platform}`)}</p>
        <p className="text-body-md text-onSurfaceVariant">{t("ownRoom.check.unsupported.inApp")}</p>
      </div>
    );
  }

  const cameraOk = state.camera === "ok";
  const devicesNeedRetry = state.mic !== "pending" && (state.mic !== "ok" || state.camera !== "ok");

  return (
    <div className="mt-4 flex flex-col gap-5" onPointerDown={resumeMeter}>
      <p className="text-body-md text-onSurfaceVariant">{t("ownRoom.check.intro")}</p>

      <section aria-labelledby="room-check-camera" className="flex flex-col gap-2">
        <h2 id="room-check-camera" className="text-title-sm text-onSurface">{t("ownRoom.check.camera")}</h2>
        <div className="aspect-video w-full overflow-hidden rounded-radii-lg bg-inverseSurface flex items-center justify-center">
          {cameraOk ? (
            <StreamVideo stream={stream} muted mirrored label={t("ownRoom.check.preview")} className="h-full w-full object-cover" />
          ) : (
            <span className="text-body-md text-inverseOnSurface">{t("ownRoom.check.noPreview")}</span>
          )}
        </div>
        <p role="status" className={`text-body-md ${state.camera === "ok" || state.camera === "pending" ? "text-onSurfaceVariant" : "text-error"}`}>
          {t(state.camera === "pending" && state.mic !== "pending" ? "ownRoom.check.cameraUnknown" : CAMERA_TEXT[state.camera])}
        </p>
      </section>

      <section aria-labelledby="room-check-mic" className="flex flex-col gap-2">
        <h2 id="room-check-mic" className="text-title-sm text-onSurface">{t("ownRoom.check.mic")}</h2>
        {state.mic === "ok" && support.levelMeter && (
          <div
            role="meter"
            aria-label={t("ownRoom.check.micLevel")}
            aria-valuemin={0}
            aria-valuemax={100}
            className="h-3 w-full overflow-hidden rounded-full bg-surfaceContainerHigh"
          >
            <div ref={barRef} className="h-full w-0 bg-primary transition-[width] duration-75" />
          </div>
        )}
        {state.mic === "ok" && support.levelMeter && !meterRunning ? (
          <div>
            <button type="button" onClick={resumeMeter} className={secondaryButton}>
              {t("ownRoom.check.micTapToTest")}
            </button>
          </div>
        ) : (
          <p role="status" className={`text-body-md ${state.mic === "ok" || state.mic === "pending" ? "text-onSurfaceVariant" : "text-error"}`}>
            {t(MIC_TEXT[state.mic])}
          </p>
        )}
      </section>

      {support.levelMeter && (
        <section aria-labelledby="room-check-speaker" className="flex flex-col gap-2">
          <h2 id="room-check-speaker" className="text-title-sm text-onSurface">{t("ownRoom.check.speaker")}</h2>
          <div>
            <button type="button" onClick={testSpeaker} disabled={playing} className={secondaryButton}>
              {playing ? t("ownRoom.check.speakerPlaying") : t("ownRoom.check.speakerTest")}
            </button>
          </div>
          <p className="text-body-sm text-onSurfaceVariant">{t("ownRoom.check.speakerHint")}</p>
        </section>
      )}

      <section aria-labelledby="room-check-connection" className="flex flex-col gap-2">
        <h2 id="room-check-connection" className="text-title-sm text-onSurface">{t("ownRoom.check.connection")}</h2>
        <p role="status" className={`text-body-md ${state.connectivity === "no_relay" || state.connectivity === "failed" ? "text-error" : "text-onSurfaceVariant"}`}>
          {t(`ownRoom.check.connectivity.${state.connectivity}`)}
        </p>
      </section>

      {verdict.showPermissionHelp && <PermissionHelpBox browser={browser} />}

      {verdict.audioOnly && (
        <p role="status" className="rounded-radii-md bg-secondaryContainer px-3 py-2 text-body-md text-onSecondaryContainer">
          {t("ownRoom.check.audioOnly")}
        </p>
      )}

      <div className="flex flex-col gap-3 sm:flex-row">
        <button type="button" onClick={proceed} disabled={!verdict.canEnter} className={primaryButton}>
          {verdict.audioOnly ? t("ownRoom.check.continueAudioOnly") : t("ownRoom.check.continue")}
        </button>
        {devicesNeedRetry && (
          <button type="button" onClick={() => setRequest((n) => n + 1)} className={secondaryButton}>
            {t("ownRoom.check.tryAgain")}
          </button>
        )}
      </div>
    </div>
  );
}
