import { useCallback, useEffect, useReducer, useRef, useState } from "react";
import type { RoomIce } from "@anamnys/shared/api/ownRoom";
import { callPhase, callReducer, initialCallState } from "@anamnys/shared/lib/ownRoomCall";
import type { RoomAdmitStatus, RoomIceCandidateDto, RoomJoinStatus } from "@anamnys/shared/lib/ownRoomHub";
import { createRoomPeer, toRtcIceServers, type RoomPeer } from "@anamnys/shared/lib/ownRoomPeer";
import {
  assess,
  initialQuality,
  sampleFrom,
  setCameraOff as qualityCameraOff,
  setManualAudioOnly,
  type QualityState,
} from "@anamnys/shared/lib/ownRoomQuality";
import { initialRecovery, recover, type RecoveryAction, type RecoveryEvent } from "@anamnys/shared/lib/ownRoomRecovery";
import { createProviderRoomConnection, type ProviderRoomConnection } from "@/lib/signalr";

// A Join answered occupied/not_joined is retried with these waits (the old seat frees when the server notices the old
// connection is gone); after the last one the connection counts as lost and "Tentar de novo" takes over.
const REJOIN_DELAYS_MS = [1000, 2000, 4000, 8000, 10000, 10000];
// The selected candidate pair settles a moment after "connected".
const RELAY_CHECK_DELAY_MS = 1500;
// PeerJoined without media "connected" by then: show the reconnecting notice with the retry. First negotiation only;
// ICE restarts and the recovery's fresh peer are timed by ownRoomRecovery.
const NEGOTIATION_TIMEOUT_MS = 20000;
// The recovery policy's clock (spec 2026-11-26 §3).
const RECOVERY_TICK_MS = 1000;
// The outgoing-video quality sample period (spec 2026-11-26 §4).
const QUALITY_SAMPLE_MS = 2000;

const noop = () => undefined;

export interface RemoteMedia {
  stream: MediaStream;
  // A live video track arrived (the patient's answer sends video). False: "paciente sem câmera".
  hasVideo: boolean;
}

// The patient's video as told by its VideoPaused(paused, automatic) event; null while it is sent.
export type RemoteVideoPause = { automatic: boolean } | null;

interface Options {
  roomId: string;
  ice: RoomIce;
  localStream: MediaStream | null;
}

const liveVideo = (stream: MediaStream) => stream.getVideoTracks().some((t) => t.readyState === "live");

// The video the provider sends: paused by the quality policy or the manual "Só áudio" (the camera button only hides the
// picture with track.enabled and blocks the automatic resume).
const pauseOf = (q: QualityState) => ({ paused: q.manual || q.autoPaused, automatic: !q.manual && q.autoPaused });

