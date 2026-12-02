import { describe, expect, it } from "vitest";
import {
  authorizationStatusBadge,
  balanceOfLinked,
  forecastWarningMessage,
  pickActiveAuthorization,
  sessionsText,
  type AuthorizationLike,
} from "./authorizationFormat";

const auth = (over: Partial<AuthorizationLike> = {}): AuthorizationLike => ({
  id: "a1",
  patientPlanId: "p1",
  procedureCode: "50000470",
  validFrom: "2026-11-01",
  validUntil: "2027-02-01",
  sessionsAuthorized: 12,
  performed: 2,
  balance: 10,
  status: "ativa",
  ...over,
});

describe("authorizationStatusBadge", () => {
  it("labels and colors each status", () => {
    expect(authorizationStatusBadge("ativa")).toEqual({ label: "Ativa", tone: "success" });
    expect(authorizationStatusBadge("alerta")).toEqual({ label: "Alerta", tone: "warning" });
    expect(authorizationStatusBadge("encerrada")).toEqual({ label: "Encerrada", tone: "neutral" });
  });
  it("falls back to neutral for an unknown status", () => {
    expect(authorizationStatusBadge("x")).toEqual({ label: "x", tone: "neutral" });
  });
});

describe("sessionsText", () => {
  it("writes x de y sessões", () => {
    expect(sessionsText(10, 12)).toBe("10 de 12 sessões");
  });
  it("uses the singular for one authorized session", () => {
    expect(sessionsText(0, 1)).toBe("0 de 1 sessão");
  });
});

describe("balanceOfLinked", () => {
  it("says how many sessions are left", () => {
    expect(balanceOfLinked(3)).toBe("3 sessões restantes");
    expect(balanceOfLinked(1)).toBe("1 sessão restante");
    expect(balanceOfLinked(0)).toBe("Sem sessões restantes");
  });
});

describe("forecastWarningMessage", () => {
  it("explains after_validity with the last day", () => {
    expect(forecastWarningMessage({ code: "after_validity", authorizationId: "a", appointmentId: null, validUntil: "2027-02-01", balance: null })).toBe(
      "Esta consulta cai depois do fim da autorização do convênio (válida até 01/02/2027).",
    );
  });
  it("explains over_balance with the balance", () => {
    expect(forecastWarningMessage({ code: "over_balance", authorizationId: "a", appointmentId: null, validUntil: null, balance: 1 })).toBe(
      "As consultas agendadas passam do saldo da autorização (1 sessão restante).",
    );
    expect(forecastWarningMessage({ code: "over_balance", authorizationId: "a", appointmentId: null, validUntil: null, balance: 0 })).toBe(
      "As consultas agendadas passam do saldo da autorização (nenhuma sessão restante).",
    );
  });
  it("returns null for an unknown code", () => {
    expect(forecastWarningMessage({ code: "other", authorizationId: "a", appointmentId: null, validUntil: null, balance: null })).toBeNull();
  });
});

describe("pickActiveAuthorization", () => {
  it("returns null with none", () => {
    expect(pickActiveAuthorization([], "p1")).toBeNull();
  });
  it("ignores other plans", () => {
    expect(pickActiveAuthorization([auth({ patientPlanId: "p2" })], "p1")).toBeNull();
  });
  it("prefers a non-closed authorization over a closed one", () => {
    const closed = auth({ id: "c", status: "encerrada", validUntil: "2027-06-01" });
    const open = auth({ id: "o", validUntil: "2027-01-01" });
    expect(pickActiveAuthorization([closed, open], "p1")?.id).toBe("o");
  });
  it("among open ones picks the one ending first", () => {
    const a = auth({ id: "late", validUntil: "2027-05-01" });
    const b = auth({ id: "soon", status: "alerta", validUntil: "2027-01-10" });
    expect(pickActiveAuthorization([a, b], "p1")?.id).toBe("soon");
  });
  it("falls back to the latest closed one", () => {
    const a = auth({ id: "old", status: "encerrada", validUntil: "2026-12-01" });
    const b = auth({ id: "new", status: "encerrada", validUntil: "2027-01-01" });
    expect(pickActiveAuthorization([a, b], "p1")?.id).toBe("new");
  });
});
