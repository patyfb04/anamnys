// Own room: the devices the patient picked in the pre-join check, kept per room so a returning patient can rejoin
// at once (design/specs/2026-11-26-own-room-resilience-design.md §2). Device ids are opaque browser ids, not patient
// data. Storage is passed in so the helper stays pure and testable; every access tolerates a blocked storage.

export interface RememberedDevices {
  audioInputId: string | null;
  videoInputId: string | null;
  audioOnly: boolean;
}

export function devicesKey(roomId: string): string {
  return `anamnys.room.${roomId}.devices`;
}

const isIdOrNull = (v: unknown): v is string | null => v === null || typeof v === "string";

export function readDevices(storage: Pick<Storage, "getItem">, roomId: string): RememberedDevices | null {
  try {
    const raw = storage.getItem(devicesKey(roomId));
    if (!raw) return null;
    const v: unknown = JSON.parse(raw);
    if (typeof v !== "object" || v === null || Array.isArray(v)) return null;
    const o = v as Record<string, unknown>;
    if (!isIdOrNull(o.audioInputId) || !isIdOrNull(o.videoInputId) || typeof o.audioOnly !== "boolean") return null;
    return { audioInputId: o.audioInputId, videoInputId: o.videoInputId, audioOnly: o.audioOnly };
  } catch {
    return null;
  }
}

export function writeDevices(storage: Pick<Storage, "setItem">, roomId: string, d: RememberedDevices): void {
  try {
    storage.setItem(devicesKey(roomId), JSON.stringify(d));
  } catch {
    // Blocked or full: the next rejoin just runs the full check.
  }
}

export function clearDevices(storage: Pick<Storage, "removeItem">, roomId: string): void {
  try {
    storage.removeItem(devicesKey(roomId));
  } catch {
    // Nothing to do.
  }
}
