import { useEffect, useMemo, useReducer, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import type { RoomIce } from "@anamnys/shared/api/ownRoom";
import { checkRoomSupport, detectRoomBrowser, permissionHelp, readRoomCapabilities } from "@anamnys/shared/lib/ownRoomBrowser";
import {
  acquireLocalMedia,
  createLevelMeter,
  playTestTone,
  stopStream,
  type LevelMeter,
  type LocalMedia,
} from "@anamnys/shared/lib/ownRoomMedia";
import { probeConnectivity, toRtcIceServers } from "@anamnys/shared/lib/ownRoomPeer";
import { initialPrejoinState, prejoinReducer, prejoinVerdict, type DeviceStatus } from "@anamnys/shared/lib/ownRoomPrejoin";
import StreamVideo from "./StreamVideo";
import { primaryButton, secondaryButton } from "./roomStyles";

interface Props {
  ice: RoomIce;
  media: LocalMedia | null;
  // The page owns the stream (it carries it into the call and stops it); this step only asks for it.
  onMedia: (media: LocalMedia) => void;
  onContinue: () => void;
  onCancel: () => void;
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

// The provider's pre-join check (spec §1, the same shared state machine as the patient's): camera preview, microphone
// level, speaker tone, connectivity test against our TURN, unsupported-browser notice and the per-browser unblock steps.
// No microphone: cannot enter. Camera refused or broken: audio-only.
export default function RoomPrejoin({ ice, media, onMedia, onContinue, onCancel }: Props) {
  const { t } = useTranslation();
  const [support] = useState(() => checkRoomSupport(readRoomCapabilities()));
  const [state, dispatch] = useReducer(prejoinReducer, initialPrejoinState, (s) =>
    prejoinReducer(s, { type: "support", supported: support.supported }),
  );
  const browser = useMemo(
    () => detectRoomBrowser(typeof navigator === "undefined" ? "" : navigator.userAgent, {
      maxTouchPoints: typeof navigator === "undefined" ? 0 : navigator.maxTouchPoints,
    }),
    [],
  );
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
      <div className="flex flex-col gap-3" role="alert">
        <h3 className="text-title-md text-onSurface">{t("ownRoom.check.unsupported.title")}</h3>
        <p className="text-body-md text-onSurface">{t("ownRoom.check.unsupported.recommend.desktop")}</p>
        <div>
          <button type="button" onClick={onCancel} className={secondaryButton}>{t("common.cancel")}</button>
        </div>
      </div>
    );
  }

  const help = permissionHelp(browser);
  const devicesNeedRetry = state.mic !== "pending" && (state.mic !== "ok" || state.camera !== "ok");

  return (
    <div className="flex flex-col gap-4" onPointerDown={resumeMeter}>
      <p className="text-body-md text-onSurfaceVariant">{t("ownRoom.provider.checkIntro")}</p>

      <div className="aspect-video w-full overflow-hidden rounded-radii-lg bg-inverseSurface flex items-center justify-center">
        {state.camera === "ok" ? (
          <StreamVideo stream={stream} muted mirrored label={t("ownRoom.check.preview")} className="h-full w-full object-cover" />
        ) : (
          <span className="text-body-md text-inverseOnSurface">{t("ownRoom.check.noPreview")}</span>
        )}
      </div>
      <p role="status" className={`text-body-md ${state.camera === "ok" || state.camera === "pending" ? "text-onSurfaceVariant" : "text-error"}`}>
        {t(state.camera === "pending" && state.mic !== "pending" ? "ownRoom.check.cameraUnknown" : CAMERA_TEXT[state.camera])}
      </p>

      <section aria-labelledby="provider-room-mic" className="flex flex-col gap-2">
        <h3 id="provider-room-mic" className="text-title-sm text-onSurface">{t("ownRoom.check.mic")}</h3>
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
            <button type="button" onClick={resumeMeter} className={secondaryButton}>{t("ownRoom.provider.micClickToTest")}</button>
          </div>
        ) : (
          <p role="status" className={`text-body-md ${state.mic === "ok" || state.mic === "pending" ? "text-onSurfaceVariant" : "text-error"}`}>
            {t(MIC_TEXT[state.mic])}
          </p>
        )}
      </section>

      {support.levelMeter && (
        <section aria-labelledby="provider-room-speaker" className="flex flex-wrap items-center gap-3">
          <h3 id="provider-room-speaker" className="text-title-sm text-onSurface">{t("ownRoom.check.speaker")}</h3>
          <button type="button" onClick={testSpeaker} disabled={playing} className={secondaryButton}>
            {playing ? t("ownRoom.check.speakerPlaying") : t("ownRoom.check.speakerTest")}
          </button>
          <p className="w-full text-body-sm text-onSurfaceVariant">{t("ownRoom.check.speakerHint")}</p>
        </section>
      )}

      <section aria-labelledby="provider-room-connection" className="flex flex-col gap-1">
        <h3 id="provider-room-connection" className="text-title-sm text-onSurface">{t("ownRoom.check.connection")}</h3>
        <p role="status" className={`text-body-md ${state.connectivity === "no_relay" || state.connectivity === "failed" ? "text-error" : "text-onSurfaceVariant"}`}>
          {t(`ownRoom.check.connectivity.${state.connectivity}`)}
        </p>
      </section>

      {verdict.showPermissionHelp && (
        <section aria-labelledby="provider-room-help" className="rounded-radii-lg border border-outlineVariant bg-surfaceContainerLow p-4">
          <h3 id="provider-room-help" className="text-title-sm text-onSurface">{t(help.titleKey)}</h3>
          <ol className="mt-2 list-decimal pl-5 flex flex-col gap-1 text-body-md text-onSurface">
            {/* The last step of every browser's help is the patient's "reload and enter by the link". */}
            {help.stepKeys.map((key, i) => (
              <li key={key}>{t(i === help.stepKeys.length - 1 ? "ownRoom.provider.permissionHelpLast" : key)}</li>
            ))}
          </ol>
        </section>
      )}

      {verdict.audioOnly && (
        <p role="status" className="rounded-radii-md bg-secondaryContainer px-3 py-2 text-body-md text-onSecondaryContainer">
          {t("ownRoom.check.audioOnly")}
        </p>
      )}

      <div className="flex flex-wrap gap-3">
        <button type="button" onClick={onContinue} disabled={!verdict.canEnter} className={primaryButton}>
          {verdict.audioOnly ? t("ownRoom.provider.enterAudioOnly") : t("ownRoom.provider.enter")}
        </button>
        {devicesNeedRetry && (
          <button type="button" onClick={() => setRequest((n) => n + 1)} className={secondaryButton}>
            {t("ownRoom.check.tryAgain")}
          </button>
        )}
        <button type="button" onClick={onCancel} className={secondaryButton}>{t("common.cancel")}</button>
      </div>
    </div>
  );
}
