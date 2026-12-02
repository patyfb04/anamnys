import { useQuery } from "@tanstack/react-query";
import { billingApi } from "@anamnys/shared/api/billing";
import { profileApi } from "@anamnys/shared/api/profile";

// The TUSS catalog limited to the provider's profession (CRP: psychology, CREFITO: physiotherapy). Without a council in the
// profile there is no profession, so no catalog is fetched and `needsProfile` is true.
export function useProcedures() {
  const profile = useQuery({ queryKey: ["profile", "provider"], queryFn: profileApi.getProvider });
  const councilType = profile.data?.councilType ?? null;
  const profession = councilType === "CREFITO" ? "physiotherapy" : councilType === "CRP" ? "psychology" : null;
  const procedures = useQuery({
    queryKey: ["tuss-procedures", profession],
    queryFn: () => billingApi.procedures(profession!),
    enabled: profession !== null,
    staleTime: 60 * 60 * 1000,
  });
  return { procedures: procedures.data ?? [], needsProfile: profile.isSuccess && profession === null };
}
