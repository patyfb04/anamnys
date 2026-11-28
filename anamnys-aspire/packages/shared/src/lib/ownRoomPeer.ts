import type { RoomIceCandidateDto } from "@anamnys/shared/lib/ownRoomHub";

// Own room: the WebRTC peer helper shared by the patient and provider apps (design/specs/2026-11-21-own-room-call-
// design.md §1, §3). Framework-free. The provider offers when it receives PeerJoined("patient"); the patient answers. No
// SDP, ICE candidate or stats value is ever logged or stored here; callers pass them to the hub and nowhere else.

export interface RoomPeerOptions {
  // From GET /api/public/room/{token}/ice or the provider's GET .../room (our STUN/TURN only, never a public STUN).
  iceServers: RTCIceServer[];
  // "relay" only with the development option OwnRoom:ForceRelay.
  iceTransportPolicy?: RTCIceTransportPolicy;
  // Its tracks are sent as they are; toggling track.enabled mutes or hides without renegotiating.
  localStream?: MediaStream | null;
  onLocalDescription: (type: "offer" | "answer", sdp: string) => void;
  // Each local candidate as RTCIceCandidate.toJSON(); the final null candidate is not passed on.
  onLocalCandidate: (candidate: RoomIceCandidateDto) => void;
  onRemoteStream: (stream: MediaStream) => void;
  onConnectionState?: (state: RTCPeerConnectionState) => void;
}

export interface RoomPeer {
  readonly connection: RTCPeerConnection;
  readonly closed: boolean;
  // Offerer (provider). Asks to receive audio and video even when this side sends neither (audio-only, no camera).
  // Call it once per peer: a plain offer (restart=false) means a new connection to the other side (see RoomHubHandlers).
  makeOffer: () => Promise<void>;
  // Offerer (provider): an ICE restart on this same connection. Hands the new offer to onLocalDescription; the caller
  // sends it with restart=true.
  restartIce: () => Promise<void>;
  // Answerer (patient). Safe to call again on the same connection (an ICE restart offer): calls are serialised, so two
  // never overlap.
  acceptOffer: (sdp: string) => Promise<void>;
  acceptAnswer: (sdp: string) => Promise<void>;
  // Queued until the remote description is set; a candidate the browser rejects is dropped silently.
  addRemoteCandidate: (candidate: RoomIceCandidateDto) => Promise<void>;
  // Whether the selected candidate pair goes through TURN (report it with the hub's ReportRelay); null when unknown.
  usesRelay: () => Promise<boolean | null>;
  // Sends the local video (on) or stops sending it (off: replaceTrack(null)) without renegotiating. No-op when this
  // peer has no local video.
  setVideoSending: (on: boolean) => Promise<void>;
  // The raw stats entries (never log them); [] when closed or when the browser fails.
  stats: () => Promise<StatsLike[]>;
  close: () => void;
}

