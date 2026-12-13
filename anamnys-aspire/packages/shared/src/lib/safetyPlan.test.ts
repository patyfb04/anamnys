import { describe, expect, it } from "vitest";
import { contactLine, isReviewOverdue, validateDraft } from "./safetyPlan";
import type { SafetyPlanDraftInput } from "./types";

const draft = (over: Partial<SafetyPlanDraftInput> = {}): SafetyPlanDraftInput => ({
  warningSigns: "",
  copingStrategies: "",
  meansRestriction: "",
  contacts: [],
  reviewOn: null,
  ...over,
});

describe("validateDraft", () => {
  it("accepts an empty draft", () => {
    expect(validateDraft(draft())).toEqual({});
  });

  it("accepts the limits exactly", () => {
    const text = "a".repeat(4000);
    const contacts = Array.from({ length: 20 }, () => ({ name: "n".repeat(200), phone: "1".repeat(200), note: "x".repeat(200) }));
    expect(validateDraft(draft({ warningSigns: text, copingStrategies: text, meansRestriction: text, contacts, reviewOn: "2027-01-31" }))).toEqual({});
  });

  it("flags a section over 4000 characters under its own key", () => {
    const long = "a".repeat(4001);
    expect(validateDraft(draft({ warningSigns: long, copingStrategies: long, meansRestriction: long }))).toEqual({
      warningSigns: "tooLong",
      copingStrategies: "tooLong",
      meansRestriction: "tooLong",
    });
  });

  it("flags more than 20 contacts", () => {
    const contacts = Array.from({ length: 21 }, () => ({ name: "n", phone: null, note: null }));
    expect(validateDraft(draft({ contacts }))).toEqual({ contacts: "tooMany" });
  });

  it("requires a name on every contact", () => {
    expect(validateDraft(draft({ contacts: [{ name: "  ", phone: "188", note: null }] }))).toEqual({ contacts: "nameRequired" });
  });

  it("limits each contact field to 200 characters", () => {
    const long = "a".repeat(201);
    expect(validateDraft(draft({ contacts: [{ name: "n", phone: long, note: null }] }))).toEqual({ contacts: "fieldTooLong" });
    expect(validateDraft(draft({ contacts: [{ name: "n", phone: null, note: long }] }))).toEqual({ contacts: "fieldTooLong" });
    expect(validateDraft(draft({ contacts: [{ name: long, phone: null, note: null }] }))).toEqual({ contacts: "fieldTooLong" });
  });

  it("flags a review date that is not a real yyyy-MM-dd date", () => {
    expect(validateDraft(draft({ reviewOn: "31/01/2027" }))).toEqual({ reviewOn: "invalid" });
    expect(validateDraft(draft({ reviewOn: "2027-02-30" }))).toEqual({ reviewOn: "invalid" });
    expect(validateDraft(draft({ reviewOn: "" }))).toEqual({});
  });
});

describe("contactLine", () => {
  it("joins name, phone and note", () => {
    expect(contactLine({ name: "CVV", phone: "188", note: "Centro de Valorização da Vida, 24 horas" })).toBe(
      "CVV — 188 — Centro de Valorização da Vida, 24 horas",
    );
  });

  it("skips empty parts", () => {
    expect(contactLine({ name: "CVV", phone: null, note: "24 horas" })).toBe("CVV — 24 horas");
    expect(contactLine({ name: "CVV", phone: " ", note: null })).toBe("CVV");
  });
});

describe("isReviewOverdue", () => {
  it("is overdue only strictly after the review date", () => {
    expect(isReviewOverdue("2026-12-11", "2026-12-12")).toBe(true);
    expect(isReviewOverdue("2026-12-12", "2026-12-12")).toBe(false);
    expect(isReviewOverdue("2026-12-13", "2026-12-12")).toBe(false);
  });

  it("is never overdue without a review date", () => {
    expect(isReviewOverdue(null, "2026-12-12")).toBe(false);
  });
});
