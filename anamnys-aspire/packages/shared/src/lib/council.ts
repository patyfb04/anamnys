export type CouncilType = "CRP" | "CREFITO";

export const COUNCIL_TYPES: CouncilType[] = ["CRP", "CREFITO"];

// "CRP" for a psychologist (and for a missing council, as before), "CREFITO" for a physiotherapist.
export function councilLabel(type: string | null | undefined): CouncilType {
  return type === "CREFITO" ? "CREFITO" : "CRP";
}

// A stored signed registration ("06/12345" for a CRP, "CREFITO 123456-F/3" for any other council) as printed text.
export function registrationDisplay(registration: string | null | undefined): string {
  if (!registration) return "—";
  return registration.startsWith("CREFITO ") ? registration : `CRP ${registration}`;
}

export type CboOption = { code: string; name: string };

// The short list of CBO codes offered per council (official CBO table), limited to codes the TISS 4.03.00 schema accepts on a
// guide (dm_CBOS); the first is the profession's default. Mirrors ProfessionalCouncil.cs.
export const CBO_OPTIONS: Record<CouncilType, CboOption[]> = {
  CRP: [
    { code: "251510", name: "Psicólogo clínico" },
    { code: "251545", name: "Neuropsicólogo" },
  ],
  CREFITO: [
    { code: "223605", name: "Fisioterapeuta geral" },
    { code: "223625", name: "Fisioterapeuta respiratória" },
    { code: "223630", name: "Fisioterapeuta neurofuncional" },
    { code: "223635", name: "Fisioterapeuta traumato-ortopédica funcional" },
    { code: "223655", name: "Fisioterapeuta esportivo" },
    { code: "223660", name: "Fisioterapeuta do trabalho" },
  ],
};

export function defaultCbo(type: string | null | undefined): string {
  return CBO_OPTIONS[councilLabel(type)][0].code;
}
