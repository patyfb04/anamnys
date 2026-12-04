// Denial history (design/specs/2026-12-03-denial-history-design.md §4): pure helpers; copy lives in pt.json (billing.denials.*).

export type GuideOutcome = "paid" | "partial" | "denied";

export interface DenialLine {
  reasonCode: string;
  amount: number | null;
}

const cents = (n: number) => Math.round(n * 100);

// How a returned guide reads in lists: paid, paid with denials ("paga parcialmente"), denied; null before a return.
export function guideOutcome(status: string, denialCount: number): GuideOutcome | null {
  if (status === "denied") return "denied";
  if (status === "paid") return denialCount > 0 ? "partial" : "paid";
  return null;
}

export function denialTotals(value: number | null, lines: DenialLine[]): { denied: number; paid: number | null } {
  const denied = lines.reduce((sum, l) => sum + cents(l.amount ?? 0), 0);
  return { denied: denied / 100, paid: value === null ? null : (cents(value) - denied) / 100 };
}

const pct = new Intl.NumberFormat("pt-BR", { maximumFractionDigits: 2 });

// A 0-100 rate as "33,33%"; a dash when there is none.
export function percentText(rate: number | null | undefined): string {
  return rate == null ? "—" : `${pct.format(rate)}%`;
}

export type ReturnProblem =
  | "date_required"
  | "date_future"
  | "date_before_service"
  | "denials_required"
  | "reason_required"
  | "amount_invalid"
  | "amount_exceeds_value"
  | "outcome_mismatch";

export interface ReturnDraft {
  returnedAt: string;
  serviceDate: string;
  today: string;
  value: number | null;
  outcome: "paid" | "denied";
  lines: DenialLine[];
}

// What the server would refuse, caught on screen first (codes; the screen words them).
export function returnProblems(d: ReturnDraft): ReturnProblem[] {
  const out: ReturnProblem[] = [];
  if (d.returnedAt === "") out.push("date_required");
  else if (d.returnedAt > d.today) out.push("date_future");
  else if (d.returnedAt < d.serviceDate) out.push("date_before_service");
  if (d.outcome === "denied" && d.lines.length === 0) out.push("denials_required");
  if (d.lines.some((l) => l.reasonCode === "")) out.push("reason_required");
  if (d.lines.some((l) => l.amount === null || l.amount <= 0)) out.push("amount_invalid");
  if (d.value !== null && d.lines.every((l) => l.amount !== null && l.amount > 0) && d.lines.length > 0) {
    const denied = d.lines.reduce((s, l) => s + cents(l.amount ?? 0), 0);
    const total = cents(d.value);
    if (denied > total) out.push("amount_exceeds_value");
    else if ((d.outcome === "paid") === (denied === total)) out.push("outcome_mismatch");
  }
  return out;
}
