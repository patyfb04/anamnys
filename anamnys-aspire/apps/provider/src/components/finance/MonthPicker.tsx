import { useTranslation } from "react-i18next";
import { ChevronLeft, ChevronRight } from "lucide-react";
import { addMonths } from "@/components/calendar/calendarTime";
import { monthLabel } from "./financeUi";

const shift = (month: string, n: number) => addMonths(`${month}-01`, n).slice(0, 7);

// "YYYY-MM" month chooser: previous/next buttons around the month written out in the app's language
// (the native month field follows the browser's language, not the app's).
export default function MonthPicker({ value, onChange }: { value: string; onChange: (month: string) => void }) {
  const { t, i18n } = useTranslation();
  const arrow = "p-2 rounded-radii-full text-onSurfaceVariant hover:bg-pastelLavender";
  return (
    <div className="flex items-center gap-1">
      <button type="button" className={arrow} aria-label={t("finance.prevMonth")} onClick={() => onChange(shift(value, -1))}>
        <ChevronLeft size={18} />
      </button>
      <span aria-live="polite" className="min-w-40 text-center text-title-sm text-onSurface">
        {monthLabel(value, i18n.language)}
      </span>
      <button type="button" className={arrow} aria-label={t("finance.nextMonth")} onClick={() => onChange(shift(value, 1))}>
        <ChevronRight size={18} />
      </button>
    </div>
  );
}
