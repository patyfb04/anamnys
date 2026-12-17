import { describe, expect, it } from "vitest";
import { centsToInput, formatBRL, parseBRL, sumCents } from "./money";

describe("formatBRL", () => {
  it("formats cents as reais with thousands dots and a decimal comma", () => {
    expect(formatBRL(123456)).toBe("R$ 1.234,56");
    expect(formatBRL(15000)).toBe("R$ 150,00");
    expect(formatBRL(5)).toBe("R$ 0,05");
    expect(formatBRL(0)).toBe("R$ 0,00");
  });
});

describe("parseBRL", () => {
  it("accepts whole reais, with and without decimals, and thousands dots", () => {
    expect(parseBRL("150")).toBe(15000);
    expect(parseBRL("150,00")).toBe(15000);
    expect(parseBRL("150,5")).toBe(15050);
    expect(parseBRL("1.234,56")).toBe(123456);
    expect(parseBRL("1.234")).toBe(123400);
    expect(parseBRL("R$ 150,00")).toBe(15000);
    expect(parseBRL(" 0 ")).toBe(0);
  });

  it("reads a lone dot as a decimal point unless it groups three digits", () => {
    expect(parseBRL("1.50")).toBe(150);
    expect(parseBRL("1.5")).toBe(150);
    expect(parseBRL("1.500")).toBe(150000);
  });

  it("rejects negatives, junk, empty text and too many decimals", () => {
    expect(parseBRL("-150")).toBeNull();
    expect(parseBRL("abc")).toBeNull();
    expect(parseBRL("")).toBeNull();
    expect(parseBRL("12,345")).toBeNull();
    expect(parseBRL("1,2,3")).toBeNull();
    expect(parseBRL("150,")).toBeNull();
  });

  it("rejects an amount above the server's R$ 100.000,00 limit", () => {
    expect(parseBRL("100.000,00")).toBe(10_000_000);
    expect(parseBRL("100.000,01")).toBeNull();
  });
});

describe("centsToInput", () => {
  it("shows an amount as typed and nothing for no amount", () => {
    expect(centsToInput(15000)).toBe("150,00");
    expect(centsToInput(123456)).toBe("1234,56");
    expect(centsToInput(null)).toBe("");
  });
});

describe("sumCents", () => {
  it("adds the priced sessions and skips the ones without a value", () => {
    expect(sumCents([15000, null, 5000, undefined])).toBe(20000);
    expect(sumCents([])).toBe(0);
  });
});