export function createRoomPeer(options: RoomPeerOptions): RoomPeer {
  const pc = new RTCPeerConnection({
    iceServers: options.iceServers,
    iceTransportPolicy: options.iceTransportPolicy ?? "all",
  });
  let closed = false;
  const pending: RTCIceCandidateInit[] = [];
  let fallbackRemote: MediaStream | null = null;

  const local = options.localStream;
  let videoSender: RTCRtpSender | null = null;
  let videoTrack: MediaStreamTrack | null = null;
  if (local) {
    local.getTracks().forEach((track) => {
      const sender = pc.addTrack(track, local);
      if (track.kind === "video") {
        videoSender = sender;
        videoTrack = track;
      }
    });
  }
  let answerChain: Promise<unknown> = Promise.resolve();
  // acceptOffer calls queued or running whose remote description is not set yet (answerer side only).
  let accepting = 0;

  pc.onicecandidate = (e) => {
    if (closed || !e.candidate || !e.candidate.candidate) return;
    const json = e.candidate.toJSON();
    options.onLocalCandidate({
      candidate: json.candidate ?? "",
      sdpMid: json.sdpMid ?? null,
      sdpMLineIndex: json.sdpMLineIndex ?? null,
      usernameFragment: json.usernameFragment ?? null,
    });
  };
  pc.ontrack = (e) => {
    if (closed) return;
    if (e.streams[0]) {
      options.onRemoteStream(e.streams[0]);
      return;
    }
    fallbackRemote ??= new MediaStream();
    fallbackRemote.addTrack(e.track);
    options.onRemoteStream(fallbackRemote);
  };
  pc.onconnectionstatechange = () => {
    if (!closed) options.onConnectionState?.(pc.connectionState);
  };

  const flush = async () => {
    for (const candidate of pending.splice(0)) {
      await pc.addIceCandidate(candidate).catch(() => undefined);
    }
  };

  const ensureReceive = (kind: "audio" | "video") => {
    const has = pc.getTransceivers().some((t) => t.receiver.track?.kind === kind);
    if (!has) pc.addTransceiver(kind, { direction: "recvonly" });
  };

  return {
    connection: pc,
    get closed() {
      return closed;
    },
    makeOffer: async () => {
      ensureReceive("audio");
      ensureReceive("video");
      const offer = await pc.createOffer();
      await pc.setLocalDescription(offer);
      if (!closed && pc.localDescription) options.onLocalDescription("offer", pc.localDescription.sdp);
    },
    restartIce: async () => {
      if (closed) return;
      pc.restartIce();
      const offer = await pc.createOffer({ iceRestart: true });
      await pc.setLocalDescription(offer);
      if (!closed && pc.localDescription) options.onLocalDescription("offer", pc.localDescription.sdp);
    },
    acceptOffer: (sdp) => {
      // Held synchronously, so candidates for this offer (an ICE restart's new ufrag) that arrive before its remote
      // description is set wait in `pending` instead of being applied to the old description and dropped.
      accepting++;
      let held = true;
      const release = () => {
        if (!held) return;
        held = false;
        accepting--;
      };
      const run = answerChain.then(async () => {
        try {
          if (closed) return;
          await pc.setRemoteDescription({ type: "offer", sdp });
          release();
          await flush();
          const answer = await pc.createAnswer();
          await pc.setLocalDescription(answer);
          if (!closed && pc.localDescription) options.onLocalDescription("answer", pc.localDescription.sdp);
        } finally {
          release();
        }
      });
      answerChain = run.catch(() => undefined);
      return run;
    },
    acceptAnswer: async (sdp) => {
      await pc.setRemoteDescription({ type: "answer", sdp });
      await flush();
    },
    addRemoteCandidate: async (candidate) => {
      if (closed) return;
      const init: RTCIceCandidateInit = {
        candidate: candidate.candidate,
        sdpMid: candidate.sdpMid ?? null,
        sdpMLineIndex: candidate.sdpMLineIndex ?? null,
        usernameFragment: candidate.usernameFragment ?? null,
      };
      if (!pc.remoteDescription || accepting > 0) {
        pending.push(init);
        return;
      }
      await pc.addIceCandidate(init).catch(() => undefined);
    },
    usesRelay: async () => {
      if (closed) return null;
      try {
        const report = await pc.getStats();
        return selectedPairUsesRelay(Array.from(report.values()) as StatsLike[]);
      } catch {
        return null;
      }
    },
    setVideoSending: async (on) => {
      if (closed || !videoSender || !videoTrack) return;
      await videoSender.replaceTrack(on ? videoTrack : null);
    },
    stats: async () => {
      if (closed) return [];
      try {
        const report = await pc.getStats();
        return Array.from(report.values()) as StatsLike[];
      } catch {
        return [];
      }
    },
    close: () => {
      if (closed) return;
      closed = true;
      pending.length = 0;
      pc.onicecandidate = null;
      pc.ontrack = null;
      pc.onconnectionstatechange = null;
      pc.close();
    },
  };
}

