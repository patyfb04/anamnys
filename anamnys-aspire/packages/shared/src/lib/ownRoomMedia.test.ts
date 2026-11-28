import { describe, expect, it } from "vitest";
import { acquireRememberedMedia, devicesOf, ROOM_AUDIO, ROOM_VIDEO } from "./ownRoomMedia";

interface FakeTrack {
  kind: "audio" | "video";
  stopped: boolean;
  stop: () => void;
  getSettings: () => { deviceId?: string };
}

function track(kind: "audio" | "video", deviceId?: string): FakeTrack {
  const t: FakeTrack = {
    kind,
    stopped: false,
    stop: () => {
      t.stopped = true;
    },
    getSettings: () => (deviceId === undefined ? {} : { deviceId }),
  };
  return t;
}

function stream(tracks: FakeTrack[]): MediaStream {
  return {
    getTracks: () => tracks,
    getAudioTracks: () => tracks.filter((t) => t.kind === "audio"),
    getVideoTracks: () => tracks.filter((t) => t.kind === "video"),
  } as unknown as MediaStream;
}

const named = (name: string) => Object.assign(new Error(name), { name });

describe("acquireRememberedMedia", () => {
  it("asks for the remembered ids exactly", async () => {
    const calls: MediaStreamConstraints[] = [];
    const m = await acquireRememberedMedia({ audioInputId: "mic", videoInputId: "cam", audioOnly: false }, async (c) => {
      calls.push(c);
      return stream([track("audio"), track("video")]);
    });
    expect(calls).toEqual([
      { audio: { ...ROOM_AUDIO, deviceId: { exact: "mic" } }, video: { ...ROOM_VIDEO, deviceId: { exact: "cam" } } },
    ]);
    expect(m?.mic).toBe("ok");
    expect(m?.camera).toBe("ok");
  });

  it("asks for audio only when remembered audio-only", async () => {
    const calls: MediaStreamConstraints[] = [];
    const m = await acquireRememberedMedia({ audioInputId: null, videoInputId: null, audioOnly: true }, async (c) => {
      calls.push(c);
      return stream([track("audio")]);
    });
    expect(calls).toEqual([{ audio: ROOM_AUDIO }]);
    expect(m?.camera).toBe("not_found");
  });

  it("drops a gone id and asks for the default device", async () => {
    const calls: MediaStreamConstraints[] = [];
    const m = await acquireRememberedMedia({ audioInputId: "old", videoInputId: "cam", audioOnly: false }, async (c) => {
      calls.push(c);
      if (calls.length === 1) throw named("OverconstrainedError");
      return stream([track("audio"), track("video")]);
    });
    expect(calls[1]).toEqual({ audio: ROOM_AUDIO, video: ROOM_VIDEO });
    expect(m?.camera).toBe("ok");
  });

  it("gives null on a refusal, without retrying", async () => {
    let calls = 0;
    const m = await acquireRememberedMedia({ audioInputId: "mic", videoInputId: null, audioOnly: true }, async () => {
      calls++;
      throw named("NotAllowedError");
    });
    expect(m).toBeNull();
    expect(calls).toBe(1);
  });

  it("gives null when the fallback fails too", async () => {
    const m = await acquireRememberedMedia({ audioInputId: "mic", videoInputId: null, audioOnly: true }, async () => {
      throw named("NotFoundError");
    });
    expect(m).toBeNull();
  });

  it("gives null and stops the stream when the camera is missing", async () => {
    const tracks = [track("audio")];
    const m = await acquireRememberedMedia({ audioInputId: "mic", videoInputId: "cam", audioOnly: false }, async () =>
      stream(tracks),
    );
    expect(m).toBeNull();
    expect(tracks[0].stopped).toBe(true);
  });
});

describe("devicesOf", () => {
  it("reads the track device ids", () => {
    expect(devicesOf(stream([track("audio", "mic"), track("video", "cam")]), false)).toEqual({
      audioInputId: "mic",
      videoInputId: "cam",
      audioOnly: false,
    });
  });

  it("drops the camera when audio-only and tolerates missing ids", () => {
    expect(devicesOf(stream([track("audio"), track("video", "cam")]), true)).toEqual({
      audioInputId: null,
      videoInputId: null,
      audioOnly: true,
    });
    expect(devicesOf(null, true)).toEqual({ audioInputId: null, videoInputId: null, audioOnly: true });
  });
});
