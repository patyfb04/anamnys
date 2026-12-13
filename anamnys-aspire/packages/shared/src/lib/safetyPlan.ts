import type { SafetyPlanContact, SafetyPlanDraftInput } from "./types";

// Safety plan limits (design/specs/2026-12-12-safety-plan-design.md §3); the server enforces the same ones.
export const MAX_SECTION_LENGTH = 4000;
export const MAX_CONTACTS = 20;
export const MAX_CONTACT_FIELD_LENGTH = 200;

// Field errors keyed like the server's (warningSigns, copingStrategies, meansRestriction, contacts, reviewOn); the value
// is the suffix of the pt.json message (safetyPlan.errors.*).
export type SafetyPlanErrors = Partial<Record<"warningSigns" | "copingStrategies" | "meansRestriction" | "contacts" | "reviewOn", string>>;

export function validateDraft(input: SafetyPlanDraftInput): SafetyPlanErrors {
  const errors: SafetyPlanErrors = {};
  for (const key of ["warningSigns", "copingStrategies", "meansRestriction"] as const) {
    if (input[key].length > MAX_SECTION_LENGTH) errors[key] = "tooLong";
  }
  const longer = (v: string | null) => (v?.trim().length ?? 0) > MAX_CONTACT_FIELD_LENGTH;
  if (input.contacts.length > MAX_CONTACTS) errors.contacts = "tooMany";
  else if (input.contacts.some((c) => !c.name.trim())) errors.contacts = "nameRequired";
  else if (input.contacts.some((c) => longer(c.name) || longer(c.phone) || longer(c.note))) errors.contacts = "fieldTooLong";
  if (input.reviewOn && !isRealDay(input.reviewOn)) errors.reviewOn = "invalid";
  return errors;
}

function isRealDay(value: string): boolean {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(value)) return false;
  const date = new Date(`${value}T00:00:00Z`);
  return !Number.isNaN(date.getTime()) && date.toISOString().startsWith(value);
}

// "CVV — 188 — Centro de Valorização da Vida, 24 horas", skipping empty parts.
export function contactLine(contact: SafetyPlanContact): string {
  return [contact.name, contact.phone, contact.note]
    .map((p) => p?.trim() ?? "")
    .filter(Boolean)
    .join(" — ");
}

// Both "yyyy-MM-dd": overdue once the review day has passed.
export function isReviewOverdue(reviewOn: string | null, today: string): boolean {
  return !!reviewOn && reviewOn < today;
}
