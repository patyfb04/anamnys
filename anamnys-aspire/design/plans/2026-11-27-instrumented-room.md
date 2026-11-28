# Instrumented Session (H2-3: F-42) — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** "Marcar este momento" during any session recording, resolved after transcription into a transcript excerpt reference shown on the note, plus a read-only "Contexto da sessão" panel (open follow-ups, plan objectives, previous note) in Sessão ao vivo.

**Architecture:** New `SessionMarks` table and `ExcerptRefs` source type `transcript`; `TranscriptionHub.Mark` stores the buffered-audio position; the transcription job keeps Whisper segment timings and the pseudonymisation replacement positions to map each mark to the stored transcript and create the reference; provider endpoints list/relabel/remove marks; provider UI adds the mark button, the note section and the side panel.

**Tech Stack:** .NET 10, EF Core + Npgsql, SignalR, Whisper.net, React 19 + TanStack Query, i18next, Vitest (packages/shared).

**Spec:** `design/specs/2026-11-27-instrumented-room-design.md` (binding). Background chapters 25, 34, 45, 46, 47, 48.

## Global Constraints

- Branch `feature/instrumented-room` (already created from develop). **Subagents never commit, stage, stash or switch branches;** nothing is committed before the user has seen the changes.
- Server tests: `timeout 1500 dotnet run --project anamnys-aspire.Tests/anamnys-aspire.Tests.csproj -- -class "*X*"` from `anamnys-aspire/` (never `dotnet test`); one test process at a time; output to a file in the scratchpad `C:/Users/patri/AppData/Local/Temp/claude/cddb4cc4d594bfe5/5c14b98d-81b1-4ae5-b440-b22a589e8105/scratchpad/` and grep it. Fixture classes need Docker up and no AppHost/Server/aspire process running (Aspire is stopped now; never start it). If the AppHost's npm installers fail with "Cannot read properties of null (reading 'location')", run `npm install` once at `anamnys-aspire/` and retry. Scratch databases for new-schema tests; do not apply migrations to the dev DB.
- Front tests: `npx vitest run` in `packages/shared`; `npm run build` / `npm run lint` in `apps/provider`.
- Change files only with Edit/Write (keep UTF-8 accents).
- Never log or store labels, quotes or transcript text outside `RawTranscript`/`ExcerptRefs.Quote`/`SessionMarks.Label`; log events carry ids, `AtMs` and codes only. Pseudonymisation replacement data carries positions and lengths only, never surface strings (chapter 46 §2).
- Audit values: ids and codes only (never the label).
- Provider scoping; 404 for foreign ids; 401 first; `no-store`.
- Limits verbatim: label ≤ 80 characters; 50 marks per recording (`409 too_many_marks`); window `[AtMs − 20 000, AtMs + 5 000]` ms; quote ≤ 200 characters.
- Copy in `pt.json`. Code style per `anamnys-aspire/CLAUDE.md`.

## File map

| Area | Files | Task |
|---|---|---|
| Migration + entity | `design/migrations/2026-11-27-session-marks.sql`, `anamnys-db-script.sql`, `Data/Entities/SessionMark.cs`, DbContext mapping, migration tests (`Data/SessionMarksMigrationTests.cs` + chains) | 1 |
| Timings + mapping + resolution | `LiveSession/ITranscriber.cs`, `WhisperTranscriber.cs`, `NoteTranscription.cs` / worker, `Pseudonymization/*` (replacement positions), new `LiveSession/MarkResolver.cs` (pure) | 2 |
| Hub + endpoints + passage | `LiveSession/TranscriptionHub.cs` (`Mark`), `RecordingBuffers.cs` (buffered ms), new `LiveSession/MarkEndpoints.cs`, `Excerpts/*` (transcript passage), `.http` | 3 |
| Provider marks UI | `apps/provider/src/lib/signalr.ts`, `hooks/useLiveRecorder.ts`, `components/live-session/RecordingCard.tsx`, room panel, `routes/_app/notes/$noteId.tsx` + new `components/notes/NoteMarks.tsx`, `packages/shared/src/lib/markTime.ts` (+test), `pt.json` | 4 |
| Provider panel | new `components/live-session/SessionContextPanel.tsx`, `routes/_app/live-session.tsx`, `pt.json` | 5 |
| Docs | chapter 49, chapters 25/46/47/48, index, status, gaps | 6 |

---

### Task 1: Data — `SessionMarks`, `transcript` excerpt source, audit actions

**Files:** spec §2 (migration idempotent, one transaction, mirrored in `anamnys-db-script.sql`, appended to every migration-test chain that already lists `2026-11-21-own-room.sql`); entity `SessionMark` + mapping in `AnamnysDbContext`; tests `anamnys-aspire.Tests/Data/SessionMarksMigrationTests.cs`.

