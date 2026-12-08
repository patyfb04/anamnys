import { useTranslation } from "react-i18next";
import { useNavigate } from "@tanstack/react-router";
import type { SpeechPlace } from "@anamnys/shared/api/speechMarkers";
import { formatMean, formatValue, type SpeechMarkerKind } from "@anamnys/shared/lib/speechFormat";
import { DAY_MS, monthTicks } from "@/components/timeline/timelineGeometry";
import { axisLabel, valueRange, type PlaceSeries } from "./speechChartModel";

const WIDTH = 960;
const LEFT = 44;
const PAD_R = 16;
const AXIS_H = 24;
const PLOT_H = 170;
const PAD_Y = 10;
const MIN_WIDTH = 720;

// In person and online are told apart by colour and by shape (circle, square), so neither depends on colour alone.
const STYLE: Record<SpeechPlace, { stroke: string; fill: string }> = {
  in_person: { stroke: "stroke-primary", fill: "fill-primary" },
  online: { stroke: "stroke-tertiary", fill: "fill-tertiary" },
};

const dateFormat = new Intl.DateTimeFormat("pt-BR", { dateStyle: "medium", timeZone: "America/Sao_Paulo" });

export function PlaceMark({ place, cx, cy, hollow, size = 4.5 }: { place: SpeechPlace; cx: number; cy: number; hollow?: boolean; size?: number }) {
  const { stroke, fill } = STYLE[place];
  const paint = hollow ? `fill-surfaceContainerLowest ${stroke}` : `${fill} stroke-surfaceContainerLowest`;
  return place === "in_person" ? (
    <circle cx={cx} cy={cy} r={size} className={paint} strokeWidth={2} />
  ) : (
    <rect x={cx - size} y={cy - size} width={size * 2} height={size * 2} className={paint} strokeWidth={2} />
  );
}

// One measure over the patient's recorded sessions on a date axis (style of the scale trajectory chart, chapter 33):
// a line per place, the mean of its last 5 sessions as a dashed line. Neutral: no bands, no value colours, no trend line.
// A point measured without voice separation is drawn hollow. Each point opens its note.
export default function SpeechMarkerChart({ kind, series }: { kind: SpeechMarkerKind; series: PlaceSeries[] }) {
  const { t, i18n } = useTranslation();
  const navigate = useNavigate();
  const all = series.flatMap((s) => s.points);
  const startMs = Math.min(...all.map((p) => p.ms));
  const endMs = Math.max(...all.map((p) => p.ms));
  // Half a day of margin on each side keeps a single session (or one day) in the middle.
  const from = startMs - DAY_MS / 2;
  const span = Math.max(endMs - startMs, 0) + DAY_MS;
  const plotW = WIDTH - LEFT - PAD_R;
  const x = (ms: number) => LEFT + 8 + ((ms - from) / span) * (plotW - 16);
  const plotTop = AXIS_H + PAD_Y;
  const plotH = PLOT_H - PAD_Y * 2;
  const height = AXIS_H + PLOT_H + 6;
  const { min, max } = valueRange(kind, series);
  const y = (v: number) => plotTop + plotH - ((Math.min(Math.max(v, min), max) - min) / (max - min || 1)) * plotH;
  const ticks = monthTicks(startMs, endMs, i18n.language).filter((tk) => tk.ms >= from && tk.ms <= from + span);
  const measure = t(`speechMarkers.kinds.${kind}`);

  return (
    <div className="overflow-x-auto">
      <svg
        viewBox={`0 0 ${WIDTH} ${height}`}
        style={{ minWidth: MIN_WIDTH }}
        className="h-auto w-full"
        role="group"
        aria-label={t("speechMarkers.chartLabel", { measure })}
      >
        <line x1={LEFT} x2={WIDTH - PAD_R} y1={AXIS_H - 4} y2={AXIS_H - 4} className="stroke-outlineVariant" strokeWidth={1} />
        {ticks.map((tk) => (
          <g key={tk.ms}>
            <line x1={x(tk.ms)} x2={x(tk.ms)} y1={AXIS_H - 4} y2={height - 6} className="stroke-outlineVariant" strokeWidth={1} strokeDasharray="2 4" opacity={0.6} />
            <text x={x(tk.ms)} y={AXIS_H - 10} textAnchor="middle" className="fill-onSurfaceVariant" fontSize={10}>
              {tk.label}
            </text>
          </g>
        ))}

        {/* Value axis: its bounds only */}
        <line x1={LEFT} x2={WIDTH - PAD_R} y1={y(min)} y2={y(min)} className="stroke-outlineVariant" strokeWidth={1} />
        <line x1={LEFT} x2={WIDTH - PAD_R} y1={y(max)} y2={y(max)} className="stroke-outlineVariant" strokeWidth={1} strokeDasharray="2 3" />
        <text x={LEFT - 6} y={y(min)} textAnchor="end" dominantBaseline="middle" className="fill-onSurfaceVariant" fontSize={10}>
          {axisLabel(kind, min)}
        </text>
        <text x={LEFT - 6} y={y(max)} textAnchor="end" dominantBaseline="middle" className="fill-onSurfaceVariant" fontSize={10}>
          {axisLabel(kind, max)}
        </text>

        {series.map((s) =>
          s.mean === null ? null : (
            <line
              key={`mean-${s.place}`}
              x1={LEFT}
              x2={WIDTH - PAD_R}
              y1={y(s.mean)}
              y2={y(s.mean)}
              className={STYLE[s.place].stroke}
              strokeWidth={1.5}
              strokeDasharray="6 4"
              opacity={0.8}
            >
              <title>{`${t("speechMarkers.mean", { place: t(`speechMarkers.places.${s.place}`) })}: ${formatMean(kind, s.mean)}`}</title>
            </line>
          ),
        )}

        {series.map((s) => {
          const coords = s.points.map((p) => ({ p, cx: x(p.ms), cy: y(p.value) }));
          const path = coords.map((c, i) => `${i === 0 ? "M" : "L"}${c.cx.toFixed(1)} ${c.cy.toFixed(1)}`).join(" ");
          const place = t(`speechMarkers.places.${s.place}`);
          return (
            <g key={s.place}>
              {coords.length > 1 && (
                <path d={path} fill="none" className={STYLE[s.place].stroke} strokeWidth={2} strokeLinejoin="round" strokeLinecap="round" />
              )}
              {coords.map(({ p, cx, cy }) => {
                const label = t("speechMarkers.point", {
                  date: dateFormat.format(new Date(p.ms)),
                  place,
                  value: formatValue(kind, p.value),
                });
                const full = p.attribution === "none" ? `${label} (${t("speechMarkers.noAttribution")})` : label;
                const open = () => void navigate({ to: "/notes/$noteId", params: { noteId: p.noteId } });
                return (
                  <g
                    key={p.noteId}
                    role="link"
                    tabIndex={0}
                    aria-label={full}
                    className="cursor-pointer outline-none [&:focus-visible>*]:stroke-onSurface"
                    onClick={open}
                    onKeyDown={(e) => {
                      if (e.key === "Enter") {
                        e.preventDefault();
                        open();
                      }
                    }}
                  >
                    <PlaceMark place={s.place} cx={cx} cy={cy} hollow={p.attribution === "none"} />
                    <title>{full}</title>
                  </g>
                );
              })}
            </g>
          );
        })}
      </svg>
    </div>
  );
}
