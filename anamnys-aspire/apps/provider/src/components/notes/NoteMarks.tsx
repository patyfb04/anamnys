import { useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { Bookmark, Pencil, Trash2 } from "lucide-react";
import { ApiError } from "@anamnys/shared/api/client";
import { MARK_LABEL_MAX, marksKey, sessionMarksApi, type SessionMark } from "@anamnys/shared/api/sessionMarks";
import { formatMarkTime } from "@anamnys/shared/lib/markTime";
import { toast } from "@anamnys/shared/ui/Toaster";
import ConfirmDialog from "@/components/patients/ConfirmDialog";

interface Props {
  noteId: string;
  // Not signed: the label can be edited and the mark removed (the server answers 409 note_signed otherwise).
  editable: boolean;
  // The transcript was removed by the retention rule (F-28): only the stored quote is shown.
  purged: boolean;
  // The mark whose passage is highlighted in the transcript.
  activeExcerptId: string | null;
  onOpen: (excerptId: string) => void;
  // A mark was removed; its excerpt id (if it had one) lets the page drop that highlight.
  onRemoved?: (excerptId: string | null) => void;
}

function errorMessage(t: (k: string) => string, e: unknown): string {
  const code = e instanceof ApiError ? e.code : undefined;
  return code === "note_signed" || code === "invalid_label" ? t(`notes.marks.errors.${code}`) : t("notes.marks.errors.generic");
}

// "Momentos marcados" (spec 2026-11-27 §4): the moments marked during the session recording, each with its time, label
// and quote; clicking one opens the transcript at its passage.
export default function NoteMarks({ noteId, editable, purged, activeExcerptId, onOpen, onRemoved }: Props) {
  const { t } = useTranslation();
  const query = useQuery({ queryKey: marksKey(noteId), queryFn: () => sessionMarksApi.list(noteId) });

  if (query.isError) return <p className="text-body-sm text-error">{t("notes.marks.loadFailed")}</p>;
  if (!query.data || query.data.length === 0) return null;

  return (
    <section aria-labelledby="note-marks-title" className="bg-surfaceContainerLowest rounded-radii-xl border border-outlineVariant p-5 shadow-sm">
      <h2 id="note-marks-title" className="mb-3 flex items-center gap-2 text-title-md text-onSurface">
        <Bookmark size={20} className="text-primary" aria-hidden />
        {t("notes.marks.title")}
      </h2>
      <ul className="flex flex-col divide-y divide-outlineVariant">
        {query.data.map((m) => (
          <MarkRow
            key={m.id}
            noteId={noteId}
            mark={m}
            editable={editable}
            purged={purged}
            active={!!m.excerpt && m.excerpt.id === activeExcerptId}
            onOpen={onOpen}
            onRemoved={onRemoved}
          />
        ))}
      </ul>
    </section>
  );
}

function MarkRow({ noteId, mark, editable, purged, active, onOpen, onRemoved }: {
  noteId: string;
  mark: SessionMark;
  editable: boolean;
  purged: boolean;
  active: boolean;
  onOpen: (excerptId: string) => void;
  onRemoved?: (excerptId: string | null) => void;
}) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const [editing, setEditing] = useState(false);
  const [draft, setDraft] = useState(mark.label ?? "");
  const [confirmRemove, setConfirmRemove] = useState(false);

  const refresh = () => queryClient.invalidateQueries({ queryKey: marksKey(noteId) });
  const relabel = useMutation({
    mutationFn: (label: string | null) => sessionMarksApi.relabel(noteId, mark.id, label),
    onSuccess: async () => {
      await refresh();
      setEditing(false);
    },
    onError: (e) => toast.error(errorMessage(t, e)),
  });
  const remove = useMutation({
    mutationFn: () => sessionMarksApi.remove(noteId, mark.id),
    onSuccess: async () => {
      setConfirmRemove(false);
      onRemoved?.(mark.excerpt?.id ?? null);
      await refresh();
    },
    onError: (e) => {
      setConfirmRemove(false);
      toast.error(errorMessage(t, e));
    },
  });

  const time = <span className="tabular-nums text-label-lg text-primary">{formatMarkTime(mark.atMs)}</span>;
  const label = mark.label && <span className="text-label-lg text-onSurface">{mark.label}</span>;
  const quote = mark.excerpt && <q className="text-body-md italic text-onSurfaceVariant">{mark.excerpt.quote}</q>;
  const sep = <span aria-hidden className="text-onSurfaceVariant">·</span>;
  const clickable = !!mark.excerpt && !purged;

  return (
    <li className="flex flex-col gap-2 py-3">
      <div className="flex flex-wrap items-start justify-between gap-2">
        {clickable ? (
          <button
            type="button"
            onClick={() => onOpen(mark.excerpt!.id)}
            aria-pressed={active}
            title={t("notes.marks.open")}
            className={`flex min-w-0 flex-1 flex-wrap items-baseline gap-2 rounded-radii-md px-2 py-1 text-left hover:bg-pastelLavender ${active ? "bg-pastelLavender" : ""}`}
          >
            {time}
            {label && <>{sep}{label}</>}
            {sep}
            {quote}
          </button>
        ) : (
          <div className="flex min-w-0 flex-1 flex-wrap items-baseline gap-2 px-2 py-1">
            {time}
            {label && <>{sep}{label}</>}
            {sep}
            {quote ?? <span className="text-body-md text-onSurfaceVariant">{t("notes.marks.noSpeech")}</span>}
            {quote && purged && <span className="text-body-sm text-onSurfaceVariant">({t("notes.marks.purged")})</span>}
          </div>
        )}
        {editable && !editing && (
          <div className="flex shrink-0 items-center gap-1">
            <button
              type="button"
              onClick={() => {
                setDraft(mark.label ?? "");
                setEditing(true);
              }}
              className="inline-flex items-center gap-1 rounded-radii-md px-2 py-1 text-label-md text-primary hover:bg-pastelLavender"
            >
              <Pencil size={14} aria-hidden />
              {t("notes.marks.edit")}
            </button>
            <button
              type="button"
              onClick={() => setConfirmRemove(true)}
              className="inline-flex items-center gap-1 rounded-radii-md px-2 py-1 text-label-md text-error hover:bg-errorContainer"
            >
              <Trash2 size={14} aria-hidden />
              {t("notes.marks.remove")}
            </button>
          </div>
        )}
      </div>
      {editing && (
        <form
          className="flex flex-wrap items-end gap-2 px-2"
          onSubmit={(e) => {
            e.preventDefault();
            relabel.mutate(draft.trim() || null);
          }}
        >
          <label className="flex min-w-0 flex-1 flex-col gap-1 text-label-md text-onSurfaceVariant">
            {t("notes.marks.label")}
            <input
              type="text"
              value={draft}
              maxLength={MARK_LABEL_MAX}
              autoComplete="off"
              autoFocus
              onChange={(e) => setDraft(e.target.value)}
              onKeyDown={(e) => {
                if (e.key === "Escape") setEditing(false);
              }}
              className="rounded-radii-md border border-outlineVariant bg-surfaceContainerLowest px-3 py-2 text-body-md text-onSurface"
            />
          </label>
          <button
            type="submit"
            disabled={relabel.isPending}
            className="rounded-radii-lg bg-primary px-4 py-2 text-label-lg text-onPrimary disabled:opacity-60"
          >
            {t("common.save")}
          </button>
          <button
            type="button"
            onClick={() => setEditing(false)}
            className="rounded-radii-lg border border-outlineVariant px-4 py-2 text-label-lg text-onSurface"
          >
            {t("common.cancel")}
          </button>
        </form>
      )}
      <ConfirmDialog
        open={confirmRemove}
        onOpenChange={setConfirmRemove}
        title={t("notes.marks.removeTitle")}
        description={t("notes.marks.removeDescription")}
        confirmLabel={t("notes.marks.remove")}
        destructive
        pending={remove.isPending}
        onConfirm={() => remove.mutate()}
      />
    </li>
  );
}
