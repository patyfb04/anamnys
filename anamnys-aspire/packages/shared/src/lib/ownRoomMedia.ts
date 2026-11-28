import type { RememberedDevices } from "@anamnys/shared/lib/ownRoomDevices";
import { classifyMediaError, type DeviceStatus } from "@anamnys/shared/lib/ownRoomPrejoin";

// Own room: local media for the pre-join check and the call (design/specs/2026-11-21-own-room-call-design.md §1).
// Framework-free browser helpers shared by the patient and provider apps; rmsLevel is pure.

export interface LocalMedia {
  // null when not even the microphone could be opened.
  stream: MediaStream | null;
  mic: DeviceStatus;
  camera: DeviceStatus;
}

export type GetUserMedia = (constraints: MediaStreamConstraints) => Promise<MediaStream>;

export const ROOM_AUDIO: MediaTrackConstraints = { echoCancellation: true, noiseSuppression: true, autoGainControl: true };
export const ROOM_VIDEO: MediaTrackConstraints = { facingMode: "user", width: { ideal: 1280 }, height: { ideal: 720 } };

const browserGetUserMedia: GetUserMedia = (c) => navigator.mediaDevices.getUserMedia(c);

// Asks for the microphone and camera together (one prompt); when that fails, for the microphone alone, so a refused or
// broken camera still lets the person in audio-only. The camera's status is then the first failure's — but only when the
// microphone alone works: if it fails too, the first failure may have been the microphone's, so the camera stays
// "pending" (unknown) rather than reported broken.
export async function acquireLocalMedia(getUserMedia: GetUserMedia = browserGetUserMedia): Promise<LocalMedia> {
  let firstError: unknown;
  try {
    const stream = await getUserMedia({ audio: ROOM_AUDIO, video: ROOM_VIDEO });
    return {
      stream,
      mic: stream.getAudioTracks().length > 0 ? "ok" : "not_found",
      camera: stream.getVideoTracks().length > 0 ? "ok" : "not_found",
    };
  } catch (e) {
    firstError = e;
  }
  try {
    const stream = await getUserMedia({ audio: ROOM_AUDIO });
    return { stream, mic: "ok", camera: classifyMediaError(firstError) };
  } catch (e) {
    // A refusal covers both devices (one prompt); any other failure says nothing certain about the camera.
    const mic = classifyMediaError(e);
    const first = classifyMediaError(firstError);
    return { stream: null, mic, camera: mic === "denied" && first === "denied" ? "denied" : "pending" };
  }
}

// The fast rejoin (design/specs/2026-11-26-own-room-resilience-design.md §2): asks for the devices remembered for this
// room, audio-only when the check ended audio-only. A remembered id that is gone (OverconstrainedError/NotFoundError)
// is dropped and the default device asked for instead. Any other failure, or a stream missing a track it should have,
// gives null: the caller falls back to the full pre-join check.
export async function acquireRememberedMedia(
  remembered: RememberedDevices,
  getUserMedia: GetUserMedia = browserGetUserMedia,
): Promise<LocalMedia | null> {
  const withId = (base: MediaTrackConstraints, id: string | null, useIds: boolean): MediaTrackConstraints =>
    useIds && id ? { ...base, deviceId: { exact: id } } : base;
  const constraints = (useIds: boolean): MediaStreamConstraints => ({
    audio: withId(ROOM_AUDIO, remembered.audioInputId, useIds),
    ...(remembered.audioOnly ? {} : { video: withId(ROOM_VIDEO, remembered.videoInputId, useIds) }),
  });
  const hasIds = remembered.audioInputId !== null || (!remembered.audioOnly && remembered.videoInputId !== null);
  let stream: MediaStream;
  try {
    stream = await getUserMedia(constraints(true));
  } catch (e) {
    if (!hasIds || classifyMediaError(e) !== "not_found") return null;
    try {
      stream = await getUserMedia(constraints(false));
    } catch {
      return null;
    }
  }
  const hasVideo = stream.getVideoTracks().length > 0;
  if (stream.getAudioTracks().length === 0 || (!remembered.audioOnly && !hasVideo)) {
    stopStream(stream);
    return null;
  }
  return { stream, mic: "ok", camera: hasVideo ? "ok" : "not_found" };
}

