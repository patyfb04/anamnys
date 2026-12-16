import { describe, expect, it } from "vitest";
import { ApiError } from "../api/client";
import { hasFeature, isPlanRequired, requiredPlanLabel } from "./entitlements";

describe("hasFeature", () => {
  it("is true only when the key is listed", () => {
    expect(hasFeature(["scales", "sharing"], "scales")).toBe(true);
    expect(hasFeature(["scales"], "tiss")).toBe(false);
  });
  it("is false while the keys are unknown", () => {
    expect(hasFeature(undefined, "scales")).toBe(false);
  });
});

describe("requiredPlanLabel", () => {
  it("names the cheapest plan that has the key", () => {
    for (const key of ["external_documents", "scales", "longitudinal", "sharing"] as const) {
      expect(requiredPlanLabel(key)).toBe("Profissional");
    }
    expect(requiredPlanLabel("own_room")).toBe("Completo");
    expect(requiredPlanLabel("tiss")).toBe("Completo");
  });
});

describe("isPlanRequired", () => {
  const body = { error: "plan_required", feature: "tiss" };
  it("recognises the 403 body of a denied gated call", () => {
    expect(isPlanRequired(new ApiError("x", 403, undefined, undefined, body))).toBe("tiss");
  });
  it("ignores other errors", () => {
    expect(isPlanRequired(new ApiError("x", 403, undefined, undefined, { error: "forbidden" }))).toBeNull();
    expect(isPlanRequired(new ApiError("x", 500, undefined, undefined, body))).toBeNull();
    expect(isPlanRequired(new Error("x"))).toBeNull();
    expect(isPlanRequired(null)).toBeNull();
  });
  it("ignores a feature outside the known keys", () => {
    expect(isPlanRequired(new ApiError("x", 403, undefined, undefined, { error: "plan_required", feature: "nope" }))).toBeNull();
  });
});
