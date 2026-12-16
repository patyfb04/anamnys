import { useEffect, useRef, useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { createFileRoute, Link, useNavigate } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { isAxiosError } from "axios";
import { AlertCircle, ArrowLeft, ChevronDown, ClipboardList, FileText, Loader2, PenLine, ScrollText, ShieldCheck } from "lucide-react";
import { notesApi } from "@anamnys/shared/api/notes";
import { excerptsApi } from "@anamnys/shared/api/excerpts";
import { intakeApi } from "@anamnys/shared/api/intake";
import { patientsApi } from "@anamnys/shared/api/patients";
import type { LiveNoteFormat, NoteDetail, QuoteSelection, ThemeSelection } from "@anamnys/shared/lib/types";
import Avatar from "@anamnys/shared/ui/Avatar";
import Badge from "@anamnys/shared/ui/Badge";
import DetailCard from "@/components/patients/detail/DetailCard";
import NoteSections from "@/components/notes/NoteSections";
import { highlightTokens } from "@/components/notes/PseudonymTokens";
import { pseudonymizationApi } from "@anamnys/shared/api/pseudonymization";
import { ApiError } from "@anamnys/shared/api/client";
import { toast } from "@anamnys/shared/ui/Toaster";
import RestructureControl from "@/components/notes/RestructureControl";
import SignCard from "@/components/notes/SignCard";
import NoteThemes from "@/components/themes/NoteThemes";
import { useFeature } from "@anamnys/shared/api/entitlements";
import NoteFollowUps from "@/components/notes/NoteFollowUps";
import NoteQuotes from "@/components/notes/NoteQuotes";
import SessionScalesCard from "@/components/scales/SessionScalesCard";
import IntakeShortcut from "@/components/intake/IntakeShortcut";
import NoteMarks from "@/components/notes/NoteMarks";
import { marksKey } from "@anamnys/shared/api/sessionMarks";
import NoteSpeechMarkers from "@/components/notes/NoteSpeechMarkers";
import { noteSpeechMarkersKey } from "@anamnys/shared/api/speechMarkers";
import { intakeKey, intakesKey } from "@/components/intake/intakeModel";

const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export const Route = createFileRoute("/_app/notes/$noteId")({
  // Only an opaque excerpt id in the URL; the passage itself is loaded, never passed.
  validateSearch: (search: Record<string, unknown>): { excerpt?: string } => ({
    excerpt: typeof search.excerpt === "string" && UUID.test(search.excerpt) ? search.excerpt : undefined,
  }),
  component: NotePage,
});

// The note produced by a live session: AI sections, raw transcript, regeneration, per-section
// editing and signing (design/specs/2026-10-13-note-review-and-signing-design.md §5).
function NotePage() {
  const { t } = useTranslation();
  const { noteId } = Route.useParams();
  const longitudinal = useFeature("longitudinal");
  const { excerpt } = Route.useSearch();
  const [activeExcerptId, setActiveExcerptId] = useState<string | null>(excerpt ?? null);
  useEffect(() => {
    setActiveExcerptId(excerpt ?? null);
  }, [excerpt]);
  const [selection, setSelection] = useState<ThemeSelection | null>(null);
  const [followUpSelection, setFollowUpSelection] = useState<ThemeSelection | null>(null);
  const [quoteSelection, setQuoteSelection] = useState<QuoteSelection | null>(null);
  const passage = useQuery({
    queryKey: ["excerpt", activeExcerptId],
    queryFn: () => excerptsApi.get(activeExcerptId!),
    enabled: !!activeExcerptId,
    staleTime: 30_000,
  });
  const query = useQuery({
    queryKey: ["note", noteId],
    queryFn: () => notesApi.getDetail(noteId),
    refetchInterval: (q) =>
      q.state.data?.status === "Processing" || q.state.data?.structureStatus === "pending" ? 5000 : false,
  });

  const queryClient = useQueryClient();
  const navigate = useNavigate();
  // Marked moments (F-42): the transcript passage of the mark clicked, highlighted in the transcript card.
  const [activeMarkExcerptId, setActiveMarkExcerptId] = useState<string | null>(null);
  const [transcriptOpen, setTranscriptOpen] = useState<boolean | null>(null);
  const markPassage = useQuery({
    queryKey: ["excerpt-transcript", activeMarkExcerptId],
    queryFn: () => excerptsApi.getTranscript(activeMarkExcerptId!),
    enabled: !!activeMarkExcerptId,
    staleTime: 30_000,
  });
  useEffect(() => {
    if (markPassage.isError) toast.error(t("notes.marks.passageFailed"));
  }, [markPassage.isError, t]);
  // The marks gain their quotes when the transcription finishes (and lose nothing on a purge): refresh on a change.
  const noteStatus = query.data?.status;
  const purgedAt = query.data?.transcriptPurgedAt;
  // structureStatus is a dependency too: the quotes are resolved just after ReadyForReview, and structuring finishes later.
  const structureStatus = query.data?.structureStatus;
  useEffect(() => {
    if (noteStatus) void queryClient.invalidateQueries({ queryKey: marksKey(noteId) });
  }, [noteStatus, purgedAt, structureStatus, noteId, queryClient]);
  // The speech markers are written just after ReadyForReview; structureStatus is a dependency too, so an empty answer fetched earlier does not stick.
  useEffect(() => {
    if (noteStatus) void queryClient.invalidateQueries({ queryKey: noteSpeechMarkersKey(noteId) });
  }, [noteStatus, structureStatus, noteId, queryClient]);
  // The transcript's default (open while the sections are still pending) is settled once, when it first appears;
  // afterwards only the provider's toggle and a mark click change it.
  const hasTranscript = !!query.data?.rawTranscript;
  const sectionCount = query.data?.sections.length ?? 0;
  useEffect(() => {
    if (hasTranscript) setTranscriptOpen((current) => current ?? sectionCount === 0);
  }, [hasTranscript, sectionCount]);
  const patientId = query.data?.patientId;
  const patient = useQuery({
    queryKey: ["patient", patientId],
    queryFn: () => patientsApi.get(patientId!),
    enabled: !!patientId,
  });

  if (!query.data) {
    return query.isError ? <p className="p-8 text-body-lg text-error">{t("noteView.notFound")}</p> : null;
  }
  const note = query.data;
  // Signing an Anamnese note with answers for the record goes straight to "Levar para o prontuário".
  const openTransfersAfterSigning = async () => {
    if (note.format !== "Anamnese" || !note.intakeId) return;
    const intakeId = note.intakeId;
    try {
      const intake = await queryClient.fetchQuery({
        queryKey: intakeKey(intakeId),
        queryFn: () => intakeApi.get(intakeId),
        staleTime: 0,
      });
      if (intake.pendingTransfers > 0) {
        await navigate({
          to: "/patients/$patientId/intake/$intakeId",
          params: { patientId: note.patientId, intakeId },
          search: { transfers: 1 },
        });
      }
    } catch {
      // Staying on the signed note is fine; the patient card still offers the pending items.
    }
  };
  const hasSections = note.sections.length > 0;
  const editable = note.status === "ReadyForReview" && !note.signedAt && note.structureStatus !== "pending";
  const aiDraft = note.sectionsByAi && hasSections && !note.sections.some((s) => s.editedAt);
  const canRestructure =
    editable &&
    note.structureFailure !== "too_long" &&
    !!note.rawTranscript &&
    !note.sections.some((s) => s.editedAt);

  return (
    <div className="flex flex-col gap-6 p-4 md:p-8">
      <Link
        to="/patients/$patientId"
        params={{ patientId: note.patientId }}
        className="inline-flex items-center gap-1 self-start text-label-lg text-primary hover:underline"
      >
        <ArrowLeft size={16} />
        {t("noteView.backToPatient")}
      </Link>

      <header className="flex items-center gap-4 min-w-0">
        <Avatar name={note.patientName} size={64} />
        <div className="min-w-0">
          <h1 className="truncate text-headline-lg text-onSurface">{note.patientName}</h1>
          <div className="mt-1 flex flex-wrap items-center gap-2 text-body-md text-onSurfaceVariant">
            <span>{new Date(note.createdAt).toLocaleString("pt-BR")}</span>
            <Badge label={t(`liveSession.formats.${note.format}`, { defaultValue: note.format })} tone="primary" />
            {note.signedAt ? (
              <Badge label={t("noteView.signed")} tone="mint" />
            ) : aiDraft ? (
              <Badge label={t("noteView.aiDraft")} tone="lavender" />
            ) : (
              <Badge label={t("noteView.inReview")} tone="blue" />
            )}
          </div>
          {note.audioDestroyedAt && note.audioOutcome && (
            <p className="mt-2 flex flex-wrap items-center gap-2 text-body-sm text-onSurfaceVariant">
              <ShieldCheck size={16} className="shrink-0 text-primary" aria-hidden />
              <span>
                {t(`notes.audio.destroyed.${note.audioOutcome}`, {
                  date: new Date(note.audioDestroyedAt).toLocaleDateString("pt-BR"),
                  time: new Date(note.audioDestroyedAt).toLocaleTimeString("pt-BR", { hour: "2-digit", minute: "2-digit" }),
                })}
              </span>
              {note.audioSources?.some((s) => s === "online_capture" || s === "online_speaker" || s === "room") && (
                <Badge label={t("notes.audio.online")} tone="blue" />
              )}
            </p>
          )}
        </div>
      </header>

      {note.intakeId ? (
        <Link
          to="/patients/$patientId/intake/$intakeId"
          params={{ patientId: note.patientId, intakeId: note.intakeId }}
          className="inline-flex items-center gap-1 self-start text-label-lg text-primary hover:underline"
        >
          <ClipboardList size={16} aria-hidden />
          {t("intake.note.viewIntake")}
        </Link>
      ) : (
        !note.signedAt &&
        note.status !== "Failed" && (
          <IntakeShortcut patientId={note.patientId} enabled={!!patient.data && !patient.data.archivedAt} />
        )
      )}

      <div className="grid gap-6 lg:grid-cols-3">
        <div className="flex flex-col gap-6 lg:col-span-2">
          <DetailCard title={t("noteView.note")} icon={<FileText size={20} />}>
            <NoteBody note={note} onRetried={() => void query.refetch()} />
            {hasSections && (
              <NoteSections
                sections={note.sections}
                editable={editable}
                noteId={noteId}
                markTokens={!!note.transcriptPseudonymized}
                onSaved={() => void query.refetch()}
                highlight={passage.data && passage.data.id === activeExcerptId && passage.data.noteId === noteId ? passage.data : null}
                onMark={(note.status === "ReadyForReview" || !!note.signedAt) && patient.data && !patient.data.archivedAt ? setSelection : undefined}
                onMarkFollowUp={longitudinal.allowed && (note.status === "ReadyForReview" || !!note.signedAt) && patient.data && !patient.data.archivedAt ? setFollowUpSelection : undefined}
                onMarkQuote={longitudinal.allowed && (note.status === "ReadyForReview" || !!note.signedAt) && patient.data && !patient.data.archivedAt ? setQuoteSelection : undefined}
              />
            )}
            {!hasSections && editable && <WriteManually noteId={noteId} onCreated={() => void query.refetch()} />}
            {(note.status === "ReadyForReview" || !!note.signedAt) && (
              <NoteThemes
                noteId={noteId}
                patientId={note.patientId}
                structureStatus={note.structureStatus ?? undefined}
                sections={note.sections}
                activeExcerptId={activeExcerptId}
                onActivate={setActiveExcerptId}
                selection={selection}
                onSelectionDone={() => setSelection(null)}
              />
            )}
            {(note.status === "ReadyForReview" || !!note.signedAt) && (
              <NoteQuotes
                noteId={noteId}
                patientId={note.patientId}
                selection={quoteSelection}
                onSelectionDone={() => setQuoteSelection(null)}
              />
            )}
            {longitudinal.allowed && (note.status === "ReadyForReview" || !!note.signedAt) && (
              <NoteFollowUps
                noteId={noteId}
                patientId={note.patientId}
                noteCreatedAt={note.createdAt}
                sections={note.sections}
                selection={followUpSelection}
                onSelectionDone={() => setFollowUpSelection(null)}
              />
            )}
          </DetailCard>
          {(note.status === "ReadyForReview" || !!note.signedAt) && (
            <NoteMarks
              noteId={noteId}
              editable={!note.signedAt}
              purged={!!note.transcriptPurgedAt || !note.rawTranscript}
              activeExcerptId={activeMarkExcerptId}
              onOpen={(id) => {
                setActiveMarkExcerptId(id);
                setTranscriptOpen(true);
              }}
              onRemoved={(id) => setActiveMarkExcerptId((current) => (id && current === id ? null : current))}
            />
          )}
          {note.transcriptPurgedAt ? (
            <p className="text-body-sm text-onSurfaceVariant">
              {t(note.inputMode === "Text" ? "transcriptRetention.purgedOnText" : "transcriptRetention.purgedOn", {
                date: new Date(note.transcriptPurgedAt).toLocaleDateString("pt-BR", { timeZone: "America/Sao_Paulo" }),
              })}
            </p>
          ) : (
            note.rawTranscript &&
            note.transcriptKeptUntil && (
              <p className="text-body-sm text-onSurfaceVariant">
                {t(note.inputMode === "Text" ? "transcriptRetention.keptUntilText" : "transcriptRetention.keptUntil", {
                  date: new Date(note.transcriptKeptUntil).toLocaleDateString("pt-BR", { timeZone: "America/Sao_Paulo" }),
                })}
              </p>
            )
          )}
          {note.rawTranscript && (
            <TranscriptCard
              text={note.rawTranscript}
              markTokens={!!note.transcriptPseudonymized}
              open={transcriptOpen ?? !hasSections}
              onOpenChange={setTranscriptOpen}
              highlight={
                activeMarkExcerptId &&
                markPassage.data &&
                !markPassage.data.purged &&
                markPassage.data.noteId === noteId &&
                markPassage.data.text === note.rawTranscript
                  ? { key: activeMarkExcerptId, start: markPassage.data.start, end: markPassage.data.end }
                  : null
              }
              title={note.inputMode === "Text" ? t("noteView.originalText") : t("noteView.transcript")}
            />
          )}
          {(note.status === "ReadyForReview" || !!note.signedAt) && longitudinal.allowed && <NoteSpeechMarkers noteId={noteId} />}
        </div>

        <div className="flex flex-col gap-6">
          {(note.status === "ReadyForReview" || !!note.signedAt) && <SignCard note={note} onSigned={() => { void queryClient.invalidateQueries({ queryKey: ["plan-adherence", note.patientId] }); if (note.intakeId) { void queryClient.invalidateQueries({ queryKey: intakeKey(note.intakeId) }); void queryClient.invalidateQueries({ queryKey: intakesKey(note.patientId) }); } return query.refetch(); }} afterSign={openTransfersAfterSigning} />}
          {canRestructure && (
            <RestructureControl noteId={noteId} format={note.format} onRequested={() => void query.refetch()} />
          )}
          {note.sessionId && <SessionScalesCard patientId={note.patientId} sessionId={note.sessionId} />}
        </div>
      </div>
    </div>
  );
}

// Shown when the AI produced no sections: the provider can start from blank sections instead.
function WriteManually({ noteId, onCreated }: { noteId: string; onCreated: () => void }) {
  const { t } = useTranslation();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(false);

  const create = async () => {
    setBusy(true);
    setError(false);
    try {
      await notesApi.createBlankSections(noteId);
      onCreated();
    } catch (e) {
      // 409: the note changed meanwhile (sections already exist, structuring started, signed) — show it.
      if (isAxiosError(e) && e.response?.status === 409) onCreated();
      else setError(true);
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="flex flex-col items-start gap-3 rounded-radii-lg bg-surfaceContainerLow p-4">
      <p className="text-body-md text-onSurfaceVariant">{t("noteView.writeManuallyHint")}</p>
      <button
        type="button"
        disabled={busy}
        onClick={create}
        className="inline-flex items-center gap-2 rounded-radii-lg bg-primary px-4 py-2 text-label-lg text-onPrimary disabled:opacity-60"
      >
        <PenLine size={16} aria-hidden />
        {t("noteView.writeManually")}
      </button>
      {error && (
        <p role="alert" className="text-body-sm text-error">
          {t("noteView.editErrors.generic")}
        </p>
      )}
    </div>
  );
}

// The raw transcript can be long (up to ~35 min of speech), so it starts collapsed once the note
// has sections; with no sections it is the note, so it starts open.
// A marked moment's passage (F-42) is highlighted and scrolled to, as excerpt chips do in the sections.
function TranscriptCard({ text, open, onOpenChange, title, markTokens, highlight }: {
  text: string;
  open: boolean;
  onOpenChange: (open: boolean) => void;
  title: string;
  markTokens: boolean;
  highlight: { key: string; start: number; end: number } | null;
}) {
  const { t } = useTranslation();
  const markRef = useRef<HTMLElement>(null);
  const show = (s: string) => (markTokens ? highlightTokens(s) : s);
  const range = highlight && highlight.start >= 0 && highlight.end > highlight.start && highlight.end <= text.length ? highlight : null;
  const rangeKey = range ? `${range.key}:${range.start}` : null;
  useEffect(() => {
    if (open && rangeKey) markRef.current?.scrollIntoView({ behavior: "smooth", block: "center" });
  }, [open, rangeKey]);
  return (
    <DetailCard
      title={title}
      icon={<ScrollText size={20} />}
      className={open ? undefined : "[&>div]:mb-0"}
      action={
        <button
          type="button"
          onClick={() => onOpenChange(!open)}
          aria-expanded={open}
          aria-controls="note-transcript"
          className="inline-flex items-center gap-1 rounded-radii-md px-2 py-1 text-label-md text-primary hover:bg-pastelLavender"
        >
          {open ? t("noteView.hideTranscript") : t("noteView.showTranscript")}
          <ChevronDown size={16} aria-hidden className={`transition-transform ${open ? "rotate-180" : ""}`} />
        </button>
      }
    >
      {open && markTokens && (
        <p className="mb-3 flex items-start gap-2 text-body-sm text-onSurfaceVariant">
          <ShieldCheck size={16} className="mt-0.5 shrink-0 text-primary" aria-hidden />
          {t("pseudonymization.notice")}
        </p>
      )}
      {open && (
        <p id="note-transcript" className="max-h-96 overflow-y-auto whitespace-pre-wrap text-body-md text-onSurface">
          {range ? (
            <>
              {show(text.slice(0, range.start))}
              <mark
                ref={markRef}
                className="rounded-sm bg-pastelLavender text-onSurface underline decoration-primary decoration-2 underline-offset-2"
              >
                {show(text.slice(range.start, range.end))}
              </mark>
              {show(text.slice(range.end))}
            </>
          ) : (
            show(text)
          )}
        </p>
      )}
    </DetailCard>
  );
}

// Processing, structuring and failure states shown at the top of the note card.
function NoteBody({ note, onRetried }: { note: NoteDetail; onRetried: () => void }) {
  const { t } = useTranslation();
  const [retrying, setRetrying] = useState(false);

  const retry = async () => {
    setRetrying(true);
    try {
      await notesApi.restructure(note.id, note.format as LiveNoteFormat);
      onRetried();
    } catch {
      // The failure message stays; the provider can try again.
    } finally {
      setRetrying(false);
    }
  };

  const retryProtection = async () => {
    setRetrying(true);
    try {
      await pseudonymizationApi.retry(note.id);
    } catch (e) {
      // 404/409/410: the refetch below shows the note as it is now (the text may be gone).
      const status = e instanceof ApiError ? e.status : undefined;
      if (status !== 404 && status !== 409 && status !== 410) toast.error(t("pseudonymization.failed.retryFailed"));
    } finally {
      setRetrying(false);
      onRetried();
    }
  };

  if (note.status === "Processing" || note.structureStatus === "pending") {
    // An AI-mode note has no stored text until the pseudonymisation step finishes.
    const protecting = note.status === "Processing" && note.inputMode === "Text" && !note.rawTranscript;
    return (
      <p className="mb-4 flex items-center gap-2 rounded-radii-lg bg-surfaceContainerLow p-4 text-body-md text-onSurfaceVariant">
        <Loader2 size={18} className="animate-spin text-primary" aria-hidden />
        {protecting
          ? t("pseudonymization.processing")
          : note.status === "Processing"
            ? t("noteView.processing")
            : t("noteView.structuring")}
      </p>
    );
  }
  if (note.status === "Failed" && note.failureReason === "pseudonymization_failed") {
    return (
      <div className="mb-4 flex flex-col items-start gap-3 rounded-radii-lg bg-errorContainer p-4 text-onErrorContainer">
        <p className="flex items-center gap-2 text-body-md">
          <AlertCircle size={18} aria-hidden />
          {t("pseudonymization.failed.title")}
        </p>
        <p className="text-body-sm">
          {note.pseudonymizationRetryable ? t("pseudonymization.failed.retryable") : t("pseudonymization.failed.gone")}
        </p>
        {note.pseudonymizationRetryable && (
          <button
            type="button"
            disabled={retrying}
            onClick={retryProtection}
            aria-busy={retrying}
            className="inline-flex items-center gap-2 rounded-radii-lg bg-primary px-4 py-2 text-label-lg text-onPrimary disabled:opacity-60"
          >
            {retrying && <Loader2 size={14} className="animate-spin" aria-hidden />}
            {t("pseudonymization.failed.retry")}
          </button>
        )}
      </div>
    );
  }
  if (note.status === "Failed") {
    return (
      <p className="flex items-center gap-2 rounded-radii-lg bg-errorContainer p-4 text-body-md text-onErrorContainer">
        <AlertCircle size={18} aria-hidden />
        {note.failureReason === "server_restart" && note.inputMode === "Text"
          ? t("liveSession.failed.server_restart_text")
          : note.failureReason
            ? t(`liveSession.failed.${note.failureReason}`)
            : t("noteView.failed")}
      </p>
    );
  }
  if (note.structureStatus === "failed") {
    return (
      <div className="mb-4 flex flex-col items-start gap-3 rounded-radii-lg bg-errorContainer p-4 text-onErrorContainer">
        <p className="flex items-center gap-2 text-body-md">
          <AlertCircle size={18} aria-hidden />
          {t(`noteView.structureFailed.${note.structureFailure ?? "model_error"}`)}
        </p>
        {note.structureFailure !== "too_long" && (
          <button
            type="button"
            disabled={retrying}
            onClick={retry}
            className="rounded-radii-lg bg-primary px-4 py-2 text-label-lg text-onPrimary disabled:opacity-60"
          >
            {t("noteView.retry")}
          </button>
        )}
      </div>
    );
  }
  return null;
}
