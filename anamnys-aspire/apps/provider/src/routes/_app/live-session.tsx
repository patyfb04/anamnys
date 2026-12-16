import { useCallback, useEffect, useRef, useState } from "react";
import { createFileRoute, useBlocker } from "@tanstack/react-router";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { Cpu, Lock } from "lucide-react";
import type { LiveNoteFormat } from "@anamnys/shared/lib/types";
import { patientsApi } from "@anamnys/shared/api/patients";
import PatientCard, { type PickedPatient } from "@/components/live-session/PatientCard";
import RecordingCard from "@/components/live-session/RecordingCard";
import { MarkMomentButton } from "@/components/live-session/MarkMoment";
import { useMarkMoment } from "@/components/live-session/useMarkMoment";
import FormatCards from "@/components/live-session/FormatCards";
import SessionContextPanel from "@/components/live-session/SessionContextPanel";
import SafeguardsCard from "@/components/live-session/SafeguardsCard";
import ProcessingStep from "@/components/live-session/ProcessingStep";
import { useLiveRecorder } from "@/hooks/useLiveRecorder";
import ConfirmDialog from "@/components/patients/ConfirmDialog";
import IntakeShortcut from "@/components/intake/IntakeShortcut";
import SessionModeChoice from "@/components/recordingConsent/SessionModeChoice";
import { consentKey, useRecordingConsent } from "@/components/recordingConsent/consentModel";
import type { LiveMode } from "@/lib/signalr";
import OnlineMethodChoice from "@/components/live-session/OnlineMethodChoice";
import CaptureStatusPanel, { InformPatientBanner } from "@/components/live-session/CaptureStatusPanel";
import { PRACTICE_ZONE, todayIn } from "@/components/calendar/calendarTime";
import { useAppointmentsQuery } from "@/hooks/useAppointments";
import { useFeature } from "@anamnys/shared/api/entitlements";
import {
  captureSupport,
  defaultMethod,
  effectiveMethod,
  isOnlineSource,
  mustLeaveSpeaker,
  placeFromModality,
  sourceFor,
  type OnlineMethod,
  type SessionPlace,
} from "@/lib/audioCapture";
import { providerRoomApi, type RoomIce } from "@anamnys/shared/api/ownRoom";
import { toast } from "@anamnys/shared/ui/Toaster";
import { roomErrorMessage } from "@/components/live-session/room/roomErrors";
import RoomEntry from "@/components/live-session/room/RoomEntry";
import RoomStage from "@/components/live-session/room/RoomStage";
import { roomViewKey, useRoomSettings } from "@/components/live-session/room/roomQueries";

const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

interface LiveSessionSearch {
  patientId?: string;
  appointmentId?: string;
  // "Entrar na sala" from the calendar: the own room's method preselected.
  method?: "room";
}

export const Route = createFileRoute("/_app/live-session")({
  // Only opaque ids (as in /patients/$patientId): the name stays in state.
  validateSearch: (search: Record<string, unknown>): LiveSessionSearch => ({
    patientId: typeof search.patientId === "string" && UUID.test(search.patientId) ? search.patientId : undefined,
    appointmentId: typeof search.appointmentId === "string" && UUID.test(search.appointmentId) ? search.appointmentId : undefined,
    method: search.method === "room" ? "room" : undefined,
  }),
  component: LiveSessionPage,
});

// The own room's call panel, once opened for an appointment (kept while the method choice changes).
interface OpenRoom {
  appointmentId: string;
  roomId: string;
  ice: RoomIce;
}

