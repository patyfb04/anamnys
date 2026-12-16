import { useQuery } from "@tanstack/react-query";
import api from "@anamnys/shared/api/client";
import { hasFeature, type FeatureKey } from "@anamnys/shared/lib/entitlements";

// GET /api/phi/me/entitlements. status: billing_disabled, trialing, active, past_due... (see Billing/Entitlements.cs).
export interface Entitlements {
  keys: string[];
  status: string;
  planCode: string | null;
  trialEndsAt: string | null;
}

export const entitlementsKey = ["entitlements"] as const;

export const entitlementsApi = {
  get: async (): Promise<Entitlements> => (await api.get<Entitlements>("/phi/me/entitlements")).data,
};

export function useEntitlements() {
  return useQuery({ queryKey: entitlementsKey, queryFn: entitlementsApi.get, staleTime: 60_000 });
}

// `loading` (also true when the request failed) lets a screen wait instead of flashing the notice; `allowed` is false until the keys are known.
export function useFeature(key: FeatureKey): { allowed: boolean; loading: boolean } {
  const { data, isLoading, isError } = useEntitlements();
  return { allowed: hasFeature(data?.keys, key), loading: isLoading || isError };
}