// The ids to remember from the stream the pre-join check ended with (null when a kind is missing or unknown).
export function devicesOf(stream: MediaStream | null, audioOnly: boolean): RememberedDevices {
  const idOf = (track: MediaStreamTrack | undefined) => track?.getSettings().deviceId || null;
  return {
    audioInputId: idOf(stream?.getAudioTracks()[0]),
    videoInputId: audioOnly ? null : idOf(stream?.getVideoTracks()[0]),
    audioOnly,
  };
}

export function stopStream(stream: MediaStream | null | undefined): void {
  stream?.getTracks().forEach((t) => t.stop());
}

type AudioContextCtor = typeof AudioContext;

function audioContextCtor(): AudioContextCtor | null {
  if (typeof AudioContext === "function") return AudioContext;
  if (typeof window === "undefined") return null;
  return (window as unknown as { webkitAudioContext?: AudioContextCtor }).webkitAudioContext ?? null;
}

// Pure: a 0..1 loudness from time-domain samples (-1..1), with a curve so normal speech fills most of the meter.
export function rmsLevel(samples: Float32Array): number {
  if (samples.length === 0) return 0;
  let sum = 0;
  for (let i = 0; i < samples.length; i++) sum += samples[i] * samples[i];
  const rms = Math.sqrt(sum / samples.length);
  return Math.min(1, Math.sqrt(rms) * 1.6);
}

export interface LevelMeter {
  stop: () => void;
  // Starts the AudioContext; call it from a tap or click (browsers keep a context created without one suspended).
  resume: () => Promise<void>;
  // Whether the meter is actually measuring (the AudioContext is "running").
  running: () => boolean;
}

// The microphone level meter (WebAudio): calls onLevel (0..1) about every animation frame until stop. onRunningChange
// reports whether the AudioContext runs: false means the browser is waiting for a tap (call resume from one) and the
// bar cannot move. Returns null without WebAudio or without an audio track.
export function createLevelMeter(
  stream: MediaStream,
  onLevel: (level: number) => void,
  onRunningChange?: (running: boolean) => void,
): LevelMeter | null {
  const Ctor = audioContextCtor();
  if (!Ctor || stream.getAudioTracks().length === 0) return null;
  const ctx = new Ctor();
  const report = () => onRunningChange?.(ctx.state === "running");
  ctx.onstatechange = report;
  report();
  void ctx.resume().catch(() => undefined);
  const source = ctx.createMediaStreamSource(stream);
  const analyser = ctx.createAnalyser();
  analyser.fftSize = 1024;
  source.connect(analyser);
  const samples = new Float32Array(analyser.fftSize);
  let frame = 0;
  let stopped = false;
  const tick = () => {
    if (stopped) return;
    analyser.getFloatTimeDomainData(samples);
    onLevel(rmsLevel(samples));
    frame = requestAnimationFrame(tick);
  };
  frame = requestAnimationFrame(tick);
  return {
    stop: () => {
      stopped = true;
      cancelAnimationFrame(frame);
      ctx.onstatechange = null;
      source.disconnect();
      void ctx.close().catch(() => undefined);
    },
    resume: () => (stopped ? Promise.resolve() : ctx.resume().catch(() => undefined)),
    running: () => ctx.state === "running",
  };
}

// The speaker test: a short soft tone. Call it from a click (browsers only play sound after a user gesture).
export async function playTestTone(durationMs = 1200, frequency = 440): Promise<void> {
  const Ctor = audioContextCtor();
  if (!Ctor) return;
  const ctx = new Ctor();
  try {
    await ctx.resume();
    const osc = ctx.createOscillator();
    const gain = ctx.createGain();
    osc.type = "sine";
    osc.frequency.value = frequency;
    const end = ctx.currentTime + durationMs / 1000;
    gain.gain.setValueAtTime(0, ctx.currentTime);
    gain.gain.linearRampToValueAtTime(0.2, ctx.currentTime + 0.05);
    gain.gain.setValueAtTime(0.2, end - 0.1);
    gain.gain.linearRampToValueAtTime(0, end);
    osc.connect(gain).connect(ctx.destination);
    osc.start();
    osc.stop(end);
    await new Promise<void>((resolve) => {
      osc.onended = () => resolve();
    });
  } finally {
    await ctx.close().catch(() => undefined);
  }
}
