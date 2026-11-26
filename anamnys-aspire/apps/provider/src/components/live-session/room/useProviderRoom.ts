import { useCallback, useEffect, useReducer, useRef, useState } from "react";
import type { RoomIce } from "@anamnys/shared/api/ownRoom";
import { callPhase, callReducer, initialCallState } from "@anamnys/shared/lib/ownRoomCall";
import type { RoomAdmitStatus, RoomIceCandidateDto, RoomJoinStatus } from "@anamnys/shared/lib/ownRoomHub";
import { createRoomPeer, toRtcIceServers, type RoomPeer } from "@anamnys/shared/lib/ownRoomPeer";
import { createProviderRoomConnection, type ProviderRoomConnection } from "@/lib/signalr";

// A Join answered occupied/not_joined is retried with these waits (the old seat frees when the server notices the old
// connection is gone); after the last one the connection counts as lost and "Tentar de novo" takes over.
const REJOIN_DELAYS_MS = [1000, 2000, 4000, 8000, 10000, 10000];
// The selected candidate pair settles a moment after "connected".
const RELAY_CHECK_DELAY_MS = 1500;
// PeerJoined without media "connected" by then: show the reconnecting notice with the retry.
const NEGOTIATION_TIMEOUT_MS = 20000;

const noop = () => undefined;

export interface RemoteMedia {
  stream: MediaStream;
  // A live video track arrived (the patient's answer sends video). False: "paciente sem câmera".
  hasVideo: boolean;
}

interface Options {
  roomId: string;
  ice: RoomIce;
  localStream: MediaStream | null;
}

const liveVideo = (stream: MediaStream) => stream.getVideoTracks().some((t) => t.readyState === "live");

// The provider's side of the own room (H2-1): hub connection, Join (with retries), admission, and the offering
// RTCPeerConnection. Rule shared with the patient app: one offer per PeerJoined("patient"), on a new
// RTCPeerConnection; the provider never renegotiates the same one (an ICE restart is H2-2). Nothing here logs SDP, ICE
// or stats.
export function useProviderRoom({ roomId, ice, localStream }: Options) {
  const [state, dispatch] = useReducer(callReducer, "provider", initialCallState);
  const [remote, setRemote] = useState<RemoteMedia | null>(null);
  // The patient left (PeerLeft): from the call, or from the waiting room before being admitted.
  const [patientLeft, setPatientLeft] = useState<"call" | "waiting" | null>(null);
  const [attempt, setAttempt] = useState(0);
  const hubRef = useRef<ProviderRoomConnection | null>(null);
  const joinedRef = useRef(false);
  const shutdownRef = useRef<() => void>(noop);
  // What "Gravar sessão" says now (SetRecording); re-sent after every accepted Join.
  const recordingRef = useRef(false);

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
    joinedRef.current = false;

    const closePeer = () => {
      clearTimeout(relayTimer);
      clearTimeout(negotiationTimer);
      peer?.close();
      peer = null;
      early = [];
      if (!unmounted) setRemote(null);
    };

    const shutdown = (leave: boolean) => {
      clearTimeout(rejoinTimer);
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

    // A new peer connection for this PeerJoined, and its one offer.
    const offer = () => {
      closePeer();
      const p = createRoomPeer({
        iceServers: toRtcIceServers(ice.iceServers),
        iceTransportPolicy: ice.iceTransportPolicy,
        localStream,
        onLocalDescription: (type, sdp) => {
          if (type === "offer") void hubRef.current?.client.offer(sdp).catch(noop);
        },
        onLocalCandidate: (candidate) => void hubRef.current?.client.iceCandidate(candidate).catch(noop),
        onRemoteStream: (stream) => {
          if (!disposed) setRemote({ stream, hasVideo: liveVideo(stream) });
        },
        onConnectionState: (s) => {
          if (disposed) return;
          dispatch({ type: "media_state", state: s });
          if (s === "connected") {
            clearTimeout(negotiationTimer);
            checkRelay(p);
          }
        },
      });
      peer = p;
      const pending = early;
      early = [];
      pending.forEach((c) => void p.addRemoteCandidate(c));
      p.makeOffer().catch(() => {
        if (!disposed && !p.closed) dispatch({ type: "media_state", state: "failed" });
      });
      negotiationTimer = setTimeout(() => {
        if (!disposed && peer === p && p.connection.connectionState !== "connected") {
          dispatch({ type: "media_state", state: "failed" });
        }
      }, NEGOTIATION_TIMEOUT_MS);
    };

    const afterJoin = (status: RoomJoinStatus) => {
      if (disposed) return;
      dispatch({ type: "join_ack", status });
      switch (status) {
        case "ok":
          rejoins = 0;
          joinedRef.current = true;
          // Both values: the server keeps the flag across a takeover, so a pause made while reconnecting must reach it.
          void hubRef.current?.client.setRecording(recordingRef.current).catch(noop);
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
          patientInCall = true;
          dispatch({ type: "peer_joined" });
          relayReported = false;
          offer();
        },
        onPeerLeft: (role) => {
          if (disposed || role !== "patient") return;
          closePeer();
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
          p.acceptAnswer(sdp).catch(() => {
            if (!disposed && !p.closed) dispatch({ type: "media_state", state: "failed" });
          });
        },
        onIceCandidate: (candidate) => {
          if (disposed) return;
          if (peer) void peer.addRemoteCandidate(candidate);
          else early.push(candidate);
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
  }, [roomId, ice, localStream, attempt]);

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

  return { state, phase: callPhase(state), remote, patientLeft, admit, end, leave, retry, setRecording };
}
