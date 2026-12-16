import { ApiError } from "../api/client";

// Plan entitlements (design/specs/2026-12-13-plan-entitlements-design.md §2, §6).
export const FEATURE_KEYS = ["external_documents", "scales", "longitudinal", "sharing", "own_room", "tiss"] as const;
export type FeatureKey = (typeof FEATURE_KEYS)[number];

const COMPLETO_ONLY: readonly FeatureKey[] = ["own_room", "tiss"];

// Keys unknown (still loading, or the request failed) count as "no": the screen shows the notice, never a denied call.
export function hasFeature(keys: readonly string[] | undefined, key: FeatureKey): boolean {
  return keys?.includes(key) ?? false;
}

// The cheapest plan that carries the key.
export function requiredPlanLabel(key: FeatureKey): "Profissional" | "Completo" {
  return COMPLETO_ONLY.includes(key) ? "Completo" : "Profissional";
}

// The feature of a `403 { error: "plan_required", feature }` answer, or null for any other error.
export function isPlanRequired(error: unknown): FeatureKey | null {
  if (!(error instanceof ApiError) || error.status !== 403) return null;
  const body = error.body as { error?: unknown; feature?: unknown } | undefined;
  if (body?.error !== "plan_required") return null;
  return FEATURE_KEYS.find((k) => k === body.feature) ?? null;
}
