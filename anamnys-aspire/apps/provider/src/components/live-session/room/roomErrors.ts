import type { TFunction } from "i18next";
import { ApiError } from "@anamnys/shared/api/client";

const KNOWN_CODES = new Set([
  "patient_birthdate_missing",
  "portal_not_configured",
  "room_disabled",
  "not_online",
  "room_closed",
  "no_room",
  "room_not_open",
  "patient_not_waiting",
]);

// The provider room endpoints' error codes in plain Portuguese (ownRoom.provider.errors.*).
export function roomErrorMessage(t: TFunction, err: unknown, fallbackKey = "ownRoom.provider.errors.generic"): string {
  if (err instanceof ApiError) {
    if (err.code && KNOWN_CODES.has(err.code)) return t(`ownRoom.provider.errors.${err.code}`);
    if (err.status === 404) return t("ownRoom.provider.errors.not_found");
  }
  return t(fallbackKey);
}