**Interfaces (produced):**
- Entity `SessionMark { Guid Id; Guid ProviderId; Guid NoteId; Guid RecordingId; int AtMs; string? Label; Guid? ExcerptRefId; DateTimeOffset CreatedAt; }`, `DbSet<SessionMark> SessionMarks`.
- `ExcerptRefs.SourceType` accepts `transcript` (SectionKey null, Kind `exact`).
- Audit actions `session_mark_created`, `session_mark_removed`, `session_mark_relabelled` accepted by `AuditEntries_subject_ck` (follow the pattern of `2026-11-21-own-room.sql`: drop/recreate only if the new value is missing).
- Constants for limits in a small static class `LiveSession/SessionMarkRules.cs`: `MaxLabelLength = 80`, `MaxMarksPerRecording = 50`, `WindowBeforeMs = 20000`, `WindowAfterMs = 5000`, `MaxQuoteLength = 200`.

- [ ] Tests first: migration applies on a fresh scratch DB and twice in a row; label > 80 refused by the check; `AtMs < 0` refused; foreign provider/note pair refused (composite check pattern of `RecordingConsents_Patient_fk`); `ExcerptRefs` row with `transcript` accepted, with an unknown source type refused if a source check exists; note delete cascades marks; excerpt delete sets `ExcerptRefId` null.
- [ ] Implement; run `-class "*SessionMarksMigrationTests*"` and the existing migration chain classes.

### Task 2: Server — Whisper timings, pseudonymisation positions, mark resolution

**Files:** `LiveSession/ITranscriber.cs`, `WhisperTranscriber.cs`, the transcription job path (`NoteTranscription.cs` / `TranscriptionWorker.cs`), `Pseudonymization/` step, new `LiveSession/MarkResolver.cs`; tests `anamnys-aspire.Tests/LiveSession/MarkResolverTests.cs`, extend the existing transcription/pseudonymisation tests.

**Interfaces (produced):**

```csharp
public sealed record TranscriptSegment(int StartMs, int EndMs, int TextStart, int TextEnd); // range in the cleaned raw text
public sealed record TranscriptionResult(string Text, IReadOnlyList<TranscriptSegment> Segments);
// ITranscriber.TranscribeAsync now returns TranscriptionResult (Text identical to today's output).

public sealed record TextReplacement(int InputStart, int InputEnd, int OutputLength); // positions only, never strings
// The pseudonymisation step returns its output text plus IReadOnlyList<TextReplacement> (ordered, non-overlapping).

public static class MarkResolver
{
    // Maps a raw-text offset to the stored-text offset through the replacements (an offset inside a replaced range maps
    // to the start of its token).
    public static int MapOffset(int rawOffset, IReadOnlyList<TextReplacement> replacements);
    // Window [atMs - 20000, atMs + 5000] clamped; segments overlapping it; mapped range; trimmed to whole words; cut to
    // 200 chars keeping the end nearest atMs. Null when no segment overlaps or the mapped text is blank.
    public static ResolvedPassage? Resolve(int atMs, IReadOnlyList<TranscriptSegment> segments,
        IReadOnlyList<TextReplacement> replacements, string storedText);
}
public sealed record ResolvedPassage(int Start, int End, string Quote);
```

Job behaviour (spec §3): after `RawTranscript` is written and before structuring, load the note's marks, resolve each, create the `ExcerptRef` (`transcript`, exact, offsets, quote, `DatedAt` per chapter 25 §2) and set `ExcerptRefId`; existing references of these marks are replaced on a retry. Marks with no passage keep `ExcerptRefId` null. A failed transcription or pseudonymisation leaves marks untouched. Nothing new is logged except counts.

- [ ] Failing tests: `MapOffset` before/inside/after replacements and with several; `Resolve` (window clamp at 0 and at the end, silence → null, trim to words, 200-char cut keeps the part nearest `atMs`, a replacement inside the window yields the token in the quote and correct offsets into `storedText`); job test with a fake transcriber returning segments and a fake/real pseudonymisation producing a replacement: marks get references with quotes that equal `storedText[Start..End]`; retry replaces; failure leaves none. Existing transcription and pseudonymisation tests keep passing (the text output is unchanged).
- [ ] Implement; run `-class "*MarkResolverTests*"`, the transcription and pseudonymisation classes.

### Task 3: Server — `Mark` on the hub, marks endpoints, transcript passage

