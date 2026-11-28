# Chapter 49: Marked Moments and the Session Panel (F-42)

How the provider marks moments while a session is being recorded, how each mark becomes a quote with its time on the
note once the transcript is ready, and the read-only "Contexto da sessão" panel next to the recording. Last checked
against the code on 2026-11-28 (H2-3, merged into `develop` as `e5d2760`). Design:
`design/specs/2026-11-27-instrumented-room-design.md`. Depends on chapter 45 (recording buffers, finalize), chapter 46
(pseudonymisation), chapter 25 (excerpt references), chapter 47 (transcript retention) and chapter 48 (the own room).

What a future change has to respect: marks taken during a recording live only in the recording buffer and are written
with the note at finalize (section 3); a label, a quote or transcript text never enters a log line or an audit value
(section 9); the pseudonymisation step exposes replacement **positions** only, never the surface strings (section 4); the
migration `design/migrations/2026-11-27-session-marks.sql` is applied to every persistent environment, the dev database
included, before the new server starts, because finalizing a recording that has marks fails without the `SessionMarks`
table and the audio is lost (section 11); the product still never shows items or collects answers on the patient's screen
(section 1).

---

## 1. Purpose and scope

F-42, the third and last delivery of group H2. Decisions agreed with the user (2026-11-27):

| Topic | Decision |
|---|---|
| Scope | "Marcar este momento" during the recording, and the pre-session panel next to it. |
| Instrument on the patient's screen | **Dropped.** The session and its recording are what matter; showing items or collecting answers is "application" under the CFP rules and would break the F-01 rule (chapter 21: the product never renders items or collects answers). The score keeps being recorded through the existing F-01 flow. |
| Structuring during the session | **Deferred** until a GPU: Whisper and Qwen 7B run on the CPU after the recording, and running structuring live would compete with the recording. |
| Where marking works | Every session recording in Sessão ao vivo (room, tab capture, speaker method, in person). Not dictation. |
| Mark to follow-up | Not built (a possible extra later). |
| Name of the mark's text | "Anotação" in the UI (user, 2026-11-28; it was "Rótulo"): a short free note (≤ 80 characters) the provider writes about the moment. Code, API and audit keep the name `label` (`RelabelMark`, `session_mark_relabelled`). It is shown only on the recording panel and the note's "Momentos marcados"; it does not reach structuring, the note PDF, the dossier, protected sharing or the account export. |

"Pronto quando" was adapted accordingly: during a call the provider marks moments and, once the note is ready, each
marked moment opens the exact transcript passage with its time; the panel shows open follow-ups and plan objectives
without leaving the call.

---

## 2. Data

Migration `design/migrations/2026-11-27-session-marks.sql` (idempotent, one transaction, mirrored in
`anamnys-db-script.sql`, appended to the migration-test chains after `2026-11-21-own-room.sql`):

- `SessionMarks`: `Id`, `ProviderId` (foreign key, cascade), `NoteId`, `RecordingId`, `AtMs` (integer, at least 0), `Label`
  (text, at most 80 characters), `ExcerptRefId` (foreign key to `ExcerptRefs`, set null), `CreatedAt`. The note link is the
  composite foreign key (`NoteId`, `ProviderId`) to `Notes`, cascade, so a mark can never point at another provider's
  note; for that the migration adds the unique key (`Id`, `ProviderId`) on `Notes`. Index (`ProviderId`, `NoteId`). The
  ExcerptRef link is by id only, so the application checks the provider when linking.
- `ExcerptRefs` needed no change: `ExcerptRefs_SourceType_ck` already allowed `transcript` and the `exact` check fits it.
  A transcript reference has `SourceType = 'transcript'`, `SourceId` = the note id, `SectionKey` null, `Kind = 'exact'`,
  offsets into `Notes.RawTranscript` and a quote of at most 200 characters (chapter 25).
- Audit actions (`AuditEntries_subject_ck`): `session_mark_created`, `session_mark_removed`, `session_mark_relabelled`.
- At most 50 marks per recording (the hub answers `too_many_marks`); one constant,
  `SessionMarkRules`, holds the limits (50 marks, 80-character label, the 200-character quote limit shared with
  `ExcerptQueries`).

---

## 3. How a mark is taken

The note does not exist while recording (it is created at finalize) and `SessionMarks.NoteId` is not null. So:

- `TranscriptionHub.Mark(recordingId, label)` answers `MarkAck { status, markId?, atMs? }` with status `ok`,
  `not_found`, `not_recording`, `too_many_marks` or `invalid_label`. Only the recording's provider, only a session
  recording (not dictation), only while the recording is open (paused counts as open).
