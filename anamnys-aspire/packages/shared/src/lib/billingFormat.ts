// Pure helpers of the convênios (TISS) screens: CID-10 and ANS registry checks, BRL money, and plain-Portuguese messages for
// what a guide still lacks and for the TISS element paths a batch refusal names.

export const BRAZILIAN_UFS = [
  "AC", "AL", "AP", "AM", "BA", "CE", "DF", "ES", "GO", "MA", "MT", "MS", "MG", "PA", "PB", "PR", "PE", "PI", "RJ", "RN", "RS",
  "RO", "RR", "SC", "SP", "SE", "TO",
] as const;

const CID10 = /^[A-Z][0-9]{2}(\.[0-9]{1,2})?$/;

// "F41" or "F41.1" (same rule as the server, after trimming and upper-casing).
export function isValidCid10(value: string): boolean {
  return CID10.test(value.trim().toUpperCase());
}

export function normalizeCid10(value: string): string | null {
  const v = value.trim().toUpperCase();
  return v === "" ? null : v;
}

export function isValidAnsRegistry(value: string): boolean {
  return /^[0-9]{6}$/.test(value);
}

const MAX_MONEY = 100_000_000;

// "150", "150,5", "1.234,56", "R$ 165,50", "150.00" -> a positive amount with at most two decimals, else null.
export function parseBrl(input: string): number | null {
  let s = input.replace(/R\$/gi, "").replace(/\s/g, "");
  if (s === "" || !/^[0-9.,]+$/.test(s)) return null;
  if (s.includes(",")) s = s.replace(/\./g, "").replace(",", ".");
  else if ((s.match(/\./g) ?? []).length > 1) s = s.replace(/\./g, "");
  if (!/^[0-9]+(\.[0-9]+)?$/.test(s)) return null;
  const decimals = s.split(".")[1]?.length ?? 0;
  if (decimals > 2) return null;
  const n = Number(s);
  return n > 0 && n < MAX_MONEY ? n : null;
}

const brl = new Intl.NumberFormat("pt-BR", { style: "currency", currency: "BRL" });

export function formatBrl(value: number | null | undefined): string {
  return value == null ? "—" : brl.format(value);
}

// A money value as it is typed in a field ("1234,5").
export function brlInput(value: number | null | undefined): string {
  return value == null ? "" : String(value).replace(".", ",");
}

export type MissingFix = "profile" | "insurer" | "plan" | "guide";

const MISSING: Record<string, { message: string; fix: MissingFix }> = {
  card: { message: "A carteirinha do plano de saúde está em branco.", fix: "plan" },
  insurer_code: { message: "O código do profissional na operadora não foi informado.", fix: "insurer" },
  insurer_ans: { message: "A operadora não tem o registro ANS (6 dígitos).", fix: "insurer" },
  procedure: { message: "Escolha o procedimento da guia.", fix: "guide" },
  procedure_profession: { message: "O procedimento da guia não é da profissão do conselho do seu perfil. Escolha outro código.", fix: "guide" },
  value: { message: "Informe o valor do procedimento (ou cadastre-o na tabela de preços da operadora).", fix: "guide" },
  council: { message: "O conselho profissional (tipo, número e região) está incompleto no seu perfil.", fix: "profile" },
  council_uf: { message: "A UF do conselho não foi informada no seu perfil.", fix: "profile" },
  cbo: { message: "O CBO do seu perfil não é aceito pelo padrão TISS.", fix: "profile" },
  service_date: { message: "A data do atendimento é inválida.", fix: "guide" },
  authorization_date: { message: "Há senha de autorização sem a data em que foi concedida.", fix: "guide" },
  plan_expired: { message: "O plano de saúde estava vencido na data do atendimento.", fix: "plan" },
  insurer_archived: { message: "A operadora está arquivada. Restaure-a ou mude o plano da guia.", fix: "insurer" },
};

export function missingFieldMessage(code: string): string {
  return MISSING[code]?.message ?? `Dado pendente na guia (${code}).`;
}

export function missingFieldFix(code: string): MissingFix {
  return MISSING[code]?.fix ?? "guide";
}

const ELEMENTS: Record<string, string> = {
  registroANS: "registro ANS da operadora",
  numeroCarteira: "número da carteirinha",
  UF: "UF do conselho do profissional",
  siglaConselho: "sigla do conselho",
  numeroConselhoProfissional: "número do conselho",
  CBOS: "CBO do profissional",
  codigoProcedimento: "código do procedimento",
  valorUnitario: "valor do procedimento",
  valorTotal: "valor total",
  dataExecucao: "data do atendimento",
  codigoPrestadorNaOperadora: "código do profissional na operadora",
  dataAutorizacao: "data da autorização",
  senha: "senha de autorização",
  numeroGuiaPrestador: "número da guia",
  nomeProfissional: "nome do profissional",
};

// A TISS element path ("guiaSP-SADT[2]/dadosBeneficiario/numeroCarteira") as plain Portuguese: which guide (when numbered) and
// which field, falling back to the element's own name.
export function tissPathLabel(path: string): string {
  const parts = path.split("/").filter(Boolean);
  if (parts.length === 0) return "";
  const last = parts[parts.length - 1].replace(/\[\d+\]$/, "");
  const field = ELEMENTS[last] ?? last;
  const guide = parts.map((p) => /^guiaSP-SADT\[(\d+)\]/.exec(p)).find((m) => m !== null);
  return guide ? `Guia ${guide[1]} do lote: ${field}` : field;
}

// The insurer price valid on a service date: the latest row of that procedure with ValidFrom <= date (ISO dates compare as text).
export function priceOn<T extends { procedureCode: string; validFrom: string }>(
  prices: readonly T[],
  procedureCode: string,
  serviceDate: string,
): T | null {
  let best: T | null = null;
  for (const p of prices) {
    if (p.procedureCode !== procedureCode || p.validFrom > serviceDate) continue;
    if (best === null || p.validFrom > best.validFrom) best = p;
  }
  return best;
}
