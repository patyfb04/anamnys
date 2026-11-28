import { useCallback, useEffect, useRef, useState, type FormEvent } from "react";
import { createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { ApiError } from "@anamnys/shared/api/client";
import {
  conflictOf,
  publicRoomApi,
  remainingAttemptsOf,
  type PublicRoomView,
  type RoomIce,
  type RoomState,
} from "@anamnys/shared/api/ownRoom";
import { acquireRememberedMedia, stopStream, type LocalMedia } from "@anamnys/shared/lib/ownRoomMedia";
import { recallDevices } from "@/lib/roomDevices";
import { fieldClass, isDeadLink } from "@/components/consent/consentHelpers";
import GuidanceStep from "@/components/room/GuidanceStep";
import PrejoinCheck from "@/components/room/PrejoinCheck";
import RoomCall from "@/components/room/RoomCall";
import RoomShell, { primaryButton, secondaryButton } from "@/components/room/RoomShell";

// The patient's own-room link (design/specs/2026-11-21-own-room-call-design.md §4, §5). Public, outside the
// authenticated `_app` layout: the e-mailed token is the only credential until the date of birth is verified, then the
// HttpOnly room cookie. Steps: birth date → pre-join check → guidance → waiting room → call → "Sessão encerrada". Plain
// state and direct calls (no query cache for the token); the date of birth is sent once and never shown again or logged.
export const Route = createFileRoute("/sala/$token")({ component: RoomPage });

type ClosedState = Exclude<RoomState, "open">;

type Step =
  | { kind: "loading" }
  | { kind: "dead" }
  | { kind: "error" }
  | { kind: "closed"; state: ClosedState; opensAt: string | null }
  | { kind: "verify" }
  | { kind: "rejoin" }
  | { kind: "check" }
  | { kind: "guidance" }
  | { kind: "room" };

// The page reloads itself when the room opens, if that is close enough to wait for.
const AUTO_REFRESH_LIMIT_MS = 6 * 60 * 60 * 1000;

function RoomPage() {
  const { token } = Route.useParams();
  const { t, i18n } = useTranslation();
  const [load, setLoad] = useState(0);
  const [step, setStep] = useState<Step>({ kind: "loading" });
  const [view, setView] = useState<PublicRoomView | null>(null);
  const [roomId, setRoomId] = useState<string | null>(null);
  const [ice, setIce] = useState<RoomIce | null>(null);
  const [media, setMedia] = useState<LocalMedia | null>(null);
  const mediaRef = useRef<LocalMedia | null>(null);
  // A returning patient (fast rejoin, or "Verificar câmera e microfone" during a reconnection) already saw the guidance:
  // the check leads straight back into the room.
  const [skipGuidance, setSkipGuidance] = useState(false);

  // The page owns the devices: a new set replaces (and releases) the old one, and leaving the page releases them.
  const replaceMedia = useCallback((next: LocalMedia | null) => {
    const previous = mediaRef.current;
    if (previous?.stream && previous.stream !== next?.stream) stopStream(previous.stream);
    mediaRef.current = next;
    setMedia(next);
  }, []);

  useEffect(() => () => stopStream(mediaRef.current?.stream), []);

  // A 409 carries the room's state; 410 is a dead link; anything else is transient.
  const handleFailure = useCallback((e: unknown) => {
    if (isDeadLink(e)) {
      setStep({ kind: "dead" });
      return;
    }
    const conflict = e instanceof ApiError && e.status === 409 ? conflictOf(e.body) : null;
    if (conflict && conflict.state !== "open") setStep({ kind: "closed", state: conflict.state, opensAt: conflict.opensAt });
    else setStep({ kind: "error" });
  }, []);

  useEffect(() => {
    let active = true;
    setStep({ kind: "loading" });
    publicRoomApi
      .view(token)
      .then(async (v) => {
        if (!active) return;
        setView(v);
        if (v.state !== "open") {
          setStep({ kind: "closed", state: v.state, opensAt: v.opensAt });
          return;
        }
        if (!v.roomId) {
          setStep({ kind: "verify" });
          return;
        }
        // This link's room cookie is still valid (a reload): no birth date again, straight to the check, or, for a
        // patient already admitted (returning), straight back into the call with the remembered devices.
        setRoomId(v.roomId);
        try {
          const loaded = await publicRoomApi.ice(token);
          if (!active) return;
          setIce(loaded);
          setSkipGuidance(v.returning === true);
          setStep({ kind: v.returning ? "rejoin" : "check" });
        } catch (e) {
          if (!active) return;
          if (e instanceof ApiError && e.status === 401) setStep({ kind: "verify" });
          else handleFailure(e);
        }
      })
      .catch((e) => active && setStep(isDeadLink(e) ? { kind: "dead" } : { kind: "error" }));
    return () => {
      active = false;
    };
  }, [token, load, handleFailure]);

  // Not open yet: look again shortly after the opening time.
  useEffect(() => {
    if (step.kind !== "closed" || step.state !== "not_yet_open" || !step.opensAt) return;
    const wait = Date.parse(step.opensAt) - Date.now() + 2000;
    if (!(wait < AUTO_REFRESH_LIMIT_MS)) return;
    const timer = setTimeout(() => setLoad((n) => n + 1), Math.max(wait, 5000));
    return () => clearTimeout(timer);
  }, [step]);

  const restart = useCallback(() => {
    replaceMedia(null);
    setRoomId(null);
    setIce(null);
    setSkipGuidance(false);
    setLoad((n) => n + 1);
  }, [replaceMedia]);

  // Back to the full check from the rejoin or a reconnecting call, then straight into the room.
  const checkDevices = useCallback(() => {
    replaceMedia(null);
    setSkipGuidance(true);
    setStep({ kind: "check" });
  }, [replaceMedia]);

  const onVerified = async (id: string): Promise<void> => {
    setRoomId(id);
    try {
      setIce(await publicRoomApi.ice(token));
      setStep({ kind: "check" });
    } catch (e) {
      handleFailure(e);
      return;
    }
    // With the cookie now set, the view also tells whether the recording consent is pending (best effort).
    publicRoomApi
      .view(token)
      .then(setView)
      .catch(() => undefined);
  };

  const title = t("ownRoom.title");
  const subtitle = view ? t("ownRoom.withProvider", { provider: view.providerName }) : undefined;

  switch (step.kind) {
    case "loading":
      return (
        <RoomShell title={title}>
          <p role="status" className="mt-3 text-body-md text-onSurfaceVariant">{t("ownRoom.loading")}</p>
        </RoomShell>
      );
    case "dead":
      return (
        <RoomShell title={title}>
          <p role="status" className="mt-3 text-body-md text-error">{t("ownRoom.dead")}</p>
        </RoomShell>
      );
    case "error":
      return (
        <RoomShell title={title} subtitle={subtitle}>
          <p role="alert" className="mt-3 text-body-md text-error">{t("ownRoom.loadFailed")}</p>
          <div className="mt-4">
            <button type="button" onClick={restart} className={primaryButton}>{t("ownRoom.retry")}</button>
          </div>
        </RoomShell>
      );
    case "closed":
      return (
        <RoomShell title={title} subtitle={subtitle}>
          <ClosedNotice state={step.state} opensAt={step.opensAt} locale={i18n.language} onRefresh={restart} />
        </RoomShell>
      );
    case "verify":
      return (
        <RoomShell title={title} subtitle={subtitle}>
          <BirthDateForm token={token} onVerified={onVerified} onFailure={handleFailure} />
        </RoomShell>
      );
    case "rejoin":
      return (
        <RoomShell title={t("ownRoom.rejoin.title")} subtitle={subtitle}>
          {roomId && (
            <RejoinStep
              roomId={roomId}
              onMedia={(m) => {
                replaceMedia(m);
                setStep({ kind: "room" });
              }}
              onCheck={checkDevices}
            />
          )}
        </RoomShell>
      );
    case "check":
      return (
        <RoomShell title={t("ownRoom.check.title")} subtitle={subtitle}>
          {ice && roomId && (
            <PrejoinCheck
              roomId={roomId}
              ice={ice}
              media={media}
              onMedia={replaceMedia}
              onContinue={() => setStep({ kind: skipGuidance ? "room" : "guidance" })}
            />
          )}
        </RoomShell>
      );
    case "guidance":
      return (
        <RoomShell title={t("ownRoom.guidance.title")} subtitle={subtitle}>
          <GuidanceStep onContinue={() => setStep({ kind: "room" })} />
        </RoomShell>
      );
    case "room":
      if (!roomId || !ice || !media || !view) return null;
      return (
        <RoomCall
          token={token}
          roomId={roomId}
          ice={ice}
          media={media}
          providerName={view.providerName}
          consentPending={view.recordingConsentPending === true}
          onRestart={restart}
          onRejoin={() => {
            replaceMedia(null);
            setStep({ kind: "check" });
          }}
          onCheckDevices={checkDevices}
        />
      );
  }
}

// The fast rejoin (spec 2026-11-26 §2): the devices remembered for this room, no check and no guidance. Nothing
// remembered, or the devices cannot be opened (permission revoked, device gone): the full check instead.
function RejoinStep({ roomId, onMedia, onCheck }: { roomId: string; onMedia: (media: LocalMedia) => void; onCheck: () => void }) {
  const { t } = useTranslation();
  const onMediaRef = useRef(onMedia);
  const onCheckRef = useRef(onCheck);

  useEffect(() => {
    onMediaRef.current = onMedia;
    onCheckRef.current = onCheck;
  }, [onMedia, onCheck]);

  useEffect(() => {
    let cancelled = false;
    const remembered = recallDevices(roomId);
    if (!remembered) {
      onCheckRef.current();
      return;
    }
    void acquireRememberedMedia(remembered).then((m) => {
      if (cancelled) {
        stopStream(m?.stream);
        return;
      }
      if (m) onMediaRef.current(m);
      else onCheckRef.current();
    });
    return () => {
      cancelled = true;
    };
  }, [roomId]);

  return (
    <div className="mt-3 flex flex-col gap-4">
      <p role="status" aria-live="polite" className="text-body-md text-onSurfaceVariant">{t("ownRoom.loading")}</p>
      <div>
        <button type="button" onClick={onCheck} className="text-label-lg text-primary underline underline-offset-2">
          {t("ownRoom.rejoin.check")}
        </button>
      </div>
    </div>
  );
}

function ClosedNotice({
  state,
  opensAt,
  locale,
  onRefresh,
}: {
  state: ClosedState;
  opensAt: string | null;
  locale: string;
  onRefresh: () => void;
}) {
  const { t } = useTranslation();
  if (state === "not_yet_open") {
    const when = opensAt
      ? new Intl.DateTimeFormat(locale, { weekday: "short", day: "numeric", month: "short", hour: "2-digit", minute: "2-digit" }).format(
          new Date(opensAt),
        )
      : null;
    return (
      <>
        <p role="status" className="mt-3 text-body-md text-onSurface">{t("ownRoom.closed.notYetOpen")}</p>
        {when && <p className="mt-1 text-body-md text-onSurfaceVariant">{t("ownRoom.closed.opensAt", { when })}</p>}
        <div className="mt-4">
          <button type="button" onClick={onRefresh} className={secondaryButton}>{t("ownRoom.closed.refresh")}</button>
        </div>
      </>
    );
  }
  return (
    <p role="status" className="mt-3 text-body-md text-error">
      {state === "blocked" ? t("ownRoom.closed.blocked") : t("ownRoom.closed.expired")}
    </p>
  );
}

function BirthDateForm({
  token,
  onVerified,
  onFailure,
}: {
  token: string;
  onVerified: (roomId: string) => Promise<void>;
  onFailure: (e: unknown) => void;
}) {
  const { t } = useTranslation();
  const [birthDate, setBirthDate] = useState("");
  const [submitting, setSubmitting] = useState(false);
  const [failure, setFailure] = useState<{ code: string; remaining: number | null } | null>(null);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (!birthDate || submitting) return;
    setSubmitting(true);
    setFailure(null);
    try {
      const { roomId } = await publicRoomApi.verify(token, birthDate);
      setBirthDate("");
      await onVerified(roomId);
    } catch (err) {
      if (err instanceof ApiError && err.status === 400) {
        setFailure({ code: err.code ?? "unknown", remaining: remainingAttemptsOf(err.body) });
      } else if (err instanceof ApiError && (err.status === 409 || err.status === 410 || err.status === 404)) {
        onFailure(err);
      } else {
        setFailure({ code: "unknown", remaining: null });
      }
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <form onSubmit={submit} className="mt-4 flex flex-col gap-4">
      <p className="text-body-md text-onSurfaceVariant">{t("ownRoom.verify.intro")}</p>
      <div className="flex flex-col gap-1 text-label-md text-onSurfaceVariant">
        <label htmlFor="room-birth-date">{t("ownRoom.verify.birthDate")}</label>
        <input
          id="room-birth-date"
          aria-describedby="room-birth-date-hint"
          type="date"
          required
          value={birthDate}
          onChange={(e) => setBirthDate(e.target.value)}
          autoComplete="off"
          className={fieldClass}
        />
        <span id="room-birth-date-hint" className="text-body-sm">{t("ownRoom.verify.birthDateHint")}</span>
      </div>
      {failure && (
        <div role="alert" className="text-body-md text-error">
          <p>{t(`ownRoom.verify.errors.${failure.code}`, { defaultValue: t("ownRoom.verify.errors.unknown") })}</p>
          {failure.remaining !== null && <p>{t("ownRoom.verify.errors.remaining", { count: failure.remaining })}</p>}
        </div>
      )}
      <div>
        <button type="submit" disabled={!birthDate || submitting} className={primaryButton}>
          {submitting ? t("ownRoom.verify.submitting") : t("ownRoom.verify.submit")}
        </button>
      </div>
    </form>
  );
}
