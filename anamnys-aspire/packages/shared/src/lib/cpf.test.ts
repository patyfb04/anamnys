import { describe, expect, it } from "vitest";
import { cpfDigits, formatCpf, isValidCpf } from "./cpf";

describe("isValidCpf", () => {
  it("accepts a valid CPF with or without punctuation", () => {
    expect(isValidCpf("529.982.247-25")).toBe(true);
    expect(isValidCpf("52998224725")).toBe(true);
    expect(isValidCpf(" 529 982 247-25 ")).toBe(true);
  });

  it("rejects a wrong check digit, wrong length, letters and repeated digits", () => {
    expect(isValidCpf("529.982.247-24")).toBe(false);
    expect(isValidCpf("5299822472")).toBe(false);
    expect(isValidCpf("529982247255")).toBe(false);
    expect(isValidCpf("5299822472a")).toBe(false);
    expect(isValidCpf("111.111.111-11")).toBe(false);
    expect(isValidCpf("")).toBe(false);
  });
});

describe("formatCpf", () => {
  it("masks progressively and drops non-digits", () => {
    expect(formatCpf("5299")).toBe("529.9");
    expect(formatCpf("52998224")).toBe("529.982.24");
    expect(formatCpf("52998224725")).toBe("529.982.247-25");
    expect(formatCpf("529.982.247-25999")).toBe("529.982.247-25");
  });
});

describe("cpfDigits", () => {
  it("strips the punctuation", () => {
    expect(cpfDigits("529.982.247-25")).toBe("52998224725");
  });
});
