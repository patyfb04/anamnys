import { useState } from "react";
import { useTranslation } from "react-i18next";
import { Bookmark } from "lucide-react";
import { formatMarkTime } from "@anamnys/shared/lib/markTime";
import { MARK_LABEL_MAX } from "@anamnys/shared/api/sessionMarks";
import type { MarkMoment } from "./useMarkMoment";

// "Marcar este momento": in the recording panel (variant "card") and beside the own room's call controls ("room").
export function MarkMomentButton({ marks, variant = "card" }: { marks: MarkMoment; variant?: "card" | "room" }) {
  const { t } = useTranslation();
  const disabled = !marks.enabled || marks.limitReached || marks.busy;
  const title = marks.limitReached ? t("liveSession.marks.limit") : t("liveSession.marks.shortcut");
  return (
    <button
      type="button"
      onClick={marks.markNow}
      disabled={disabled}
      title={title}
      aria-keyshortcuts="M"
      className={
        variant === "room"
          ? "inline-flex h-12 items-center gap-2 rounded-full bg-white/15 px-4 text-label-lg text-white disabled:opacity-50"
          : "inline-flex items-center gap-2 rounded-radii-lg border border-primary px-4 py-3 text-label-lg text-primary hover:bg-pastelLavender disabled:opacity-60"
      }
    >
      <Bookmark size={18} aria-hidden />
      {t("liveSession.marks.button")}
    </button>
  );
}

// Under the controls: the limit or the failure, and the label field for the mark just taken.
export function MarkMomentStatus({ marks }: { marks: MarkMoment }) {
  const { t } = useTranslation();
  return (
    <>
      {marks.failed && <p role="alert" className="mt-3 text-body-sm text-error">{t("liveSession.marks.failed")}</p>}
      {marks.limitReached && <p role="status" className="mt-3 text-body-sm text-onSurfaceVariant">{t("liveSession.marks.limit")}</p>}
      {marks.pendingLabel && <LabelField key={marks.pendingLabel.markId} marks={marks} />}
    </>
  );
}

function LabelField({ marks }: { marks: MarkMoment }) {
  const { t } = useTranslation();
  const [value, setValue] = useState("");
  const [saving, setSaving] = useState(false);
  const pending = marks.pendingLabel!;
  const id = `mark-label-${pending.markId}`;

  const save = async () => {
    if (saving) return;
    setSaving(true);
    try {
      await marks.saveLabel(value);
    } finally {
      setSaving(false);
    }
  };

  return (
    <form
      className="mt-3 flex flex-wrap items-end gap-2 rounded-radii-lg bg-surfaceContainerLow p-3"
      onSubmit={(e) => {
        e.preventDefault();
        void save();
      }}
    >
      <label htmlFor={id} className="flex min-w-0 flex-1 flex-col gap-1 text-label-md text-onSurfaceVariant">
        <span>
          {t("liveSession.marks.label")} · <span className="tabular-nums">{formatMarkTime(pending.atMs)}</span>
        </span>
        <input
          id={id}
          type="text"
          value={value}
          maxLength={MARK_LABEL_MAX}
          autoComplete="off"
          onChange={(e) => {
            setValue(e.target.value);
            marks.setDraft(e.target.value);
          }}
          onFocus={() => marks.holdLabel(true)}
          onBlur={() => marks.holdLabel(false)}
          onKeyDown={(e) => {
            if (e.key === "Escape") marks.dismissLabel();
          }}
          className="rounded-radii-md border border-outlineVariant bg-surfaceContainerLowest px-3 py-2 text-body-md text-onSurface"
        />
      </label>
      <button
        type="submit"
        disabled={saving}
        className="rounded-radii-lg bg-primary px-4 py-2 text-label-lg text-onPrimary disabled:opacity-60"
      >
        {t("liveSession.marks.saveLabel")}
      </button>
    </form>
  );
}
