import type { TFunction } from "i18next";
import { ApiError } from "@anamnys/shared/api/client";

// A billing API failure as a Portuguese sentence: billing.errors.<code> when the server sent a known code, else the fallback.
export function billingErrorMessage(t: TFunction, e: unknown, fallbackKey = "billing.errors.generic"): string {
  if (e instanceof ApiError && e.code) {
    const text = t(`billing.errors.${e.code}`, { defaultValue: "" });
    if (text) return text;
  }
  return t(fallbackKey);
}
