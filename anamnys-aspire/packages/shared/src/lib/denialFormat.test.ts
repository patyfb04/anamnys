import { describe, expect, it } from "vitest";
import {
  denialTotals,
  guideOutcome,
  percentText,
  returnProblems,
  type DenialLine,
} from "./denialFormat";

const line = (over: Partial<DenialLine> = {}): DenialLine => ({ reasonCode: "1001", amount: 50, ...over });

describe("guideOutcome", () => {
  it("is partial for a paid guide with denials", () => {
    expect(guideOutcome("paid", 2)).toBe("partial");
  });
  it("is paid without denials and denied for a denied guide", () => {
    expect(guideOutcome("paid", 0)).toBe("paid");
    expect(guideOutcome("denied", 3)).toBe("denied");
  });
  it("is null before a return", () => {
    expect(guideOutcome("submitted", 0)).toBeNull();
    expect(guideOutcome("draft", 0)).toBeNull();
  });
});

describe("denialTotals", () => {
  it("sums the denied lines and derives the paid amount", () => {
    expect(denialTotals(100, [line({ amount: 30.1 }), line({ amount: 20.2 })])).toEqual({ denied: 50.3, paid: 49.7 });
  });
  it("is all paid with no lines and tolerates a null value", () => {
    expect(denialTotals(80, [])).toEqual({ denied: 0, paid: 80 });
    expect(denialTotals(null, [line()])).toEqual({ denied: 50, paid: null });
  });
});

describe("percentText", () => {
  it("formats a 0-100 rate in pt-BR and shows a dash for null", () => {
    expect(percentText(33.33)).toBe("33,33%");
    expect(percentText(50)).toBe("50%");
    expect(percentText(null)).toBe("—");
  });
});

describe("returnProblems", () => {
  const base = { returnedAt: "2026-11-20", serviceDate: "2026-11-10", today: "2026-11-25", value: 100, outcome: "paid" as const };
  it("accepts a valid partial return", () => {
    expect(returnProblems({ ...base, lines: [line()] })).toEqual([]);
  });
  it("flags a missing, future or too early date", () => {
    expect(returnProblems({ ...base, returnedAt: "", lines: [] })).toContain("date_required");
    expect(returnProblems({ ...base, returnedAt: "2026-12-01", lines: [] })).toContain("date_future");
    expect(returnProblems({ ...base, returnedAt: "2026-11-01", lines: [] })).toContain("date_before_service");
  });
  it("requires lines for denied and refuses a whole-value denial as paid", () => {
    expect(returnProblems({ ...base, outcome: "denied", lines: [] })).toContain("denials_required");
    expect(returnProblems({ ...base, lines: [line({ amount: 100 })] })).toContain("outcome_mismatch");
  });
  it("flags line problems and a sum above the value", () => {
    expect(returnProblems({ ...base, lines: [line({ reasonCode: "" })] })).toContain("reason_required");
    expect(returnProblems({ ...base, lines: [line({ amount: 0 })] })).toContain("amount_invalid");
    expect(returnProblems({ ...base, lines: [line({ amount: 60 }), line({ amount: 60 })] })).toContain("amount_exceeds_value");
  });
  it("flags a denied outcome that does not cover the whole value", () => {
    expect(returnProblems({ ...base, outcome: "denied", lines: [line({ amount: 40 })] })).toContain("outcome_mismatch");
  });
});
