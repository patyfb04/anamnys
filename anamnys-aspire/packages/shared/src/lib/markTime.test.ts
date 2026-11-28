import { describe, expect, it } from "vitest";
import { formatMarkTime } from "./markTime";

describe("formatMarkTime", () => {
  it("formats zero as 00:00", () => {
    expect(formatMarkTime(0)).toBe("00:00");
  });

  it("truncates to whole seconds under a minute", () => {
    expect(formatMarkTime(59_999)).toBe("00:59");
  });

  it("formats one minute", () => {
    expect(formatMarkTime(60_000)).toBe("01:00");
  });

  it("stays mm:ss just under an hour", () => {
    expect(formatMarkTime(3_599_999)).toBe("59:59");
  });

  it("switches to hh:mm:ss from one hour", () => {
    expect(formatMarkTime(3_600_000)).toBe("01:00:00");
  });

  it("treats negative or invalid values as zero", () => {
    expect(formatMarkTime(-5)).toBe("00:00");
    expect(formatMarkTime(Number.NaN)).toBe("00:00");
  });
});
