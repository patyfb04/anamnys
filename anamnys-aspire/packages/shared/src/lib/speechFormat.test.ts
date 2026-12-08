import { describe, expect, it } from "vitest";
import { direction, formatBaseline, formatDuration, formatMarker, formatMean, formatValue } from "./speechFormat";

describe("formatDuration", () => {
  it("writes seconds as minutes and seconds", () => {
    expect(formatDuration(190)).toBe("3 min 10 s");
    expect(formatDuration(45)).toBe("45 s");
    expect(formatDuration(180)).toBe("3 min");
    expect(formatDuration(0)).toBe("0 s");
    expect(formatDuration(59.6)).toBe("1 min");
    expect(formatDuration(3725)).toBe("1 h 2 min 5 s");
  });
});

describe("formatMarker", () => {
  it("words the patient's share of speaking time as a percentage", () => {
    expect(formatMarker("patient_speech_share", 0.624, 8)).toBe("Tempo de fala do paciente: 62%");
  });
  it("words long pauses with the threshold used (spec §1)", () => {
    expect(formatMarker("long_pause_count", 7, 8)).toBe("Pausas acima de 8 s: 7");
    expect(formatMarker("long_pause_count", 0, 12)).toBe("Pausas acima de 12 s: 0");
  });
  it("words the time in long pauses as minutes and seconds", () => {
    expect(formatMarker("long_pause_seconds", 190, 8)).toBe("Tempo em pausas acima de 8 s: 3 min 10 s");
  });
  it("words the speech rate in words per minute, pt-BR numbers", () => {
    expect(formatMarker("speech_rate_wpm", 132.4, 8)).toBe("Velocidade da fala: 132 palavras por minuto");
    expect(formatMarker("speech_rate_wpm", 1180, 8)).toBe("Velocidade da fala: 1.180 palavras por minuto");
  });
  it("words the rate variation with a decimal comma", () => {
    expect(formatMarker("speech_rate_variation", 0.237, 8)).toBe("Variação da velocidade da fala: 0,24");
  });
});

describe("formatBaseline", () => {
  it("is the earlier mean in the same unit, with one decimal for counts", () => {
    expect(formatBaseline("long_pause_count", 2)).toBe("média anterior: 2");
    expect(formatBaseline("long_pause_count", 2.4)).toBe("média anterior: 2,4");
    expect(formatBaseline("patient_speech_share", 0.55)).toBe("média anterior: 55%");
    expect(formatBaseline("long_pause_seconds", 70.2)).toBe("média anterior: 1 min 10 s");
    expect(formatBaseline("speech_rate_wpm", 128.6)).toBe("média anterior: 129 palavras por minuto");
    expect(formatBaseline("speech_rate_variation", 0.3)).toBe("média anterior: 0,3");
  });
});

describe("formatValue", () => {
  it("is the value alone, as the marker line shows it", () => {
    expect(formatValue("patient_speech_share", 1)).toBe("100%");
    expect(formatValue("long_pause_count", 7)).toBe("7");
  });
});

describe("formatMean", () => {
  it("keeps one decimal for a pause count", () => {
    expect(formatMean("long_pause_count", 2.4)).toBe("2,4");
    expect(formatMean("patient_speech_share", 0.55)).toBe("55%");
  });
});

describe("direction", () => {
  it("is same within 10 % of the mean, up or down beyond it", () => {
    expect(direction(10, 10)).toBe("same");
    expect(direction(11, 10)).toBe("same");
    expect(direction(9, 10)).toBe("same");
    expect(direction(11.5, 10)).toBe("up");
    expect(direction(8.5, 10)).toBe("down");
  });
  it("handles a zero mean", () => {
    expect(direction(0, 0)).toBe("same");
    expect(direction(1, 0)).toBe("up");
  });
});

describe("non-finite and negative values", () => {
  it("shows a dash for a value that is not a number", () => {
    expect(formatDuration(Number.NaN)).toBe("—");
    expect(formatValue("patient_speech_share", Number.NaN)).toBe("—");
    expect(formatValue("speech_rate_wpm", Number.POSITIVE_INFINITY)).toBe("—");
    expect(formatMarker("long_pause_count", Number.NaN, 8)).toBe("Pausas acima de 8 s: —");
    expect(formatBaseline("long_pause_seconds", Number.NaN)).toBe("média anterior: —");
  });
  it("reads a negative duration as 0 s", () => {
    expect(formatDuration(-5)).toBe("0 s");
  });
  it("calls a comparison with a non-number the same", () => {
    expect(direction(Number.NaN, 10)).toBe("same");
    expect(direction(10, Number.NaN)).toBe("same");
  });
});
