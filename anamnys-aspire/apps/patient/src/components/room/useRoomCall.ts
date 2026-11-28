import { useCallback, useEffect, useReducer, useRef, useState } from "react";
import { ApiError } from "@anamnys/shared/api/client";
import { publicRoomApi, type RoomIce } from "@anamnys/shared/api/ownRoom";
import { callPhase, callReducer, initialCallState, type CallPhase } from "@anamnys/shared/lib/ownRoomCall";
import type { RoomIceCandidateDto, RoomJoinStatus } from "@anamnys/shared/lib/ownRoomHub";
import { createRoomPeer, toRtcIceServers, type RoomPeer } from "@anamnys/shared/lib/ownRoomPeer";
import {
  assess,
  initialQuality,
  sampleFrom,
  setCameraOff as qualityCameraOff,
  setManualAudioOnly,
  type QualityState,
} from "@anamnys/shared/lib/ownRoomQuality";
import { createWakeLock } from "@anamnys/shared/lib/wakeLock";
import { createPatientRoomConnection, type PatientRoomConnection } from "@/lib/roomHub";

// Waits before retrying a Join answered occupied/not_joined (the old seat frees when the server notices the old
// connection is gone); after the last one the connection counts as lost and the retry button takes over.
const REJOIN_DELAYS_MS = [1000, 2000, 4000, 8000, 10000, 10000];
// The selected candidate pair settles a moment after "connected".
const RELAY_CHECK_DELAY_MS = 1500;
// PeerJoined without media "connected" by then (no offer came, or ICE never completed): show the retry overlay.
const NEGOTIATION_TIMEOUT_MS = 20000;
// The outgoing-video quality sample period (spec 2026-11-26 §4).
const QUALITY_SAMPLE_MS = 2000;
// The phases that keep the screen awake (spec 2026-11-26 §5).
const WAKE_PHASES: CallPhase[] = ["waiting", "admitted", "in_call", "reconnecting"];

const noop = () => undefined;

export interface RemoteMedia {
  stream: MediaStream;
  hasVideo: boolean;
}

// The provider's video as told by its VideoPaused(paused, automatic) event; null while it is sent.
export type RemoteVideoPause = { automatic: boolean } | null;

interface Options {
  token: string;
  roomId: string;
  ice: RoomIce;
  localStream: MediaStream | null;
  // The room pass no longer works for this room (window closed, room ended, link renewed, cookie gone): start over from
  // the link, whose view then shows the birth-date step or the closed/dead screen.
  onPassInvalid: () => void;
}

// The video the patient sends: paused by the quality policy or the manual "Só áudio" (the camera button only hides the
// picture with track.enabled and blocks the automatic resume).
const pauseOf = (q: QualityState) => ({ paused: q.manual || q.autoPaused, automatic: !q.manual && q.autoPaused });