// One entry of an RTCStatsReport, as far as the relay check reads it.
export interface StatsLike {
  id: string;
  type: string;
  [key: string]: unknown;
}

// Pure: whether the selected candidate pair uses a relay candidate on either end (getStats "transport"
// selectedCandidatePairId, else the candidate-pair marked selected, else the nominated succeeded one). null: no pair yet.
export function selectedPairUsesRelay(reports: Iterable<StatsLike>): boolean | null {
  const byId = new Map<string, StatsLike>();
  for (const r of reports) byId.set(r.id, r);
  let pair: StatsLike | undefined;
  for (const r of byId.values()) {
    if (r.type === "transport" && typeof r.selectedCandidatePairId === "string") {
      pair = byId.get(r.selectedCandidatePairId);
      if (pair) break;
    }
  }
  if (!pair) {
    const pairs = [...byId.values()].filter((r) => r.type === "candidate-pair");
    pair = pairs.find((p) => p.selected === true) ?? pairs.find((p) => p.nominated === true && p.state === "succeeded");
  }
  if (!pair) return null;
  const local = typeof pair.localCandidateId === "string" ? byId.get(pair.localCandidateId) : undefined;
  const remote = typeof pair.remoteCandidateId === "string" ? byId.get(pair.remoteCandidateId) : undefined;
  if (!local && !remote) return null;
  return local?.candidateType === "relay" || remote?.candidateType === "relay";
}

export type IceCandidateType = "host" | "srflx" | "prflx" | "relay" | "unknown";

// Pure: a candidate's type, from RTCIceCandidate.type or the "typ <type>" field of its candidate line.
export function candidateTypeOf(candidate: { type?: string | null; candidate?: string | null }): IceCandidateType {
  const raw = candidate.type ?? /\btyp (\w+)/.exec(candidate.candidate ?? "")?.[1];
  return raw === "host" || raw === "srflx" || raw === "prflx" || raw === "relay" ? raw : "unknown";
}

export interface ConnectivityProbe {
  // Our TURN answered with a relay candidate.
  relay: boolean;
  // Our STUN answered (a server-reflexive candidate).
  srflx: boolean;
}

// The pre-join connectivity test: gathers ICE with our servers on a throwaway connection and looks for a relay
// candidate. Stops at the first relay candidate, when gathering completes, or after timeoutMs. Rejects only when the
// browser cannot even start the gathering.
export async function probeConnectivity(iceServers: RTCIceServer[], timeoutMs = 8000): Promise<ConnectivityProbe> {
  const pc = new RTCPeerConnection({ iceServers, iceTransportPolicy: "all" });
  const found: ConnectivityProbe = { relay: false, srflx: false };
  try {
    await new Promise<void>((resolve, reject) => {
      const timer = setTimeout(resolve, timeoutMs);
      const done = () => {
        clearTimeout(timer);
        resolve();
      };
      pc.onicecandidate = (e) => {
        if (!e.candidate) {
          done();
          return;
        }
        const type = candidateTypeOf(e.candidate);
        if (type === "srflx") found.srflx = true;
        if (type === "relay") {
          found.relay = true;
          done();
        }
      };
      pc.onicegatheringstatechange = () => {
        if (pc.iceGatheringState === "complete") done();
      };
      pc.createDataChannel("probe");
      pc.createOffer()
        .then((offer) => pc.setLocalDescription(offer))
        .catch((e) => {
          clearTimeout(timer);
          reject(e);
        });
    });
  } finally {
    pc.onicecandidate = null;
    pc.onicegatheringstatechange = null;
    pc.close();
  }
  return found;
}

// The server's ICE servers as RTCIceServer (the API answers { urls, username?, credential? } already).
export function toRtcIceServers(servers: { urls: string[]; username?: string; credential?: string }[]): RTCIceServer[] {
  return servers.map((s) => ({
    urls: s.urls,
    ...(s.username ? { username: s.username } : {}),
    ...(s.credential ? { credential: s.credential } : {}),
  }));
}