// The provider's side of the own room: hub connection, Join (with retries), admission, the offering RTCPeerConnection
// and its recovery (H2-2: ICE restarts on the same connection, then one fresh peer, then the retry), the outgoing
// video's quality loop and the external-tool notice. Rule shared with the patient app: one plain offer per
// PeerJoined("patient"), on a new RTCPeerConnection; a restart offer (restart=true) renegotiates the live one. Nothing
// here logs SDP, ICE or stats.
export function useProviderRoom({ roomId, ice, localStream }: Options) {
  const [state, dispatch] = useReducer(callReducer, "provider", initialCallState);
  const [remote, setRemote] = useState<RemoteMedia | null>(null);
  // The patient left (PeerLeft): from the call, or from the waiting room before being admitted.
  const [patientLeft, setPatientLeft] = useState<"call" | "waiting" | null>(null);
  const [attempt, setAttempt] = useState(0);
  const [quality, setQuality] = useState<QualityState>(initialQuality);
  const [remoteVideo, setRemoteVideo] = useState<RemoteVideoPause>(null);
  const hubRef = useRef<ProviderRoomConnection | null>(null);
  const peerRef = useRef<RoomPeer | null>(null);
  const joinedRef = useRef(false);
  const shutdownRef = useRef<() => void>(noop);
  // What "Gravar sessão" says now (SetRecording); re-sent after every accepted Join.
  const recordingRef = useRef(false);
  // The session goes on in an external tool (F-43); told to the patient again on every PeerJoined and accepted Join.
  const externalRef = useRef(false);
  // The flag was set at least once on this panel: after a Join the current value is re-sent (a false issued while the
  // hub was reconnecting must still clear the patient's notice).
  const externalUsedRef = useRef(false);
  const qualityRef = useRef<QualityState>(quality);
  // Whether the current peer's video sender is paused (replaceTrack(null)); a new peer starts sending.
  const senderPausedRef = useRef(false);
  // The last VideoPaused state told to the patient.
  const toldRef = useRef({ paused: false, automatic: false });

  // Brings the sender and the patient's notice in line with the quality state. force: tell the patient again (a new
  // media connection: the other side may have restarted and lost the notice).
  const syncVideo = useCallback((force: boolean) => {
    const { paused, automatic } = pauseOf(qualityRef.current);
    const peer = peerRef.current;
    if (peer && !peer.closed && senderPausedRef.current !== paused) {
      senderPausedRef.current = paused;
      void peer.setVideoSending(!paused).catch(noop);
    }
    const told = toldRef.current;
    if (force ? paused || told.paused : told.paused !== paused || told.automatic !== automatic) {
      const hub = hubRef.current;
      if (!hub || !peer || peer.closed || peer.connection.connectionState !== "connected") return;
      toldRef.current = { paused, automatic };
      void hub.client.setVideoPaused(paused, automatic).catch(noop);
    }
  }, []);

  const updateQuality = useCallback(
    (next: QualityState) => {
      qualityRef.current = next;
      setQuality(next);
      syncVideo(false);
    },
    [syncVideo],
  );

  useEffect(() => {
    // disposed: this connection is finished. unmounted: the effect itself is gone (no dispatch at all).
    let disposed = false;
    let unmounted = false;
    let peer: RoomPeer | null = null;
    let early: RoomIceCandidateDto[] = [];
    let rejoinTimer: ReturnType<typeof setTimeout> | undefined;
    let relayTimer: ReturnType<typeof setTimeout> | undefined;
    let negotiationTimer: ReturnType<typeof setTimeout> | undefined;
    let rejoins = 0;
    let relayReported = false;
    let patientInCall = false;
    let recovery = initialRecovery();
    joinedRef.current = false;

    const closePeer = () => {
      clearTimeout(relayTimer);
      clearTimeout(negotiationTimer);
      peer?.close();
      peer = null;
      peerRef.current = null;
      early = [];
      if (!unmounted) setRemote(null);
    };

    const recoveryTimer = setInterval(() => {
      if (!disposed && peer) feed({ type: "tick", now: Date.now() });
    }, RECOVERY_TICK_MS);
    const onOnline = () => {
      if (!disposed && peer) feed({ type: "online", now: Date.now() });
    };
    window.addEventListener("online", onOnline);

    const shutdown = (leave: boolean) => {
      clearTimeout(rejoinTimer);
      clearInterval(recoveryTimer);
      window.removeEventListener("online", onOnline);
      closePeer();
      disposed = true;
      joinedRef.current = false;
      const hub = hubRef.current;
      hubRef.current = null;
      if (!hub) return;
      // Leaving on purpose (unmount, "Sair da sala") tells the patient at once; otherwise just close.
      const leaving = leave ? hub.client.leave().catch(noop) : Promise.resolve();
      void leaving.then(() => hub.stop());
    };

    const lost = () => {
      shutdown(false);
      if (!unmounted) dispatch({ type: "hub_closed" });
    };

    const checkRelay = (p: RoomPeer) => {
      clearTimeout(relayTimer);
      relayTimer = setTimeout(async () => {
        const relay = await p.usesRelay();
        if (disposed || p.closed || relay === null) return;
        dispatch({ type: "relay", relay });
        if (relay && !relayReported) {
          relayReported = true;
          void hubRef.current?.client.reportRelay(true).catch(noop);
        }
      }, RELAY_CHECK_DELAY_MS);
    };

    // Performs what the recovery policy decided, only for the peer of a patient in the call.
    function act(action: RecoveryAction) {
      const p = peer;
      if (disposed || !p || p.closed || !patientInCall) return;
      switch (action.type) {
        case "restart_ice":
          // The new offer goes out through onLocalDescription with restart=true. A failure here counts as a restart
          // that did not connect (the policy's timeout).
          p.restartIce().catch(noop);
          return;
        case "new_peer":
          offer(false);
          return;
        case "give_up":
          dispatch({ type: "media_state", state: "failed" });
          return;
      }
    }

    function feed(event: RecoveryEvent) {
      const result = recover(recovery, event);
      recovery = result.state;
      if (result.action.type !== "none") act(result.action);
    }

    // A new peer connection and its offer. first: the negotiation for a PeerJoined (timed here); otherwise the
    // recovery's fresh peer (timed by the policy).
    function offer(first: boolean) {
      closePeer();
      // The first offer of this connection is plain (restart=false); every later one is an ICE restart.
      let offered = false;
      const p = createRoomPeer({
        iceServers: toRtcIceServers(ice.iceServers),
        iceTransportPolicy: ice.iceTransportPolicy,
        localStream,
        onLocalDescription: (type, sdp) => {
          if (type !== "offer") return;
          const restart = offered;
          offered = true;
          void hubRef.current?.client.offer(sdp, restart).catch(noop);
        },
        onLocalCandidate: (candidate) => void hubRef.current?.client.iceCandidate(candidate).catch(noop),
        onRemoteStream: (stream) => {
          if (!disposed) setRemote({ stream, hasVideo: liveVideo(stream) });
        },
        onConnectionState: (s) => {
          if (disposed || peer !== p) return;
          dispatch({ type: "media_state", state: s });
          feed({ type: "connection", state: s, now: Date.now() });
          if (s === "connected") {
            clearTimeout(negotiationTimer);
            checkRelay(p);
            syncVideo(true);
          }
        },
      });
      peer = p;
      peerRef.current = p;
      // A new connection: the automatic pause starts over (the manual "Só áudio" and the camera state stay), and the new
      // sender carries the camera track until syncVideo pauses it again.
      senderPausedRef.current = false;
      const q = qualityRef.current;
      qualityRef.current = { ...initialQuality(), manual: q.manual, cameraOff: q.cameraOff };
      setQuality(qualityRef.current);
      syncVideo(false);
      const pending = early;
      early = [];
      pending.forEach((c) => void p.addRemoteCandidate(c));
      p.makeOffer().catch(() => {
        if (!disposed && !p.closed) dispatch({ type: "media_state", state: "failed" });
      });
      if (!first) return;
      negotiationTimer = setTimeout(() => {
        if (!disposed && peer === p && p.connection.connectionState !== "connected") {
          dispatch({ type: "media_state", state: "failed" });
        }
      }, NEGOTIATION_TIMEOUT_MS);
    }

    const afterJoin = (status: RoomJoinStatus) => {
      if (disposed) return;
      dispatch({ type: "join_ack", status });
      switch (status) {
        case "ok":
          rejoins = 0;
          joinedRef.current = true;
          // Both values: the server keeps the flag across a takeover, so a pause made while reconnecting must reach it.
          void hubRef.current?.client.setRecording(recordingRef.current).catch(noop);
          if (externalUsedRef.current) void hubRef.current?.client.moveToExternal(externalRef.current).catch(noop);
          return;
        case "occupied":
        case "not_joined":
          if (rejoins >= REJOIN_DELAYS_MS.length) {
            lost();
            return;
          }
          rejoinTimer = setTimeout(join, REJOIN_DELAYS_MS[rejoins++]);
          return;
        default:
          // ended, not_open, not_found, forbidden (revoked is the patient's): nothing more on this connection.
          shutdown(false);
      }
    };

    const join = () => {
      const hub = hubRef.current;
      if (disposed || !hub) return;
      hub.client
        .join(roomId)
        .then((ack) => afterJoin(ack.status))
        .catch(() => afterJoin("not_joined"));
    };

    const hub = createProviderRoomConnection(
      {
        onPatientWaiting: () => {
          if (!disposed) dispatch({ type: "patient_waiting" });
        },
        onPeerJoined: (role) => {
          if (disposed || role !== "patient") return;
          setPatientLeft(null);
          setRemoteVideo(null);
          patientInCall = true;
          dispatch({ type: "peer_joined" });
          relayReported = false;
          recovery = initialRecovery();
          offer(true);
          // A patient with a new page (or after this side's takeover) has lost the external-tool notice.
          if (externalRef.current) void hubRef.current?.client.moveToExternal(true).catch(noop);
        },
        onPeerLeft: (role) => {
          if (disposed || role !== "patient") return;
          closePeer();
          setRemoteVideo(null);
          recovery = initialRecovery();
          // The server also sends PeerLeft for a patient who was only waiting.
          setPatientLeft(patientInCall ? "call" : "waiting");
          patientInCall = false;
          dispatch({ type: "peer_left" });
        },
        onReplaced: () => {
          dispatch({ type: "replaced" });
          shutdown(false);
        },
        onEnded: (reason) => {
          dispatch({ type: "ended", reason });
          shutdown(false);
        },
        onAnswer: (sdp) => {
          const p = peer;
          if (disposed || !p) return;
          // The answer to this connection's first offer or to one of its ICE restarts.
          p.acceptAnswer(sdp).catch(() => {
            if (!disposed && !p.closed) dispatch({ type: "media_state", state: "failed" });
          });
        },
        onIceCandidate: (candidate) => {
          if (disposed) return;
          if (peer) void peer.addRemoteCandidate(candidate);
          else early.push(candidate);
        },
        onVideoPaused: (paused, automatic) => {
          if (!disposed) setRemoteVideo(paused ? { automatic } : null);
        },
      },
      {
        onReconnecting: () => {
          // The media can keep flowing peer to peer while the signalling reconnects.
          if (disposed) return;
          joinedRef.current = false;
          dispatch({ type: "hub_reconnecting" });
        },
        onReconnected: () => {
          if (disposed) return;
          dispatch({ type: "hub_reconnected" });
          rejoins = 0;
          join();
        },
        onClose: () => {
          if (!disposed) lost();
        },
      },
    );
    hubRef.current = hub;
    shutdownRef.current = () => shutdown(true);
    dispatch({ type: "hub_connecting" });
    hub
      .start()
      .then(() => {
        if (disposed) return;
        dispatch({ type: "hub_connected" });
        join();
      })
      .catch(() => {
        if (!disposed) lost();
      });

    return () => {
      unmounted = true;
      shutdown(true);
    };
  }, [roomId, ice, localStream, attempt, syncVideo]);

  const phase = callPhase(state);
  const sendsVideo = (localStream?.getVideoTracks().length ?? 0) > 0;

  // The quality loop (spec 2026-11-26 §4), as on the patient's side: every 2 s during the call, a stats sample of the
  // outgoing video feeds the policy, which may pause the video (automatic) or bring it back after a stable period. No
  // stats value is logged.
  const sampling = phase === "in_call" && sendsVideo;
  useEffect(() => {
    if (!sampling) return;
    // Fresh timing after a gap (reconnection): earlier poor/good streaks do not count; the flags stay.
    qualityRef.current = { ...qualityRef.current, poorSince: null, goodSince: null };
    let stopped = false;
    let busy = false;
    let sampled: RoomPeer | null = null;
    let framesSent: number | null = null;
    const timer = setInterval(async () => {
      const p = peerRef.current;
      if (busy || !p || p.closed) return;
      if (p !== sampled) {
        sampled = p;
        framesSent = null;
      }
      busy = true;
      try {
        const reports = await p.stats();
        if (stopped || p !== peerRef.current) return;
        const q = qualityRef.current;
        const videoPaused = q.manual || q.autoPaused || q.cameraOff;
        const result = sampleFrom(reports, framesSent, Date.now(), videoPaused);
        framesSent = result.framesSent;
        const { state: next, action } = assess(q, result.sample);
        if (action === "none") qualityRef.current = next;
        else updateQuality(next);
      } finally {
        busy = false;
      }
    }, QUALITY_SAMPLE_MS);
    return () => {
      stopped = true;
      clearInterval(timer);
    };
  }, [sampling, updateQuality]);

  // "Admitir": the patient waiting now goes to the call (PeerJoined follows, then the offer).
  const admit = useCallback(async (): Promise<RoomAdmitStatus | "error"> => {
    const hub = hubRef.current;
    if (!hub) return "error";
    try {
      const ack = await hub.client.admit();
      return ack.status;
    } catch {
      return "error";
    }
  }, []);

  // "Encerrar sala": final for this appointment; the patient gets Ended("ended").
  const end = useCallback(async (): Promise<boolean> => {
    const hub = hubRef.current;
    if (!hub) return false;
    try {
      const ack = await hub.client.end();
      if (ack.status !== "ok") return false;
    } catch {
      return false;
    }
    dispatch({ type: "ended", reason: "ended" });
    shutdownRef.current();
    return true;
  }, []);

  // Leaves without ending: the patient gets PeerLeft and can be admitted again later.
  const leave = useCallback(() => {
    dispatch({ type: "leave" });
    shutdownRef.current();
  }, []);

  // The simple retry of H2-1: a new hub connection takes the seat over; the patient's PeerJoined brings a new offer.
  const retry = useCallback(() => {
    dispatch({ type: "retry" });
    setAttempt((n) => n + 1);
  }, []);

  // Whether "Gravar sessão" records the call now (the patient's "Gravando para transcrição").
  const setRecording = useCallback((recording: boolean) => {
    if (recordingRef.current === recording) return;
    recordingRef.current = recording;
    if (joinedRef.current) void hubRef.current?.client.setRecording(recording).catch(noop);
  }, []);

  // F-43: true, the session goes on in an external tool (the patient is told to wait for contact); false, "Voltar para a
  // sala" (the patient's notice clears). The room is neither left nor ended.
  const moveToExternal = useCallback((external: boolean) => {
    externalRef.current = external;
    if (external) externalUsedRef.current = true;
    if (joinedRef.current) void hubRef.current?.client.moveToExternal(external).catch(noop);
  }, []);

  // "Só áudio": pauses the video until turned off (never resumed by the policy).
  const setAudioOnly = useCallback((on: boolean) => updateQuality(setManualAudioOnly(qualityRef.current, on).state), [updateQuality]);

  // The camera button (track.enabled in the caller): off blocks the automatic resume.
  const setCameraOff = useCallback((off: boolean) => updateQuality(qualityCameraOff(qualityRef.current, off)), [updateQuality]);

  return {
    state,
    phase,
    remote,
    patientLeft,
    admit,
    end,
    leave,
    retry,
    setRecording,
    moveToExternal,
    audioOnly: quality.manual,
    setAudioOnly,
    setCameraOff,
    // "Conexão fraca — vídeo pausado para manter o áudio": shown only for the automatic pause.
    videoPausedAuto: quality.autoPaused && !quality.manual,
    remoteVideo,
  };
}
