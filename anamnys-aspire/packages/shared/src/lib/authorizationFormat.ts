// Insurer authorizations (design/specs/2026-12-02-insurer-authorizations-design.md §4): pure text and picking helpers.

export interface AuthorizationLike {
  id: string;
  patientPlanId: string;
  procedureCode: string;
  validFrom: string;
  validUntil: string;
  sessionsAuthorized: number;
  performed: number;
  balance: number;
  status: string;
}

export type BadgeTone = "success" | "warning" | "neutral";

const BADGES: Record<string, { label: string; tone: BadgeTone }> = {
  ativa: { label: "Ativa", tone: "success" },
  alerta: { label: "Alerta", tone: "warning" },
  encerrada: { label: "Encerrada", tone: "neutral" },
};

export function authorizationStatusBadge(status: string): { label: string; tone: BadgeTone } {
  return BADGES[status] ?? { label: status, tone: "neutral" };
}

// "10 de 12 sessões": performed of authorized.
export function sessionsText(performed: number, authorized: number): string {
  return `${performed} de ${authorized} ${authorized === 1 ? "sessão" : "sessões"}`;
}

// The sessions left of the authorization a guide is linked to.
export function balanceOfLinked(balance: number): string {
  if (balance <= 0) return "Sem sessões restantes";
  return `${balance} ${balance === 1 ? "sessão restante" : "sessões restantes"}`;
}

export interface ForecastWarningLike {
  code: string;
  authorizationId: string;
  appointmentId: string | null;
  validUntil: string | null;
  balance: number | null;
}

const day = (iso: string) => iso.split("-").reverse().join("/");

export function forecastWarningMessage(w: ForecastWarningLike): string | null {
  if (w.code === "after_validity") {
    return `Esta consulta cai depois do fim da autorização do convênio${w.validUntil ? ` (válida até ${day(w.validUntil)})` : ""}.`;
  }
  if (w.code === "over_balance") {
    const left = w.balance === null ? "" : w.balance <= 0 ? " (nenhuma sessão restante)" : ` (${balanceOfLinked(w.balance)})`;
    return `As consultas agendadas passam do saldo da autorização${left}.`;
  }
  return null;
}

// The authorization a plan's card shows: a non-closed one ending first, else the closed one that ended last.
export function pickActiveAuthorization<T extends AuthorizationLike>(items: T[], planId: string): T | null {
  const own = items.filter((a) => a.patientPlanId === planId);
  const open = own.filter((a) => a.status !== "encerrada").sort((a, b) => a.validUntil.localeCompare(b.validUntil));
  if (open.length > 0) return open[0];
  const closed = own.sort((a, b) => b.validUntil.localeCompare(a.validUntil));
  return closed[0] ?? null;
}
