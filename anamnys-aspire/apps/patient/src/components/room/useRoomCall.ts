import { useCallback, useEffect, useReducer, useRef, useState } from "react";
import { ApiError } from "@anamnys/shared/api/client";
import { publicRoomApi, type RoomIce } from "@anamnys/shared/api/ownRoom";
import { callPhase, callReducer, initialCallState } from "@anamnys/shared/lib/ownRoomCall";
import type { RoomIceCandidateDto, RoomJoinStatus } from "@anamnys/shared/lib/ownRoomHub";
import { createRoomPeer, toRtcIceServers, type RoomPeer } from "@anamnys/shared/lib/ownRoomPeer";
import { createPatientRoomConnection, type PatientRoomConnection } from "@/lib/roomHub";

// Waits before retrying a Join answered occupied/not_joined (the old seat frees when the server notices the old
// connection is gone); after the last one the connection counts as lost and the retry button takes over.
const REJOIN_DELAYS_MS = [1000, 2000, 4000, 8000, 10000, 10000];
// The selected candidate pair settles a moment after "connected".
const RELAY_CHECK_DELAY_MS = 1500;
// PeerJoined without media "connected" by then (no offer came, or ICE never completed): show the retry overlay.
const NEGOTIATION_TIMEOUT_MS = 20000;

const noop = () => undefined;

export interface RemoteMedia {
  stream: MediaStream;
  hasVideo: boolean;
}

interface Options {
  token: string;
  roomId: string;
  ice: RoomIce;
  localStream: MediaStream | null;
  // The room pass no longer works for this room (window closed, room ended, link renewed, cookie gone): start over from
  // the link, whose view then shows the birth-date step or the closed/dead screen.
  onPassInvalid: () => void;
}

// The patient's side of the call: hub connection, Join (with retries), and the answering RTCPeerConnection. The
// provider offers once per PeerJoined and never renegotiates the same RTCPeerConnection; a PeerJoined during a call
// means a new connection on the other side, so the old peer is closed and the next Offer builds a new one. Nothing here
// logs SDP, ICE or the token.
export function useRoomCall({ token, roomId, ice, localStream, onPassInvalid }: Options) {
  const [state, dispatch] = useReducer(callReducer, "patient", initialCallState);
  // A new object per received track, so a stream that gains its video track re-renders.
  const [remote, setRemote] = useState<RemoteMedia | null>(null);
  const [attempt, setAttempt] = useState(0);
  const hubRef = useRef<PatientRoomConnection | null>(null);
  const shutdownRef = useRef<() => void>(noop);
  const passInvalidRef = useRef(onPassInvalid);

  useEffect(() => {
    passInvalidRef.current = onPassInvalid;
  }, [onPassInvalid]);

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
          }
        },
      });
      peer = p;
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
          // The provider (re)connected: a new offer follows.
          closePeer();
          dispatch({ type: "peer_joined" });
          negotiationTimer = setTimeout(() => {
            if (!disposed && peer?.connection.connectionState !== "connected") dispatch({ type: "media_state", state: "failed" });
          }, NEGOTIATION_TIMEOUT_MS);
        },
        onPeerLeft: () => {
          closePeer();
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
        onOffer: (sdp) => {
          if (disposed) return;
          // One offer per peer: any further offer comes from a new provider connection, so start over (this also
          // keeps two acceptOffer calls from ever running on the same connection).
          const pending = early;
          const p = peer && answered !== peer ? peer : newPeer();
          answered = p;
          pending.forEach((c) => void p.addRemoteCandidate(c));
          early = [];
          p.acceptOffer(sdp).catch(() => {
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
  }, [token, roomId, ice, localStream, attempt]);

  // Leaves on purpose: the provider gets PeerLeft; the link still works within the window.
  const leave = useCallback(async () => {
    dispatch({ type: "leave" });
    await hubRef.current?.client.leave().catch(noop);
    shutdownRef.current();
  }, []);

  // The simple retry of H2-1 (a full ICE restart is H2-2): a new hub connection takes the seat over, and the provider
  // sends a new offer when PeerJoined reaches it.
  const retry = useCallback(() => {
    dispatch({ type: "retry" });
    setAttempt((n) => n + 1);
  }, []);

  return { state, phase: callPhase(state), remote, leave, retry };
}
