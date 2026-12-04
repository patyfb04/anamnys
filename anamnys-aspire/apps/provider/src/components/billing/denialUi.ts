import type { TFunction } from "i18next";
import { ApiError } from "@anamnys/shared/api/client";
import type { GuideStatus } from "@anamnys/shared/api/billing";
import { guideOutcome } from "@anamnys/shared/lib/denialFormat";

// The status of a guide in lists and on its page: draft/ready keep their own labels, returned guides read paga / paga parcialmente / glosada.
export function guideStatusLabel(t: TFunction, status: GuideStatus, denialCount: number): string {
  const outcome = guideOutcome(status, denialCount);
  if (outcome) return t(`billing.denials.status.${outcome}`);
  if (status === "submitted") return t("billing.denials.status.submitted");
  return t(`billing.guides.status.${status}`);
}

export function denialErrorMessage(t: TFunction, e: unknown): string {
  if (e instanceof ApiError && e.code) {
    const text = t(`billing.denials.errors.${e.code}`, { defaultValue: "" });
    if (text) return text;
  }
  return t("billing.denials.errors.generic");
}

export const dayText = (iso: string) => iso.split("-").reverse().join("/");