// The patient's side of the call: hub connection, Join (with retries), the answering RTCPeerConnection, the outgoing
// video's quality loop, the wake lock and the provider's notices. A plain Offer (restart=false) comes from a new
// provider connection, so the old peer is closed and a new one answers; a restart Offer (restart=true) is an ICE restart
// on the same connection and is answered on the live peer. Nothing here logs SDP, ICE, stats, names or the token.
export function useRoomCall({ token, roomId, ice, localStream, onPassInvalid }: Options) {
  const [state, dispatch] = useReducer(callReducer, "patient", initialCallState);
  // A new object per received track, so a stream that gains its video track re-renders.
  const [remote, setRemote] = useState<RemoteMedia | null>(null);
  const [attempt, setAttempt] = useState(0);
  const [quality, setQuality] = useState<QualityState>(initialQuality);
  const [remoteVideo, setRemoteVideo] = useState<RemoteVideoPause>(null);
  const [movedExternal, setMovedExternal] = useState(false);
  const hubRef = useRef<PatientRoomConnection | null>(null);
  const peerRef = useRef<RoomPeer | null>(null);
  const shutdownRef = useRef<() => void>(noop);
  const passInvalidRef = useRef(onPassInvalid);
  const qualityRef = useRef<QualityState>(quality);
  // Whether the current peer's video sender is paused (replaceTrack(null)); a new peer starts sending.
  const senderPausedRef = useRef(false);
  // The last VideoPaused state told to the provider.
  const toldRef = useRef({ paused: false, automatic: false });
  // After MovedToExternal(true) the notice stays until MovedToExternal(false), or until the provider is back with a new
  // connection (a reloaded page): a PeerJoined, then media connected. A provider still external tells it again after its
  // Join, so the notice comes back.
  const movedRef = useRef<"no" | "moved" | "back">("no");

  useEffect(() => {
    passInvalidRef.current = onPassInvalid;
  }, [onPassInvalid]);

  // Brings the sender and the provider's notice in line with the quality state. force: tell the provider again (a new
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
    // disposed: this connection is finished (shutdown). unmounted: the effect itself is gone (no dispatch at all).
    let disposed = false;
    let unmounted = false;
    let peer: RoomPeer | null = null;
    let answered: RoomPeer | null = null;
    let early: RoomIceCandidateDto[] = [];
    let rejoinTimer: ReturnType<typeof setTimeout> | undefined;
    let relayTimer: ReturnType<typeof setTimeout> | undefined;
    let negotiationTimer: ReturnType<typeof setTimeout> | undefined;
    let rejoins = 0;

    const closePeer = () => {
      clearTimeout(relayTimer);
      clearTimeout(negotiationTimer);
      peer?.close();
      peer = null;
      peerRef.current = null;
      early = [];
      if (!disposed) setRemote(null);
    };

    const shutdown = () => {
      clearTimeout(rejoinTimer);
      closePeer();
      disposed = true;
      const hub = hubRef.current;
      hubRef.current = null;
      void hub?.stop();
    };

    // The hub could not connect or gave up. The negotiate error does not carry the status (signalr wraps a 401 in
    // FailedToNegotiateWithServerError), so ask the link itself whether this pass still opens this room: if it does,
    // the problem is the network ("Conexão perdida" + retry); if not, start over from the link. Never a retry loop on
    // a dead pass.
    const lost = () => {
      shutdown();
      publicRoomApi
        .view(token)
        .then((v) => {
          if (unmounted) return;
          if (v.state === "open" && v.roomId === roomId) dispatch({ type: "hub_closed" });
          else passInvalidRef.current();
        })
        .catch((e) => {
          if (unmounted) return;
          if (e instanceof ApiError && (e.status === 410 || e.status === 404)) passInvalidRef.current();
          else dispatch({ type: "hub_closed" });
        });
    };

    const checkRelay = (p: RoomPeer) => {
      clearTimeout(relayTimer);
      relayTimer = setTimeout(async () => {
        const relay = await p.usesRelay();
        if (disposed || p.closed || relay === null) return;
        dispatch({ type: "relay", relay });
        if (relay) void hubRef.current?.client.reportRelay(true).catch(noop);
      }, RELAY_CHECK_DELAY_MS);
    };

    const newPeer = (): RoomPeer => {
      closePeer();
      const p = createRoomPeer({
        iceServers: toRtcIceServers(ice.iceServers),
        iceTransportPolicy: ice.iceTransportPolicy,
        localStream,
        onLocalDescription: (type, sdp) => {
          if (type === "answer") void hubRef.current?.client.answer(sdp).catch(noop);
        },
        onLocalCandidate: (candidate) => void hubRef.current?.client.iceCandidate(candidate).catch(noop),
        onRemoteStream: (stream) => {
          if (!disposed) setRemote({ stream, hasVideo: stream.getVideoTracks().length > 0 });
        },
        onConnectionState: (s) => {
          if (disposed) return;
          dispatch({ type: "media_state", state: s });
          if (s === "connected") {
            clearTimeout(negotiationTimer);
            checkRelay(p);
            syncVideo(true);
            if (movedRef.current === "back") {
              movedRef.current = "no";
              setMovedExternal(false);
            }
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
      return p;
    };

    const afterJoin = (status: RoomJoinStatus) => {
      if (disposed) return;
      dispatch({ type: "join_ack", status });
      switch (status) {
        case "ok":
          rejoins = 0;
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
          // revoked, ended, not_open, not_found, forbidden: nothing more on this connection.
          shutdown();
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

    const hub = createPatientRoomConnection(
      {
        onAdmitted: () => dispatch({ type: "admitted" }),
        onPeerJoined: () => {
          // The provider (re)connected: a new offer follows, and it tells its video state again if paused.
          closePeer();
          setRemoteVideo(null);
          if (movedRef.current === "moved") movedRef.current = "back";
          dispatch({ type: "peer_joined" });
          negotiationTimer = setTimeout(() => {
            if (!disposed && peer?.connection.connectionState !== "connected") dispatch({ type: "media_state", state: "failed" });
          }, NEGOTIATION_TIMEOUT_MS);
        },
        onPeerLeft: () => {
          closePeer();
          setRemoteVideo(null);
          dispatch({ type: "peer_left" });
        },
        onRecording: (recording) => {
          if (!disposed) dispatch({ type: "recording", recording });
        },
        onReplaced: () => {
          dispatch({ type: "replaced" });
          shutdown();
        },
        onEnded: (reason) => {
          dispatch({ type: "ended", reason });
          shutdown();
        },
        onOffer: (sdp, restart) => {
          if (disposed) return;
          const pending = early;
          early = [];
          // An ICE restart on the connection already answered: renegotiate it (acceptOffer is serialised, so a restart
          // arriving while an answer is being made waits for it).
          if (restart && peer && !peer.closed && answered === peer) {
            const live = peer;
            pending.forEach((c) => void live.addRemoteCandidate(c));
            live.acceptOffer(sdp).catch(() => {
              if (!disposed && !live.closed) dispatch({ type: "media_state", state: "failed" });
            });
            return;
          }
          // A plain offer (or a restart with no live peer) comes from a new provider connection: start over (this also
          // keeps two first offers from ever running on the same connection).
          const p = peer && answered !== peer ? peer : newPeer();
          answered = p;
          pending.forEach((c) => void p.addRemoteCandidate(c));
          p.acceptOffer(sdp).catch(() => {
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
        onMovedToExternal: (external) => {
          if (disposed) return;
          // true: the provider carries on elsewhere; false ("Voltar para a sala"): the notice clears at once.
          movedRef.current = external ? "moved" : "no";
          setMovedExternal(external);
        },
      },
      {
        onReconnecting: () => {
          // The media can keep flowing peer to peer while the signalling reconnects: the peer stays.
          if (!disposed) dispatch({ type: "hub_reconnecting" });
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
    shutdownRef.current = shutdown;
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
      shutdown();
    };
  }, [token, roomId, ice, localStream, attempt, syncVideo]);

  const phase = callPhase(state);
  const sendsVideo = (localStream?.getVideoTracks().length ?? 0) > 0;

  // The quality loop (spec 2026-11-26 §4): every 2 s during the call, a stats sample of the outgoing video feeds the
  // policy, which may pause the video (automatic) or bring it back after a stable period. No stats value is logged.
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

  // The screen stays awake in the waiting room and the call; the browser drops the lock when the page is hidden, so it
  // is asked for again when the page is visible. Unsupported or refused: nothing.
  const [wakeLock] = useState(createWakeLock);
  const awake = WAKE_PHASES.includes(phase);
  useEffect(() => {
    if (!awake) {
      wakeLock.release();
      return;
    }
    void wakeLock.acquire();
    const onVisible = () => {
      if (document.visibilityState === "visible") void wakeLock.acquire();
    };
    document.addEventListener("visibilitychange", onVisible);
    return () => document.removeEventListener("visibilitychange", onVisible);
  }, [awake, wakeLock]);
  useEffect(() => () => wakeLock.release(), [wakeLock]);

  // Leaves on purpose: the provider gets PeerLeft; the link still works within the window.
  const leave = useCallback(async () => {
    dispatch({ type: "leave" });
    await hubRef.current?.client.leave().catch(noop);
    shutdownRef.current();
  }, []);

  // The simple retry: a new hub connection takes the seat over, and the provider sends a new offer when PeerJoined
  // reaches it.
  const retry = useCallback(() => {
    dispatch({ type: "retry" });
    setAttempt((n) => n + 1);
  }, []);

  // "Só áudio": pauses the video until turned off (never resumed by the policy).
  const setAudioOnly = useCallback((on: boolean) => updateQuality(setManualAudioOnly(qualityRef.current, on).state), [updateQuality]);

  // The camera button (track.enabled in the caller): off blocks the automatic resume.
  const setCameraOff = useCallback((off: boolean) => updateQuality(qualityCameraOff(qualityRef.current, off)), [updateQuality]);

  return {
    state,
    phase,
    remote,
    leave,
    retry,
    audioOnly: quality.manual,
    setAudioOnly,
    setCameraOff,
    // "Conexão fraca — vídeo pausado para manter o áudio": shown only for the automatic pause.
    videoPausedAuto: quality.autoPaused && !quality.manual,
    remoteVideo,
    movedExternal,
  };
}
