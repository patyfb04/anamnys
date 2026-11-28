import { useTranslation } from "react-i18next";
import { Headphones, MonitorSmartphone, Lock, RefreshCw } from "lucide-react";
import { primaryButton } from "./RoomShell";

// The guidance before the waiting room (spec §4): keep the tab open, use headphones, a private place, and how to come
// back (reopen the link: the fast rejoin, spec 2026-11-26 §5).
export default function GuidanceStep({ onContinue }: { onContinue: () => void }) {
  const { t } = useTranslation();
  const items = [
    { icon: MonitorSmartphone, text: t("ownRoom.guidance.tab") },
    { icon: Headphones, text: t("ownRoom.guidance.headphones") },
    { icon: Lock, text: t("ownRoom.guidance.place") },
    { icon: RefreshCw, text: t("ownRoom.guidance.reopen") },
  ];
  return (
    <div className="mt-4 flex flex-col gap-5">
      <ul className="flex flex-col gap-4">
        {items.map(({ icon: Icon, text }) => (
          <li key={text} className="flex items-start gap-3 text-body-md text-onSurface">
            <Icon aria-hidden className="mt-0.5 h-5 w-5 shrink-0 text-primary" />
            <span>{text}</span>
          </li>
        ))}
      </ul>
      <div>
        <button type="button" onClick={onContinue} className={primaryButton}>
          {t("ownRoom.guidance.enter")}
        </button>
      </div>
    </div>
  );
}
