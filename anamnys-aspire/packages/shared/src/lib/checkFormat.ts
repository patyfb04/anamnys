// Portuguese text of a pre-submission warning (design/specs/2026-12-02-pre-submission-checks-design.md §4).
export interface CheckContext {
  insurer: string;
  code: string | null;
}

const asList = (v: unknown): string => (Array.isArray(v) ? v.join(", ") : String(v ?? ""));

export function checkMessage(ruleKey: string, params: Record<string, unknown>, ctx: CheckContext): string {
  switch (ruleKey) {
    case "min_duration": {
      const need = `${ctx.insurer} exige ${params.required} min para ${ctx.code ?? ""}`.trimEnd();
      return params.actual == null ? `Duração não registrada; ${need}` : `${params.actual} min; ${need}`;
    }
    case "max_month":
      return `${Number(params.count) + 1} sessões no mês; limite ${params.limit}`;
    case "max_year":
      return `${Number(params.count) + 1} sessões no ano; limite ${params.limit}`;
    case "authorization_required":
      return "Sem autorização vinculada";
    case "cid_required":
      return "Sem CID";
    case "cid_prefix":
      return `CID ${params.actual} fora do esperado (${asList(params.expected)})`;
    case "document_required":
      return `Confirme que enviou: ${params.label}`;
    default:
      return ruleKey;
  }
}

const stable = (v: unknown): string =>
  Array.isArray(v)
    ? `[${v.map(stable).join(",")}]`
    : v !== null && typeof v === "object"
      ? `{${Object.keys(v as object)
          .sort()
          .map((k) => `${JSON.stringify(k)}:${stable((v as Record<string, unknown>)[k])}`)
          .join(",")}}`
      : JSON.stringify(v ?? null);

// True when both lists hold the same pending (not dismissed) warnings, comparing rule key and params.
export function sameWarnings(
  a: { ruleKey: string; params: Record<string, unknown>; dismissed: boolean }[],
  b: { ruleKey: string; params: Record<string, unknown>; dismissed: boolean }[],
): boolean {
  const key = (l: typeof a) =>
    l
      .filter((w) => !w.dismissed)
      .map((w) => `${w.ruleKey}${stable(w.params)}`)
      .sort()
      .join("|");
  return key(a) === key(b);
}
