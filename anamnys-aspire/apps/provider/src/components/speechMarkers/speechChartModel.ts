import type { SpeechPlace, SpeechSeriesPoint } from "@anamnys/shared/api/speechMarkers";
import type { SpeechMarkerKind } from "@anamnys/shared/lib/speechFormat";

// Pure model for the "Marcadores de fala" chart (design/specs/2026-12-04-speech-markers-design.md §7). No React.
// In person and online are separate series (the baseline never mixes them); each gets the mean of its last 5 sessions.

export const PLACES: SpeechPlace[] = ["in_person", "online"];

// Same rule as the server's baseline: the last 5 sessions, shown only with at least 3.
export const MEAN_SESSIONS = 5;
export const MIN_MEAN_SESSIONS = 3;

export interface ChartPoint extends SpeechSeriesPoint {
  ms: number;
}

export interface PlaceSeries {
  place: SpeechPlace;
  points: ChartPoint[];
  mean: number | null;
}

export function seriesByPlace(items: SpeechSeriesPoint[]): PlaceSeries[] {
  const sorted = items
    .map((p) => ({ ...p, ms: Date.parse(p.measuredAt) }))
    .filter((p) => Number.isFinite(p.ms) && Number.isFinite(p.value))
    .sort((a, b) => a.ms - b.ms);
  return PLACES.map((place) => {
    const points = sorted.filter((p) => p.place === place);
    const last = points.slice(-MEAN_SESSIONS);
    const mean = last.length >= MIN_MEAN_SESSIONS ? last.reduce((sum, p) => sum + p.value, 0) / last.length : null;
    return { place, points, mean };
  });
}

// The value axis: the share is always 0..100 %, the other kinds 0 up to a rounded maximum of what is drawn.
export function valueRange(kind: SpeechMarkerKind, series: PlaceSeries[]): { min: number; max: number } {
  if (kind === "patient_speech_share") return { min: 0, max: 1 };
  const values = series.flatMap((s) => [...s.points.map((p) => p.value), ...(s.mean === null ? [] : [s.mean])]);
  const top = Math.max(0, ...values);
  if (top <= 0) return { min: 0, max: 1 };
  const magnitude = 10 ** Math.floor(Math.log10(top));
  const step = top / magnitude > 5 ? magnitude : magnitude / 2;
  return { min: 0, max: Math.ceil((top * 1.05) / step) * step };
}

const whole = new Intl.NumberFormat("pt-BR", { maximumFractionDigits: 0 });
const twoDecimals = new Intl.NumberFormat("pt-BR", { maximumFractionDigits: 2 });

// Short axis numbers; the unit is written once beside the chart.
export function axisLabel(kind: SpeechMarkerKind, value: number): string {
  if (kind === "patient_speech_share") return `${whole.format(value * 100)}%`;
  if (kind === "speech_rate_variation") return twoDecimals.format(value);
  return whole.format(value);
}
