import { describe, expect, it } from "vitest";
import { clearDevices, devicesKey, readDevices, writeDevices, type RememberedDevices } from "./ownRoomDevices";

function memory() {
  const map = new Map<string, string>();
  return {
    map,
    getItem: (k: string) => map.get(k) ?? null,
    setItem: (k: string, v: string) => void map.set(k, v),
    removeItem: (k: string) => void map.delete(k),
  };
}

describe("ownRoomDevices", () => {
  it("builds the key from the room id", () => {
    expect(devicesKey("abc")).toBe("anamnys.room.abc.devices");
  });

  it("round-trips", () => {
    const s = memory();
    const d: RememberedDevices = { audioInputId: "mic1", videoInputId: null, audioOnly: true };
    writeDevices(s, "r1", d);
    expect(readDevices(s, "r1")).toEqual(d);
    expect(readDevices(s, "r2")).toBeNull();
  });

  it("returns null when missing", () => {
    expect(readDevices(memory(), "r1")).toBeNull();
  });

  it("returns null for malformed JSON or wrong shapes", () => {
    const s = memory();
    s.map.set(devicesKey("r1"), "{nope");
    expect(readDevices(s, "r1")).toBeNull();
    const bad = [
      '"x"',
      "null",
      "[]",
      '{"audioInputId":1,"videoInputId":null,"audioOnly":false}',
      '{"audioInputId":null,"videoInputId":null}',
    ];
    for (const value of bad) {
      s.map.set(devicesKey("r1"), value);
      expect(readDevices(s, "r1")).toBeNull();
    }
  });

  it("returns null when storage throws", () => {
    const s = {
      getItem: (): string | null => {
        throw new Error("denied");
      },
    };
    expect(readDevices(s, "r1")).toBeNull();
  });

  it("clears", () => {
    const s = memory();
    writeDevices(s, "r1", { audioInputId: null, videoInputId: null, audioOnly: false });
    clearDevices(s, "r1");
    expect(readDevices(s, "r1")).toBeNull();
  });
});