// Live dictation to a structured note (design/specs/2026-10-10-live-session-transcription-design.md §6).
function LiveSessionPage() {
  const { t } = useTranslation();
  const { patientId, appointmentId: searchAppointmentId, method: searchMethod } = Route.useSearch();
  const recorder = useLiveRecorder();
  const { setRoomRemote: recorderRoomRemote, switchMethod: recorderSwitchMethod, setMicrophoneMuted: recorderMicMuted } = recorder;
  const [patient, setPatient] = useState<PickedPatient | null>(null);
  const [appointmentId, setAppointmentId] = useState("");
  const [format, setFormat] = useState<LiveNoteFormat>("DAP");
  // Recording consent (F-23/F-24): the session mode needs a valid consent; the server enforces it too.
  const consentQuery = useRecordingConsent(patient?.id);
  const consent = consentQuery.data;
  const [chosenMode, setChosenMode] = useState<LiveMode>("session");
  const [dictationConfirmed, setDictationConfirmed] = useState(false);
  const sessionAllowed = !!consent?.canRecord;
  const mode: LiveMode = sessionAllowed ? chosenMode : "dictation";
  const canStartMode = !!patient && (mode === "session" || dictationConfirmed);
  // Online sessions (F-25): "Presencial / Online", preselected from the linked appointment's modality; dictation is
  // always the microphone alone.
  const [support] = useState(captureSupport);
  const [place, setPlace] = useState<SessionPlace>("in_person");
  const [method, setMethod] = useState<OnlineMethod>(() => defaultMethod(support));
  const today = useAppointmentsQuery([todayIn(PRACTICE_ZONE)]);
  // The own room (H2-1): offered for a linked online appointment when the setting is on.
  const roomSettings = useRoomSettings();
  const linked = today.data?.find((a) => a.id === appointmentId);
  const ownRoom = useFeature("own_room");
  const roomOffered = ownRoom.allowed && !!roomSettings.data?.offerOwnRoom && linked?.modality === "online";
  const [openRoom, setOpenRoom] = useState<OpenRoom | null>(null);
  // The patient's call stream is there (the recorder can switch to the room).
  const [roomRemoteLive, setRoomRemoteLive] = useState(false);
  // The call is live (not on an end screen): leaving the page asks first.
  const [roomActive, setRoomActive] = useState(false);
  // The remote <video> could not start with sound (autoplay): the recording would get silence from the patient.
  const [roomSoundBlocked, setRoomSoundBlocked] = useState(false);
  // The mode of the recording in progress: only a session recording shows "Gravando para transcrição" to the patient.
  const [recordingMode, setRecordingMode] = useState<LiveMode>("session");
  // F-43: the session goes on in the provider's usual tool; the room stays open beside as a backup.
  const [roomExternal, setRoomExternal] = useState(false);
  // The room's mic button is off: the recording mutes the provider's microphone too (not while external: the room's
  // mute then only keeps the patient from hearing the provider twice).
  const [roomMicMuted, setRoomMicMuted] = useState(false);
  // A switch to the external tool is running (roomExternal is set only once it took effect).
  const [externalPending, setExternalPending] = useState(false);
  // The room's call carries the session: the speaker method gives way to it (ruling M2). Not while external.
  const roomCarriesCall = !!openRoom && !roomExternal && !externalPending;
  const chosenMethod = effectiveMethod(method, support, roomOffered && place === "online", roomCarriesCall);
  const source = sourceFor(mode, place, chosenMethod);
  const roomNeedsCall = source === "room" && !openRoom;
  // Recording from the room needs the call open (its audio is the patient's side).
  const canStart = canStartMode && !roomNeedsCall;
  const holdsAudio =
    recorder.state === "recording" || recorder.state === "paused" || recorder.state === "suspended" ||
    recorder.state === "share_lost" || recorder.state === "finalizing";
  const capturing =
    recorder.state === "recording" || recorder.state === "paused" || recorder.state === "suspended" || recorder.state === "share_lost";
  const pausedByBrowser = recorder.state === "share_lost" || recorder.state === "suspended";

  // The provider is usually in the call's tab when the share stops: the tab title says the recording paused.
  useEffect(() => {
    if (!pausedByBrowser) return;
    const original = document.title;
    document.title = `${t("liveSession.online.titlePaused")} · ${original}`;
    return () => { document.title = original; };
  }, [pausedByBrowser, t]);

  // And, only where notifications were already allowed (never asked here), a system notification.
  useEffect(() => {
    if (recorder.state !== "share_lost" || document.visibilityState === "visible") return;
    if (typeof Notification === "undefined" || Notification.permission !== "granted") return;
    try {
      const n = new Notification(t("liveSession.online.titlePaused"), { body: t("liveSession.online.notifyShareLost"), tag: "live-session-paused" });
      return () => n.close();
    } catch {
      // Some browsers (Android) only notify through a service worker: the title is the cue there.
    }
  }, [recorder.state, t]);
  const processing = recorder.state === "finalizing" || recorder.state === "done";
  const locked = recorder.state !== "idle" && recorder.state !== "error";

  // A finished session shows up in the patient's attendance and timeline.
  const queryClient = useQueryClient();
  useEffect(() => {
    if (!recorder.noteId || !patient) return;
    void queryClient.invalidateQueries({ queryKey: ["attendance", patient.id] });
    void queryClient.invalidateQueries({ queryKey: ["timeline", patient.id] });
  }, [recorder.noteId, patient, queryClient]);

  // The server refused a session recording: the consent changed under this page, so look at it again.
  useEffect(() => {
    if (recorder.error === "consent_required" && patient) {
      void queryClient.invalidateQueries({ queryKey: consentKey(patient.id) });
    }
  }, [recorder.error, patient, queryClient]);

  // Opened from a patient's page: preselect that patient once.
  const preselected = useQuery({
    queryKey: ["patient", patientId],
    queryFn: () => patientsApi.get(patientId!),
    enabled: !!patientId,
  });
  useEffect(() => {
    if (preselected.data && !patient) {
      setPatient({ id: preselected.data.id, name: `${preselected.data.firstName} ${preselected.data.lastName}` });
    }
    // Only when the preselected patient arrives; later changes are the user's.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [preselected.data]);

  // "Entrar na sala" from the calendar: once today's appointments are in, link that appointment (online) and
  // preselect the room's method. Only once; later changes are the user's.
  const appliedSearchAppointment = useRef(false);
  useEffect(() => {
    if (appliedSearchAppointment.current || !searchAppointmentId || !patient || !today.data) return;
    appliedSearchAppointment.current = true;
    const a = today.data.find((x) => x.id === searchAppointmentId && x.patientId === patient.id);
    if (!a || (a.status !== "scheduled" && a.status !== "confirmed")) return;
    setAppointmentId(a.id);
    setPlace(placeFromModality(a.modality));
    if (searchMethod === "room") setMethod("room");
  }, [searchAppointmentId, searchMethod, patient, today.data]);

  // The patient's stream from the call: the recorder mixes its audio when recording from the room.
  const onRoomRemote = useCallback((stream: MediaStream | null) => {
    recorderRoomRemote(stream);
    setRoomRemoteLive(!!stream);
  }, [recorderRoomRemote]);
  const refreshRoomView = useCallback((id: string) => {
    void queryClient.invalidateQueries({ queryKey: roomViewKey(id) });
  }, [queryClient]);
  const closeRoom = useCallback(() => {
    if (openRoom) refreshRoomView(openRoom.appointmentId);
    setOpenRoom(null);
    setRoomRemoteLive(false);
    setRoomActive(false);
    setRoomSoundBlocked(false);
    setRoomExternal(false);
    setExternalPending(false);
    setRoomMicMuted(false);
  }, [openRoom, refreshRoomView]);
  const roomEnded = useCallback(() => {
    if (openRoom) refreshRoomView(openRoom.appointmentId);
  }, [openRoom, refreshRoomView]);
  // Fetched fresh at entry: the cached view's TURN credentials (4 h) may be stale after hours on the page.
  const [openingRoom, setOpeningRoom] = useState(false);
  const openRoomFor = async () => {
    if (!appointmentId || openingRoom) return;
    const id = appointmentId;
    setOpeningRoom(true);
    try {
      const view = await queryClient.fetchQuery({
        queryKey: roomViewKey(id),
        queryFn: () => providerRoomApi.get(id),
        staleTime: 0,
      });
      if (view.state !== "open" || !view.roomId) return;
      setOpenRoom({
        appointmentId: id,
        roomId: view.roomId,
        ice: { iceServers: view.iceServers, iceTransportPolicy: view.iceTransportPolicy },
      });
    } catch (err) {
      toast.error(roomErrorMessage(t, err, "ownRoom.provider.entry.loadFailed"));
    } finally {
      setOpeningRoom(false);
    }
  };
  // "Gravando para transcrição" on the patient's side: a session recording that is capturing now.
  const recordingCall = recorder.state === "recording" && recordingMode === "session";
  // "Marcar este momento" (F-42): session recordings only, never a dictation; works while capturing.
  const marks = useMarkMoment({
    enabled: recordingCall,
    active: capturing && recordingMode === "session",
    mark: recorder.mark,
    relabelMark: recorder.relabelMark,
  });
  // Marking moments is own_room (Completo); the recording itself is in every plan.
  const sessionMarks = capturing && recordingMode === "session" && ownRoom.allowed ? marks : undefined;
  // A label still typed in the 10 s field is saved first: after the stop the server no longer holds the marks.
  const stopRecording = async () => {
    await marks.flushLabel();
    await recorder.stop();
  };

  // A speaker-method recording begun before the room opened (ruling M2: never speaker plus room on the same microphone).
  // Once the patient's stream is live and the recording runs (also right after a resume), it switches to the room through
  // the usual switch, once per open room. Until then, or if that switch fails, the panel warns and offers the switch.
  const speakerWithRoom = mustLeaveSpeaker(recorder.source, roomCarriesCall);
  const autoSwitchTried = useRef(false);
  const autoSwitching = useRef(false);
  useEffect(() => {
    if (!speakerWithRoom) {
      autoSwitchTried.current = false;
      return;
    }
    if (autoSwitchTried.current || !roomRemoteLive || recorder.state !== "recording" || recorder.busy) return;
    autoSwitchTried.current = true;
    autoSwitching.current = true;
    void recorderSwitchMethod("room");
  }, [speakerWithRoom, roomRemoteLive, recorder.state, recorder.busy, recorderSwitchMethod]);
  // The switch's outcome shows in the recorder's source: "room" is a success (a failed switch keeps the warning).
  useEffect(() => {
    if (!autoSwitching.current) return;
    if (recorder.source === "room") {
      autoSwitching.current = false;
      toast.success(t("ownRoom.provider.switchedToRoom"));
    } else if (recorder.source !== "online_speaker" || !openRoom) {
      autoSwitching.current = false;
    }
  }, [recorder.source, openRoom, t]);

  // F-43 (spec 2026-11-26 §6): a running recording switches through the usual switch (same recording, same consent, the
  // partial transcript kept, audited by the server); without one only the method selection changes. The room is
  // neither left nor ended. Called from the dialog's click, so the tab-share picker keeps its activation.
  // Only a switch that took effect changes the state (and so what the patient is told): a cancelled share picker, a
  // microphone error, a busy recorder or a refusal leave the recording, the panel and the patient as they were (the
  // recording panel shows the error). A dictation has nothing to switch: only the notice changes.
  const recordingSwitchable = capturing && recordingMode === "session";
  const moveRoomExternal = useCallback((target: "online_capture" | "online_speaker") => {
    if (!recordingSwitchable) {
      if (!capturing) setMethod(target === "online_capture" ? "capture" : "speaker");
      setRoomExternal(true);
      return;
    }
    if (recorder.source === target) {
      setRoomExternal(true);
      return;
    }
    // While the switch runs the room no longer "carries" the call, so the M2 auto-switch cannot pull a just-switched
    // speaker recording back to the room before roomExternal is set.
    setExternalPending(true);
    // A rejection counts as a failed switch: no state change.
    void recorderSwitchMethod(target)
      .then((ok) => {
        if (ok) {
          setMethod(target === "online_capture" ? "capture" : "speaker");
          setRoomExternal(true);
        }
      })
      .catch(() => undefined)
      .finally(() => setExternalPending(false));
  }, [capturing, recordingSwitchable, recorder.source, recorderSwitchMethod]);
  const backToRoom = useCallback(() => {
    if (!recordingSwitchable || recorder.source === "room") {
      if (!capturing) setMethod("room");
      setRoomExternal(false);
      return;
    }
    void recorderSwitchMethod("room")
      .then((ok) => {
        if (ok) {
          setMethod("room");
          setRoomExternal(false);
        }
      })
      .catch(() => undefined);
  }, [capturing, recordingSwitchable, recorder.source, recorderSwitchMethod]);

  // The room's mic button also mutes the provider's microphone in the recording (the patient's audio goes on), when the
  // recording is the room's (the one running, or the one "Iniciar gravação" would start). A dictation, or a recording
  // from an external tool, keeps the microphone: the room's mute is then only the call's.
  const recordingMuted = roomMicMuted && !roomExternal && (capturing ? recorder.source === "room" : source === "room");
  useEffect(() => {
    recorderMicMuted(recordingMuted);
  }, [recordingMuted, recorderMicMuted]);

  // In-app navigation asks through a modal; closing or reloading the tab gets the browser's own prompt. A live room
  // call asks too (leaving the page leaves the call); its end screens do not.
  const blocker = useBlocker({
    shouldBlockFn: () => holdsAudio || roomActive,
    enableBeforeUnload: () => holdsAudio || roomActive,
    withResolver: true,
  });

  const roomEntry = patient && roomOffered && appointmentId && (
    <RoomEntry
      appointmentId={appointmentId}
      open={!!openRoom}
      opening={openingRoom}
      dictation={mode === "dictation"}
      onOpen={() => void openRoomFor()}
    />
  );

  const mainCards = (
    <>
      <PatientCard
        patient={patient}
        onPatientChange={(p) => {
          setPatient(p);
          setDictationConfirmed(false);
        }}
        appointmentId={appointmentId}
        onAppointmentChange={(id) => {
          setAppointmentId(id);
          setPlace(placeFromModality(today.data?.find((a) => a.id === id)?.modality));
        }}
        // The open room belongs to this patient's appointment: close it before changing either.
        locked={locked || !!openRoom}
      />
      {patient && (
        <SessionModeChoice
          patientId={patient.id}
          consent={consent}
          loadFailed={consentQuery.isError}
          mode={mode}
          onModeChange={setChosenMode}
          dictationConfirmed={dictationConfirmed}
          onDictationConfirmedChange={setDictationConfirmed}
          locked={locked}
        />
      )}
      {patient && mode === "session" && (
        <OnlineMethodChoice
          place={place}
          onPlaceChange={setPlace}
          method={method}
          onMethodChange={setMethod}
          support={support}
          roomAvailable={roomOffered}
          roomOpen={roomCarriesCall}
          roomDetail={roomEntry}
          locked={locked}
        />
      )}
      {/* Without a recording consent the room is still the call; the dictation records the microphone alone. */}
      {mode === "dictation" && roomEntry && (
        <section className="bg-surfaceContainerLowest rounded-radii-xl border border-outlineVariant px-5 pb-5 shadow-sm">
          {roomEntry}
        </section>
      )}
      <CaptureStatusPanel
        state={recorder.state}
        source={recorder.source}
        levels={recorder.levels}
        sourceError={recorder.sourceError}
        busy={recorder.busy}
        support={support}
        roomAvailable={!!openRoom && roomRemoteLive}
        roomOpen={roomCarriesCall}
        remoteLost={recorder.remoteLost}
        remoteSilent={!!openRoom && roomSoundBlocked}
        speakerWithRoom={speakerWithRoom}
        onReshare={() => void recorder.reshare()}
        onSwitch={(target) => {
          // Back to the room from here is "Voltar para a sala" too (the patient's notice clears), once it took effect.
          void recorder
            .switchMethod(target)
            .then((ok) => {
              if (ok && target === "room") {
                setMethod("room");
                setRoomExternal(false);
              }
            })
            .catch(() => undefined);
        }}
        onResume={() => void recorder.resume()}
        onEnd={() => void stopRecording()}
      />
      <RecordingCard
        state={recorder.state}
        connection={recorder.connection}
        elapsedMs={recorder.elapsedMs}
        level={recorder.level}
        canStart={canStart}
        startNote={source === "room" ? t("ownRoom.provider.recordHint") : undefined}
        notice={
          recordingMuted && capturing ? (
            <p role="status" className="mt-3 text-body-sm text-error">{t("ownRoom.provider.mutedRecording")}</p>
          ) : undefined
        }
        startHint={
          patient && !canStart
            ? t(canStartMode && roomNeedsCall ? "ownRoom.provider.startNeedsRoom" : "recordingConsent.session.confirmRequired")
            : undefined
        }
        onStart={() =>
          patient &&
          canStart &&
          (void recorder.start({
            patientId: patient.id,
            // Always set for the room: the server then also drives the patient's "Gravando" from the recording.
            appointmentId: appointmentId || null,
            format,
            language: "pt",
            mode,
            dictationConfirmed: mode === "dictation" && dictationConfirmed,
            source,
          }),
          setRecordingMode(mode),
          // The confirmation is an attestation for this one recording: it must be given again for the next.
          setDictationConfirmed(false))
        }
        onPause={recorder.pause}
        onResume={() => void recorder.resume()}
        onStop={() => void stopRecording()}
        processing={processing ? <ProcessingStep noteId={recorder.noteId} onRecordAgain={recorder.reset} /> : undefined}
        marks={sessionMarks}
      />
    </>
  );

  const sideCards = (
    <>
      {patient && ownRoom.allowed && <SessionContextPanel key={patient.id} patientId={patient.id} />}
      <FormatCards value={format} onChange={setFormat} disabled={locked} />
      <SafeguardsCard />
    </>
  );

  const split = !!openRoom && !!patient;

  return (
    <div className="flex flex-col gap-6 p-4 md:p-8">
      {capturing && recorder.source && isOnlineSource(recorder.source) && <InformPatientBanner />}
      <header className="flex flex-col gap-3 lg:flex-row lg:items-end lg:justify-between">
        <div>
          <h1 className="text-headline-lg text-onSurface">{t("liveSession.title")}</h1>
          <p className="mt-1 text-body-md text-onSurfaceVariant">{t("liveSession.subtitle")}</p>
        </div>
        <div className="flex flex-wrap gap-2">
          <span className="inline-flex items-center gap-2 rounded-radii-full bg-pastelMint px-3 py-1 text-label-md text-onPastelMint">
            <Lock size={14} aria-hidden />
            {t("liveSession.chips.memory")}
          </span>
          <span className="inline-flex items-center gap-2 rounded-radii-full bg-pastelLavender px-3 py-1 text-label-md text-onPastelLavender">
            <Cpu size={14} aria-hidden />
            {t("liveSession.chips.local")}
          </span>
        </div>
      </header>

      {recorder.error && recorder.error !== "too_long" && (
        <p className="text-body-md text-error">
          {recorder.error.startsWith("share_")
            ? t(`liveSession.online.errors.${recorder.error}`)
            : t(`liveSession.errors.${recorder.error}`)}
        </p>
      )}
      {recorder.error === "too_long" && processing && (
        <p className="text-body-md text-onSurfaceVariant">{t("liveSession.errors.too_long")}</p>
      )}

      {/* Not while recording: starting the intake leaves this page. */}
      {patient && !locked && <IntakeShortcut key={patient.id} patientId={patient.id} />}

      {/* One keyed tree either way, so opening or closing the room never remounts the cards (mid-recording too). With
          the room open: the call on the left over two rows, the existing panel on the right (spec §4 split view). */}
      <div
        className={`grid items-start gap-6 ${
          split ? "lg:grid-cols-[minmax(0,3fr)_minmax(0,2fr)]" : "lg:grid-cols-3"
        }`}
      >
        {/* Sticky on wide screens: the call stays in view while the provider scrolls the note (below the online
            banner when it shows); in flow on narrow screens. */}
        {split && openRoom && patient && (
          <div
            key="room"
            className={`flex flex-col gap-6 lg:sticky lg:z-10 lg:row-span-2 lg:self-start ${
              capturing && recorder.source && isOnlineSource(recorder.source) ? "lg:top-16" : "lg:top-0"
            }`}
          >
            <RoomStage
              key={openRoom.roomId}
              appointmentId={openRoom.appointmentId}
              roomId={openRoom.roomId}
              ice={openRoom.ice}
              patientName={patient.name}
              recording={recordingCall}
              onRemoteChange={onRoomRemote}
              onActiveChange={setRoomActive}
              onSoundBlockedChange={setRoomSoundBlocked}
              onEnded={roomEnded}
              onClose={closeRoom}
              external={roomExternal}
              canCaptureTab={support.tab}
              onMoveExternal={moveRoomExternal}
              onBackToRoom={backToRoom}
              onMicMutedChange={setRoomMicMuted}
              extraControls={sessionMarks && <MarkMomentButton marks={sessionMarks} variant="room" />}
            />
          </div>
        )}
        <div key="main" className={`flex flex-col gap-6 ${split ? "" : "lg:col-span-2"}`}>{mainCards}</div>
        <div key="side" className="flex flex-col gap-6">{sideCards}</div>
      </div>
      <ConfirmDialog
        open={blocker.status === "blocked"}
        onOpenChange={(open) => {
          if (!open && blocker.status === "blocked") blocker.reset();
        }}
        title={t(holdsAudio ? "liveSession.leaveTitle" : "ownRoom.provider.leavePageTitle")}
        description={t(holdsAudio ? "liveSession.leaveWarning" : "ownRoom.provider.leavePageWarning")}
        confirmLabel={t(holdsAudio ? "liveSession.leave" : "ownRoom.provider.leavePageConfirm")}
        destructive
        onConfirm={() => blocker.status === "blocked" && blocker.proceed()}
      />
    </div>
  );
}