**Files:** `LiveSession/TranscriptionHub.cs`, `RecordingBuffers.cs` (expose buffered duration in ms for a recording), new `LiveSession/MarkEndpoints.cs` (+ registration), `Excerpts/ExcerptService.cs` / `ExcerptEndpoints.cs` (serve `transcript`), `anamnys-aspire.Server.http`; tests `anamnys-aspire.Tests/LiveSession/SessionMarkHubTests.cs`, `SessionMarkEndpointsTests.cs`, excerpt passage test.

**Interfaces (produced):**
- Hub `Task<MarkAck> Mark(Guid recordingId, string? label)`; `MarkAck(string Status, Guid? MarkId, int? AtMs)`; statuses `ok | not_found | not_recording | too_many_marks | invalid_label`. Owner only (foreign → `not_found`), session recordings only (dictation → `not_recording`), open or paused only. `AtMs` = buffered PCM duration in ms. Audit `session_mark_created` (note id + mark id).
- `GET /api/phi/notes/{noteId}/marks` → `[{ id, atMs, label, excerpt: { id, quote } | null }]` by `AtMs`.
- `PATCH /api/phi/notes/{noteId}/marks/{id}` body `{ label: string | null }` → 204; `DELETE …/{id}` → 204; both `409 note_signed` when the note is signed; audited (`session_mark_relabelled`, `session_mark_removed`); label rules as the hub (`400 invalid_label`).
- Excerpt passage for `transcript`: `{ sourceType: "transcript", noteId, quote, start, end, text }` or `{ sourceType: "transcript", noteId, quote, purged: true }` when `TranscriptPurgedAt` is set.

- [ ] Failing tests per spec §7 server list (hub and endpoints), including: pause excluded from `AtMs` (append chunks, pause, mark), 51st mark → `too_many_marks`, label 81 → `invalid_label`, after finalize → `not_recording`, foreign provider → `not_found`; endpoints scoping/401/404/409; audit rows carry no label; passage normal and purged.
- [ ] Implement; run the new classes and `*Excerpt*`, `*TranscriptionHub*`.

### Task 4: Provider — mark button, label, note section

**Files:** `packages/shared/src/lib/markTime.ts` + `markTime.test.ts`; `apps/provider/src/lib/signalr.ts` (`mark(recordingId, label)`), `hooks/useLiveRecorder.ts` (expose `mark(label?)` returning `{ status, markId?, atMs? }`), `components/live-session/RecordingCard.tsx` (button, shortcut M, label field for 10 s, toast), the room call panel (same button), new `components/notes/NoteMarks.tsx` and `routes/_app/notes/$noteId.tsx` (section above the transcript; click opens/highlights the passage; edit/remove while unsigned), `api` module for marks, `pt.json`.

**Interfaces:** `formatMarkTime(ms: number): string` → `"mm:ss"` (`"hh:mm:ss"` from 1 h). Copy (`liveSession.marks.*` / `notes.marks.*`): "Marcar este momento", "Rótulo (opcional)", "Momento marcado em {{time}}", "Não foi possível marcar — tente de novo", "Limite de 50 marcas nesta gravação", "Momentos marcados", "sem fala registrada neste momento", "transcrição removida pela regra de guarda", "Editar rótulo", "Remover".

- [ ] Vitest for `formatMarkTime` first (0, 59 999, 60 000, 3 599 999, 3 600 000); implement; UI wiring; shortcut ignored when an input/textarea/contenteditable has focus; disabled when not recording or dictation; build + lint provider; vitest shared.

### Task 5: Provider — "Contexto da sessão" panel

**Files:** new `components/live-session/SessionContextPanel.tsx`, `routes/_app/live-session.tsx`, `pt.json`; reuse the follow-ups and plan data hooks used by `components/notes/NoteFollowUps.tsx` and `components/analysis/PlanCard.tsx`. If no existing endpoint gives the patient's most recent signed note id, add `GET /api/phi/patients/{id}/last-signed-note` → `{ noteId, signedAt } | 204` (provider-scoped, 404 foreign, tests in `anamnys-aspire.Tests`).

Behaviour (spec §5): collapsible, collapsed state in localStorage key `anamnys.liveSession.contextPanel`; sections "Pontos para retomar" (open only, "Ver trecho"), "Plano terapêutico" (F-14 lines), "Nota anterior" (new tab); read-only; hidden for an archived patient; works with and without the room.

- [ ] Implement; build + lint provider; server test if the endpoint was added.

### Task 6: Documentation

Chapter `documentation/49-marked-moments-and-session-panel.md`; chapters 25 (source `transcript`), 46 (replacement positions), 47 (marks survive purge), 48 (panel in the room); index; status (F-42 row, H2 complete, chapter line, dated entry with real test counts); gaps (instrument on screen dropped, live structuring deferred, mark → follow-up); spec updated where the build differs. Confluence after the user's review (controller).
