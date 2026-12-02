import { describe, expect, it } from "vitest";
import {
  BRAZILIAN_UFS,
  formatBrl,
  isValidAnsRegistry,
  isValidCid10,
  missingFieldFix,
  missingFieldMessage,
  normalizeCid10,
  parseBrl,
  priceOn,
} from "./billingFormat";

describe("priceOn", () => {
  const row = (procedureCode: string, validFrom: string, unitValue: number) => ({ procedureCode, validFrom, unitValue });

  it("returns null with no rows", () => {
    expect(priceOn([], "50000470", "2026-05-10")).toBeNull();
  });
  it("ignores other procedure codes", () => {
    expect(priceOn([row("111", "2026-01-01", 100)], "50000470", "2026-05-10")).toBeNull();
  });
  it("ignores rows that start after the date", () => {
    expect(priceOn([row("50000470", "2026-06-01", 100)], "50000470", "2026-05-10")).toBeNull();
  });
  it("picks the latest row on or before the date", () => {
    const rows = [row("50000470", "2026-01-01", 100), row("50000470", "2026-04-01", 120), row("50000470", "2026-09-01", 150)];
    expect(priceOn(rows, "50000470", "2026-05-10")?.unitValue).toBe(120);
  });
  it("counts a row that starts on the same day", () => {
    expect(priceOn([row("50000470", "2026-05-10", 130)], "50000470", "2026-05-10")?.unitValue).toBe(130);
  });
});

describe("cid10", () => {
  it("accepts a category with or without the subcategory", () => {
    expect(isValidCid10("F41")).toBe(true);
    expect(isValidCid10("F41.1")).toBe(true);
    expect(isValidCid10("f41.12")).toBe(true);
    expect(isValidCid10(" F41.1 ")).toBe(true);
  });
  it("rejects malformed codes", () => {
    expect(isValidCid10("F4")).toBe(false);
    expect(isValidCid10("41F")).toBe(false);
    expect(isValidCid10("F41.")).toBe(false);
    expect(isValidCid10("F41.123")).toBe(false);
    expect(isValidCid10("F411")).toBe(false);
    expect(isValidCid10("")).toBe(false);
  });
  it("normalizes to upper case, blank to null", () => {
    expect(normalizeCid10(" f41.1 ")).toBe("F41.1");
    expect(normalizeCid10("   ")).toBeNull();
  });
});

describe("ans registry", () => {
  it("is six digits", () => {
    expect(isValidAnsRegistry("123456")).toBe(true);
    expect(isValidAnsRegistry("12345")).toBe(false);
    expect(isValidAnsRegistry("12345a")).toBe(false);
  });
});

describe("brl money", () => {
  it("parses Brazilian and plain notation", () => {
    expect(parseBrl("150")).toBe(150);
    expect(parseBrl("150,5")).toBe(150.5);
    expect(parseBrl("1.234,56")).toBe(1234.56);
    expect(parseBrl("R$ 165,50")).toBe(165.5);
    expect(parseBrl("150.00")).toBe(150);
  });
  it("rejects zero, negative, more than two decimals and junk", () => {
    expect(parseBrl("")).toBeNull();
    expect(parseBrl("0")).toBeNull();
    expect(parseBrl("-5")).toBeNull();
    expect(parseBrl("10,555")).toBeNull();
    expect(parseBrl("abc")).toBeNull();
    expect(parseBrl("100000000")).toBeNull();
  });
  it("formats as BRL", () => {
    expect(formatBrl(1234.5).replace(/\s/g, " ")).toBe("R$ 1.234,50");
    expect(formatBrl(null)).toBe("—");
  });
});

describe("missing fields", () => {
  const codes = [
    "card", "insurer_code", "insurer_ans", "procedure", "procedure_profession", "value", "council", "council_uf", "cbo", "service_date",
    "plan_expired", "insurer_archived", "authorization_date",
  ];
  it("has a Portuguese message and a fix target for every code", () => {
    for (const code of codes) {
      expect(missingFieldMessage(code).length).toBeGreaterThan(5);
      expect(missingFieldFix(code)).toMatch(/^(profile|insurer|plan|guide)$/);
    }
  });
  it("points each code at where it is fixed", () => {
    expect(missingFieldFix("council_uf")).toBe("profile");
    expect(missingFieldFix("insurer_code")).toBe("insurer");
    expect(missingFieldFix("card")).toBe("plan");
    expect(missingFieldFix("value")).toBe("guide");
  });
  it("falls back for an unknown code", () => {
    expect(missingFieldMessage("zzz")).toContain("zzz");
  });
});

describe("UFs", () => {
  it("lists the 27", () => {
    expect(BRAZILIAN_UFS).toHaveLength(27);
  });
});

describe("tiss path", () => {
  it("names the field and the numbered guide", async () => {
    const { tissPathLabel } = await import("./billingFormat");
    expect(tissPathLabel("guiaSP-SADT/dadosSolicitante/profissionalSolicitante/UF")).toBe("UF do conselho do profissional");
    expect(tissPathLabel("guiaSP-SADT[2]/dadosBeneficiario/numeroCarteira")).toBe("Guia 2 do lote: número da carteirinha");
    expect(tissPathLabel("mensagemTISS/cabecalho/destino/registroANS")).toBe("registro ANS da operadora");
    expect(tissPathLabel("mensagemTISS/prestadorParaOperadora/loteGuias/guiasTISS/guiaSP-SADT[3]/dadosBeneficiario/numeroCarteira")).toBe("Guia 3 do lote: número da carteirinha");
    expect(tissPathLabel("x/outroCampo")).toBe("outroCampo");
  });
});
