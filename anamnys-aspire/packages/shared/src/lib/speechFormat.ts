// Speech markers (design/specs/2026-12-04-speech-markers-design.md §1, §7): pure wording of the measures. The product shows
// the measure and the patient's own earlier mean, never a label or an interpretation.

export type SpeechMarkerKind =
  | "patient_speech_share"
  | "long_pause_count"
  | "long_pause_seconds"
  | "speech_rate_wpm"
  | "speech_rate_variation";

export type SpeechDirection = "up" | "down" | "same";

const whole = new Intl.NumberFormat("pt-BR", { maximumFractionDigits: 0 });
const oneDecimal = new Intl.NumberFormat("pt-BR", { maximumFractionDigits: 1 });
const twoDecimals = new Intl.NumberFormat("pt-BR", { maximumFractionDigits: 2 });

// Shown for a value that is not a number (never expected from the server).
const MISSING = "—";

// Seconds as "3 min 10 s" ("45 s", "3 min", "1 h 2 min 5 s"), rounded to the second; negatives read as 0 s.
export function formatDuration(seconds: number): string {
  if (!Number.isFinite(seconds)) return MISSING;
  const total = Math.max(0, Math.round(seconds));
  const h = Math.floor(total / 3600);
  const m = Math.floor((total % 3600) / 60);
  const s = total % 60;
  const parts: string[] = [];
  if (h > 0) parts.push(`${h} h`);
  if (m > 0) parts.push(`${m} min`);
  if (s > 0 || parts.length === 0) parts.push(`${s} s`);
  return parts.join(" ");
}

// The value alone, in the measure's unit. Means may be fractional: counts keep one decimal there.
function valueText(kind: SpeechMarkerKind, value: number, mean: boolean): string {
  if (!Number.isFinite(value)) return MISSING;
  switch (kind) {
    case "patient_speech_share":
      return `${whole.format(value * 100)}%`;
    case "long_pause_count":
      return (mean ? oneDecimal : whole).format(value);
    case "long_pause_seconds":
      return formatDuration(value);
    case "speech_rate_wpm":
      return `${whole.format(value)} palavras por minuto`;
    case "speech_rate_variation":
      return twoDecimals.format(value);
  }
}

export const formatValue = (kind: SpeechMarkerKind, value: number): string => valueText(kind, value, false);

// A mean of earlier sessions: a pause count keeps one decimal ("2,4"), as the baseline line of the note shows it.
export const formatMean = (kind: SpeechMarkerKind, mean: number): string => valueText(kind, mean, true);

function label(kind: SpeechMarkerKind, thresholdSeconds: number): string {
  const threshold = `${oneDecimal.format(thresholdSeconds)} s`;
  switch (kind) {
    case "patient_speech_share":
      return "Tempo de fala do paciente";
    case "long_pause_count":
      return `Pausas acima de ${threshold}`;
    case "long_pause_seconds":
      return `Tempo em pausas acima de ${threshold}`;
    case "speech_rate_wpm":
      return "Velocidade da fala";
    case "speech_rate_variation":
      return "Variação da velocidade da fala";
  }
}

// One measure as the note shows it: "Pausas acima de 8 s: 7".
export function formatMarker(kind: SpeechMarkerKind, value: number, thresholdSeconds: number): string {
  return `${label(kind, thresholdSeconds)}: ${valueText(kind, value, false)}`;
}

// The patient's own earlier mean: "média anterior: 2" (the screen puts it in parentheses).
export function formatBaseline(kind: SpeechMarkerKind, mean: number): string {
  return `média anterior: ${valueText(kind, mean, true)}`;
}

// Where the value stands against the mean: "same" within ±10 % of it.
export function direction(value: number, mean: number): SpeechDirection {
  if (!Number.isFinite(value) || !Number.isFinite(mean)) return "same";
  if (Math.abs(value - mean) <= Math.abs(mean) * 0.1) return "same";
  return value > mean ? "up" : "down";
}
