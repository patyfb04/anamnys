import { describe, expect, it } from "vitest";
import { CBO_OPTIONS, councilLabel, defaultCbo, registrationDisplay } from "./council";

describe("council", () => {
  it("labels CREFITO and defaults to CRP", () => {
    expect(councilLabel("CREFITO")).toBe("CREFITO");
    expect(councilLabel("CRP")).toBe("CRP");
    expect(councilLabel(null)).toBe("CRP");
  });

  it("prints a stored registration with its council", () => {
    expect(registrationDisplay("06/12345")).toBe("CRP 06/12345");
    expect(registrationDisplay("CREFITO 123456-F/3")).toBe("CREFITO 123456-F/3");
    expect(registrationDisplay(null)).toBe("—");
  });
});

describe("cbo options", () => {
  it("defaults to the profession's first code and lists only six-digit codes", () => {
    expect(defaultCbo("CRP")).toBe("251510");
    expect(defaultCbo("CREFITO")).toBe("223605");
    expect(Object.values(CBO_OPTIONS).flat().every((o) => /^\d{6}$/.test(o.code))).toBe(true);
  });
});