- The mark is kept **pending in the recording buffer** (`RecordingBuffers`, the entry's `Marks`): the id is generated at
  once, the label is held in memory only. `AtMs` is the duration of the audio the server has buffered at that moment (PCM
  length to milliseconds), so pauses are excluded and the time matches the audio Whisper sees. The label is trimmed,
  empty becomes null, more than 80 characters is `invalid_label`.
- `TranscriptionHub.RelabelMark(recordingId, markId, label)` replaces the pending label (the 10-second label field uses it;
  a `PATCH` is impossible before the note exists). Foreign recording or unknown mark is `not_found`, a finished recording
  is `not_recording`, no audit (the label lands with the row at finalize). The 50 limit counts the pending marks.
- `LiveRecordings.FinalizeAsync` writes the `SessionMarks` rows and one `session_mark_created` audit row per mark (note id
  and mark id) in the same transaction that creates the note (`SessionMarkService.Persist`, only when there are marks).
  `CreatedAt` is the time the mark was taken; the audit `At` is the finalize time.
- A swept or expired buffer, a failed finalize and the "note already exists" path discard the pending marks together with
  the audio (`TakenRecording.Discard()`): there is nothing to transcribe, so nothing is lost beyond the audio itself.

---

## 4. Timings, positions and the resolver

- **Whisper timings.** `ITranscriber.TranscribeAsync` returns `TranscriptionResult(Text, Segments)`, with
  `TranscriptSegment(StartMs, EndMs, TextStart, TextEnd)`: the segment's time and its character range in the cleaned
  concatenation. The text is exactly what it was before (the same non-speech filter and trim; `Trimmed()` shifts the
  ranges by the trim). `ToString()` prints only the length and the segment count.
- **Replacement positions.** The pseudonymisation step (chapter 46) now reports `PseudonymizationResult.Replacements`, a
  list of `TextReplacement(InputStart, InputEnd, OutputLength)`: three integers per replacement, ordered and
  non-overlapping, never the surface string. Nothing with names is stored or logged.
- **`MarkResolver`** (pure, `LiveSession/MarkResolver.cs`). `MapOffset` moves a raw offset to an offset in the stored
  `RawTranscript` by walking the replacements; an offset inside a replaced span goes to the token start, a range end
  inside one keeps the whole token. `Resolve(atMs, segments, replacements, storedText)`: the window is
  `[AtMs - 20 000, AtMs + 5 000]` clamped to the audio; the segments overlapping it give a raw range, mapped to the stored
  text; the range is cut to whole words (a word cut at either edge is dropped); over 200 characters it keeps the end
  nearest `AtMs` (the tail when the mark is nearer the end of the spoken window, else the head). No segment in the window
  (silence), or a blank result, gives no passage.
- **`SessionMarkExcerpts.ResolveAsync`** runs in the transcription job, right after `RawTranscript` is written and before
  structuring (inside `PseudonymizationStep`, on `Done`, when segments were given). In one transaction it clears the
  note's marks' references, creates an `ExcerptRef` (`transcript`, `exact`, `DatedAt` by the chapter 25 rule) for every
  resolved mark and deletes the earlier transcript references of those marks, so a re-run replaces them. A silent mark
  keeps its time and label with `ExcerptRefId` null. It is best effort: an exception is caught and logged with the
  exception type only, and the transcript stays Ready.
- **Retry.** The only retry of a live transcript is "Tentar de novo" after a pseudonymisation failure (the audio is gone),
  so the held text (chapter 46 section 7) now also keeps the segments (integers only), and the retry resolves the marks.
  A transcription failure, no speech, or a "Nota com IA" job leaves the marks untouched.

---

## 5. Endpoints

All under `/api/phi`, provider-scoped, 401 before anything, 404 for another provider's ids, `Cache-Control: no-store`.

| Route | What |
|---|---|
| `GET notes/{noteId}/marks` | `[{ id, atMs, label, excerpt: { id, quote } or null }]` ordered by `atMs`; only references of the provider are joined |
| `PATCH notes/{noteId}/marks/{id}` | `{ label }`; `204`; `400 invalid_label`; `409 note_signed` |
| `DELETE notes/{noteId}/marks/{id}` | `204`; removes the mark and its transcript reference in one transaction; `409 note_signed` |
| `GET providers/me/excerpts/{id}` | The existing passage endpoint also serves `transcript` references: `{ sourceType: "transcript", noteId, quote, start, end, text }`, or `{ sourceType, noteId, quote, purged: true }` when the transcript was removed by retention; `start`/`end` are null if the offsets no longer match the quote |

`PATCH` and `DELETE` run under the patient and note locks with the note re-read, so a note signed or a mark removed
meanwhile gives `409` or `404`, never an exception. They write `session_mark_relabelled` and `session_mark_removed`
(note id and mark id only). The signed state is `Notes.SignedAt` not null. The requests are documented in
`anamnys-aspire.Server.http`, with the hub methods.

---

## 6. Provider UI: marking

- **Recording panel** (`RecordingCard`, only for a session recording in the `recording` state): "Marcar este momento",
  shortcut **M** (a window listener registered only while marking is possible; ignored inside inputs, textareas, selects
  and editable elements, with Ctrl, Meta, Alt or Shift, or while repeating). A toast "Momento marcado em mm:ss" (the time
  only, never the label). Disabled while paused, suspended, finalizing, and at 50 marks ("Limite de 50 marcas nesta
  gravação"). `useMarkMoment` holds the state; `formatMarkTime` (`packages/shared/src/lib/markTime.ts`) formats `mm:ss`,
  or `hh:mm:ss` from one hour.
- **Label field** "Anotação (opcional)" for 10 seconds after a mark (the timer waits while it has focus), saved through
  `RelabelMark`; Enter saves, Esc closes, 80 characters. A label still typed when Stop (or "end the call") is clicked is
  saved through `RelabelMark` first, while the server still holds the marks.
- **Own room:** the same button sits in the call control bar (`extraControls` slot of `RoomStage`), sharing one state with
  the card's button.
- **Failure:** a mark while the hub is reconnecting, or any non-`ok` answer other than the limit, shows "Não foi possível
  marcar — tente de novo" (toast plus an inline alert); there is no queue, the moment is gone.

---

## 7. Provider UI: the note

`components/notes/NoteMarks.tsx`, section "Momentos marcados" above the transcript, shown when the note is
`ReadyForReview` or signed and has marks. Each row is `mm:ss · label · "quote"`. Clicking opens the transcript if it is
hidden, loads the passage and highlights it with `<mark>` over `[start, end)`, then scrolls to it (the highlight is
applied only when the passage text equals the note's transcript). While the note is unsigned the label can be edited and
the mark removed (with a confirmation); a signed note has neither. A mark without a quote reads "sem fala registrada neste
momento" and is not clickable. After the retention purge the row shows the quote and "transcrição removida pela regra de
guarda", not clickable. The list refreshes when the note's status or `transcriptPurgedAt` changes, so quotes appear when
transcription finishes.

---

## 8. The panel "Contexto da sessão"

`components/live-session/SessionContextPanel.tsx`, first in the side column of Sessão ao vivo for a patient (with or
without the room; hidden for an archived patient). Collapsible, the state remembered in `localStorage`
(`anamnys.liveSession.contextPanel`, guarded by try/catch); its queries are disabled while collapsed. Read-only, no new
server endpoint:

- **Pontos para retomar:** the open follow-ups from the plan adherence data (same query key as `PlanCard` and
  `NoteFollowUps`), each with "Ver trecho" when it has a note and excerpt.
- **Plano terapêutico:** the objectives of the open plan with the F-14 line (`objectiveLine`, moved from `PlanCard` to
  `planModel.ts`).
- **Nota anterior:** a link to the most recent signed note, found with the existing notes search (`status: signed`,
  `patientId`, page size 1), which orders by creation date.

Every link opens in a new tab, so the call is never left. The empty states reuse the existing copy; the panel sits outside
the sticky room column.

---

## 9. Retention, discard, logs and audit

- **Retention (F-28, chapter 47).** The transcript purge keeps the marks and their quotes; offsets become meaningless and
  the UI shows only the quote. The passage endpoint answers `purged`.
- **Discard (F-06).** Deleting a note cascades its marks. The patient discard (`DiscardService`) also deletes the
  patient's `transcript` references (their `SourceId` is a note id, with no foreign key) and the `SessionMarks`, both
  counted in the disposal term (`excerptRefs`, `sessionMarks`). The unsigned intake draft delete removes `note` and
  `transcript` references.
- **Logs.** Only ids, `AtMs` and codes: `Session mark {MarkId} at {AtMs} ms on recording {RecordingId}`, the refusal code,
  the relabel code, and `Resolved {Resolved} of {Total} session marks for note {NoteId}`. Never labels, quotes or
  transcript text. The client logs nothing.
- **Audit.** `session_mark_created` (at finalize), `session_mark_relabelled`, `session_mark_removed`: note id and mark id,
  never the label.

---

## 10. Testing

Server (run with Aspire stopped): `MarkResolverTests` (15, pure: offset mapping, window clamp, silence, word trim, the
200-character cut, a replacement inside the window); `WhisperTranscriberTests`, `PseudonymizerTests` (positions only),
`NoteTranscriptionTests` and `PseudonymizationStepTests` (resolution, re-run, failures, retry resolves with the held
segments; a name appears nowhere in the database); `SessionMarkHubTests` (pause excluded, limit, label rules, foreign,
dictation, after finalize, relabel, marks and audit persisted at finalize); `SessionMarkEndpointsTests` (scoping, 401,
signed 409, audit without labels); `MarkHttpMappingTests` (status mapping, JSON shapes, `no-store`, without a database);
`TranscriptPassageTests`; `DiscardServiceTests`; `SessionMarksMigrationTests` and the chains. Tests that need the
`SessionMarks` table use a scratch database built from the bootstrap script, because the shared Aspire database does not
carry the migration; the HTTP wiring of the handlers is therefore checked through the pure mapping functions, with only
the 401 over HTTP, plus a manual `.http` run after the migration is applied.

Front: `formatMarkTime` (Vitest in `packages/shared`, 63 tests in the package), `npm run build` and `npm run lint` in
`apps/provider`. **Manual (pending):** record with pauses, mark three moments (one in silence), check times and quotes on
the note; the highlight; the room call with the panel open; the checklists in the Task 4 and 5 reports.

---

## 11. Deployment

**Apply `design/migrations/2026-11-27-session-marks.sql` to every persistent environment, the dev database included,
before the new server starts.** Without the `SessionMarks` table:

- every patient discard fails (`DiscardService` always deletes from `SessionMarks`);
- `GET /api/phi/notes/{id}/marks` returns 500, so each note page shows "Não foi possível carregar os momentos marcados";
- every transcription logs a mark-resolution error (caught, the transcript is unaffected);
- finalizing a recording with marks fails and the audio is lost.

Apply it before the new server starts and before any manual test. The migration is not applied to the dev database yet.
The Confluence page is updated separately.

---

## 12. Where things are, and gaps

| Piece | Path |
|---|---|
| Migration | `design/migrations/2026-11-27-session-marks.sql` |
| Server | `anamnys-aspire.Server/LiveSession/` (`SessionMarkRules`, `SessionMarkService`, `MarkEndpoints`, `MarkResolver`, `SessionMarkExcerpts`, `RecordingBuffers`, `LiveRecordings`, `TranscriptionHub`, `ITranscriber`, `WhisperTranscriber`, `NoteTranscription`), `Pseudonymization/` (`Pseudonymizer`, `PseudonymizationStep`, `PseudonymizationHolds`), `Excerpts/` (`ExcerptService`, `ExcerptEndpoints`), `Retention/DiscardService.cs`, `Data/Entities/SessionMark.cs` |
| Shared | `packages/shared/src/lib/markTime.ts`, `api/sessionMarks.ts`, `api/excerpts.ts`, `lib/i18n/locales/pt.json` (`liveSession.marks.*`, `liveSession.context.*`, `notes.marks.*`) |
| Provider app | `components/live-session/` (`useMarkMoment`, `MarkMoment`, `SessionContextPanel`, `RecordingCard`, `room/`), `components/notes/NoteMarks.tsx`, `routes/_app/notes/$noteId.tsx`, `hooks/useLiveRecorder.ts`, `lib/signalr.ts` |
| Tests | `anamnys-aspire.Tests/LiveSession/`, `Excerpts/TranscriptPassageTests.cs`, `Data/SessionMarksMigrationTests.cs` |

Limits and known gaps (full list in `design/gaps/2026-10-03-patient-flows-gaps.md`, section "Sala instrumentada"):

- The instrument on the patient's screen was dropped; structuring during the session is deferred until a GPU; mark to
  follow-up is not built; no marks in dictation; no offline queue of marks.
- `AtMs` is the audio buffered on the server, so it can lag the provider's real moment by the client's unsent chunk
  backlog (512 ms chunks plus network); after a reconnect with a replayed backlog the lag could exceed the +5 s quote
  window and the quote would miss the moment.
- A failure after the transcript is saved leaves the marks without a quote ("sem fala registrada neste momento") and with
  no retry; the broad catch also hides a missing migration as a logged error.
- "Nota anterior" is the latest by creation date, not by signing or session date.
- A failed finalize loses the pending marks along with the audio; marks are not available through the API until finalize.
- Smaller UI points: M also marks while a dialog is open, the marks list is
  fetched twice, a failed mark shows a toast and an inline alert.
- Not exercised in a browser; the migration is not applied to the dev database.
