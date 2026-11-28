import { clearDevices, readDevices, writeDevices, type RememberedDevices } from "@anamnys/shared/lib/ownRoomDevices";

// The remembered devices for the fast rejoin, in this browser's localStorage (only opaque device ids and audioOnly).
// Reading window.localStorage itself can throw (blocked site data): then nothing is remembered and the rejoin falls back
// to the full check.
function storage(): Storage | null {
  try {
    return window.localStorage;
  } catch {
    return null;
  }
}

export function rememberDevices(roomId: string, devices: RememberedDevices): void {
  const s = storage();
  if (s) writeDevices(s, roomId, devices);
}

export function recallDevices(roomId: string): RememberedDevices | null {
  const s = storage();
  return s ? readDevices(s, roomId) : null;
}

export function forgetDevices(roomId: string): void {
  const s = storage();
  if (s) clearDevices(s, roomId);
}
