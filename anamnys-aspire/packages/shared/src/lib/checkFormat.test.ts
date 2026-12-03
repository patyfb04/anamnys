import { describe, expect, it } from "vitest";
import { checkMessage, sameWarnings } from "./checkFormat";

const ctx = { insurer: "Unimed", code: "50000470" };

describe("checkMessage", () => {
  it("min_duration with the recorded duration", () => {
    expect(checkMessage("min_duration", { required: 45, actual: 30 }, ctx)).toBe("30 min; Unimed exige 45 min para 50000470");
  });
  it("min_duration without a recorded duration", () => {
    expect(checkMessage("min_duration", { required: 45, actual: null }, ctx)).toBe("Duração não registrada; Unimed exige 45 min para 50000470");
  });
  it("max_month counts the guide itself", () => {
    expect(checkMessage("max_month", { limit: 4, count: 4 }, ctx)).toBe("5 sessões no mês; limite 4");
  });
  it("max_year", () => {
    expect(checkMessage("max_year", { limit: 40, count: 40 }, ctx)).toBe("41 sessões no ano; limite 40");
  });
  it("authorization_required and cid_required", () => {
    expect(checkMessage("authorization_required", {}, ctx)).toBe("Sem autorização vinculada");
    expect(checkMessage("cid_required", {}, ctx)).toBe("Sem CID");
  });
  it("cid_prefix", () => {
    expect(checkMessage("cid_prefix", { expected: ["F", "G"], actual: "M54" }, ctx)).toBe("CID M54 fora do esperado (F, G)");
    expect(checkMessage("cid_prefix", { expected: "F", actual: "M54" }, ctx)).toBe("CID M54 fora do esperado (F)");
  });
  it("document_required", () => {
    expect(checkMessage("document_required", { label: "Laudo" }, ctx)).toBe("Confirme que enviou: Laudo");
  });
  it("unknown key falls back to the key", () => {
    expect(checkMessage("whatever", {}, ctx)).toBe("whatever");
  });
});

describe("sameWarnings", () => {
  const w = (ruleKey: string, params: Record<string, unknown>, dismissed = false) => ({ ruleKey, params, dismissed });
  it("ignores order, param key order and dismissed ones", () => {
    const a = [w("min_duration", { required: 45, actual: 30 }), w("cid_required", {}), w("max_month", { limit: 4, count: 4 }, true)];
    const b = [w("cid_required", {}), w("min_duration", { actual: 30, required: 45 })];
    expect(sameWarnings(a, b)).toBe(true);
  });
  it("differs when a param changes", () => {
    expect(sameWarnings([w("min_duration", { required: 45, actual: 30 })], [w("min_duration", { required: 45, actual: 20 })])).toBe(false);
    expect(sameWarnings([w("max_month", { limit: 4, count: 4 })], [w("max_month", { limit: 4, count: 5 })])).toBe(false);
  });
  it("differs when a pending warning appears or goes", () => {
    expect(sameWarnings([w("cid_required", {})], [])).toBe(false);
  });
});
