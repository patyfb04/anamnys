# Instrumented Session — Marked Moments and the In-Call Panel (H2-3: F-42)

**Date:** 2026-11-27
**Status:** Built 2026-11-28 (approved 2026-11-27); where the build differs, the text says "As built"
**Scope:** Third and last Group H2 delivery. Builds on H2-1/H2-2 (chapter 48), the live-session pipeline (chapters 45,
46, 47), excerpt references (F-03, chapter 25), follow-ups and the treatment plan (F-14, chapter 34).

## 1. Decisions (agreed with the user, 2026-11-27)

| Topic | Decision |
|---|---|
| Scope | "Marcar este momento" + the pre-session panel during the call. |
| Instrument on the patient's screen | **Dropped.** The session and its recording are what matter; showing items or collecting answers is "application" under the CFP rules and would break the F-01 rule (chapter 21: the product never renders items or collects answers). The score keeps being recorded through the existing F-01 flow. |
| Structuring during the session | **Deferred** (gap): Whisper and Qwen 7B run on the CPU after the recording; running structuring live would compete with the recording. Revisit with a GPU. |
| Where marking works | Every session recording in Sessão ao vivo (room, tab capture, speaker, in person), not only the own room. Not dictation. |
| Mark → follow-up | Not in this delivery (possible extra later). |

F-42 "pronto quando" is adapted accordingly: during a call the provider marks moments and, once the note is ready, each
marked moment opens the exact transcript passage with its time; the in-call panel shows open follow-ups and plan
objectives without leaving the call.

## 2. Marked moments — data

Migration `design/migrations/2026-11-27-session-marks.sql` (idempotent, one transaction, mirrored in
`anamnys-db-script.sql`, migration-test chains after `2026-11-21-own-room.sql`):

- `SessionMarks`: `Id uuid PK`, `ProviderId uuid NOT NULL` (FK Providers, cascade), `NoteId uuid NOT NULL` (FK Notes,
  cascade; composite provider check like other provider-scoped tables), `RecordingId uuid NOT NULL`, `AtMs integer NOT
  NULL CHECK (AtMs >= 0)`, `Label text NULL CHECK (char_length(Label) <= 80)`, `ExcerptRefId uuid NULL` (FK ExcerptRefs,
  set null), `CreatedAt timestamptz NOT NULL DEFAULT now()`. Index (`ProviderId`, `NoteId`). At most 50 marks per
  recording (application rule, `409 too_many_marks`).
- `ExcerptRefs` gains `SourceType = 'transcript'` (`SourceId` = note id, `SectionKey` null, `Kind = 'exact'`, offsets
  into `Notes.RawTranscript`, quote ≤ 200 characters). Existing checks keep `SectionKey` required only for `note`; add a
  check on the allowed `SourceType` values if one exists (`note`, `document`, `transcript`).
- Audit actions (`AuditEntries_subject_ck`): `session_mark_created`, `session_mark_removed`, `session_mark_relabelled`
  (note id + mark id only; never the label).

## 3. Marked moments — server

- **As built (differs from the text below):** the note does not exist while recording (it is created at finalize) and `SessionMarks.NoteId` is not null, so a mark is kept **pending in the recording buffer** (id generated at once, label in memory) and the rows plus their `session_mark_created` audit are written in the transaction that creates the note at finalize. The hub gained `RelabelMark(recordingId, markId, label)` for the 10-second label field (a `PATCH` is impossible before the note exists); `PATCH` and `DELETE` apply after finalize. A failed finalize, an expired buffer or the "note already exists" path discards the pending marks with the audio. The hold of a failed pseudonymisation keeps the Whisper segments (integers only) so the retry resolves the marks. The patient discard also deletes `transcript` references and the marks and counts them in the term.
- **Taking a mark.** `TranscriptionHub.Mark(Guid recordingId, string? label)` → `MarkAck { status, markId?, atMs? }`.
  Status `ok | not_found | not_recording | too_many_marks | invalid_label`. Only the recording's provider, only a session
  recording (not dictation), only while the recording is open (paused counts as open). `AtMs` = the duration of the
  audio the server has buffered for this recording at that moment (`RecordingBuffers`, PCM length → ms), so pauses are
  excluded and the time matches the audio Whisper sees. The label is trimmed; empty → null; > 80 → `invalid_label`.
- **Whisper timings.** `ITranscriber` returns the segments with their start/end (ms) alongside the text. The cleaned
  concatenation records, for each kept segment, its character range in the raw transcript.
- **Pseudonymisation mapping.** The pseudonymisation step must expose the replacements it made as positions only
  (start/end in the input, length of the token in the output; never the surface string), so a raw offset maps to an
  offset in the stored `RawTranscript`. Nothing with names is stored or logged (chapter 46 §2 still holds).
- **Resolving marks** (in the same transcription job, after `RawTranscript` is written and before structuring): for each
  mark, take the segments overlapping `[AtMs − 20 000, AtMs + 5 000]` (clamped to the audio), map their range to the
  stored text, trim to whole words, cut to 200 characters keeping the end nearest `AtMs`, and create an `ExcerptRef`
  (`transcript`, exact, quote + offsets, `DatedAt` = the note's session start rule of chapter 25 §2). No segment in the
  window (silence) → the mark keeps time and label, `ExcerptRefId` null ("sem fala registrada neste momento"). A failed
  transcription leaves the marks without references; a retried transcription resolves them again.
- **Provider endpoints** (`/api/phi`, provider-scoped, 404 for foreign ids, 401 first, `no-store`):
  - `GET /api/phi/notes/{noteId}/marks` → `[{ id, atMs, label, excerpt: { id, quote } | null }]` ordered by `AtMs`.
  - `PATCH /api/phi/notes/{noteId}/marks/{id}` `{ label }` and `DELETE …/{id}`: only while the note is not signed
    (`409 note_signed`); audited.
- **Passage.** The existing excerpt passage endpoint serves `transcript` references: returns the transcript text (or
  `purged` after F-28 retention removed it, with the stored quote still shown).
- **Retention (F-28).** Purging the transcript keeps the marks and their quotes; offsets become meaningless and the UI
  shows only the quote. Deleting a note cascades its marks.

## 4. Marked moments — provider UI

- **Recording panel** (Sessão ao vivo, session modes): button "Marcar este momento" (shortcut M while the page has
  focus and no input is focused) and an optional label field that appears for 10 s after a mark ("Anotação (opcional)",
  saved with `RelabelMark`, as built). A toast "Momento marcado em mm:ss". Disabled when not recording or at 50 marks. In the own room it
  sits next to the call controls too.
- **Note page:** new section "Momentos marcados" above the transcript: each row `mm:ss · label · "quote"`; clicking opens
  the transcript (if hidden) and highlights/scrolls to the passage, as excerpt chips do for notes; edit label / remove
  while unsigned. Without a quote: "sem fala registrada neste momento". After purge: quote only, "transcrição removida
  pela regra de guarda".
- Pure helpers (Vitest in `packages/shared`): `formatMarkTime(ms)`, and the server-side window/trim rule mirrored only
  in server tests (no duplication in TS).

## 5. In-call panel (pre-session)

- In Sessão ao vivo for a patient (room or not), a collapsible side panel "Contexto da sessão" (collapsed state
  remembered per provider in localStorage), read-only:
  - **Pontos para retomar** — open follow-ups of the patient (existing endpoint), each with "Ver trecho".
  - **Plano terapêutico** — objectives of the open plan with the F-14 line ("sem registro há N sessões …").
  - **Nota anterior** — link to the most recent signed note of the patient (opens in a new tab so the call is untouched).
- Reuses the existing endpoints and components (`PlanCard`, `NoteFollowUps` data hooks); no new server endpoint. As built: the last signed note comes from the existing notes search (`status: signed`, `patientId`, page size 1, ordered by creation date), and `objectiveLine` moved from `PlanCard` to `planModel.ts`.
- Empty states reuse the existing copy. Archived patient: panel hidden (Sessão ao vivo is not available anyway).

## 6. Errors and logs

As built, the button is enabled only in the `recording` state (not while paused), although the server accepts a mark while paused. Mark taken while the hub is reconnecting: the button shows "Não foi possível marcar — tente de novo" (no local queue;
the moment is gone). Logs carry ids, `AtMs` and codes only; never labels, quotes or transcript text.

## 7. Testing

- **Server:** `Mark` (owner only; dictation refused; not after finalize; pause excluded from `AtMs`; label rules; 50
  limit); resolution (window and trim on synthetic segments; mapping through pseudonymisation replacements, including a
  replacement inside the window; silence → no reference; retry re-resolves); endpoints (scoping, 401, 404, signed note
  409, audit rows without labels); passage for `transcript` incl. purged; migration and chains.
- **Front:** `formatMarkTime`; build and lint for provider.
- **Manual:** record with pauses, mark three moments (one in silence), check times and quotes on the note; room call
  with the panel open.

## 8. Out of scope / gaps

Instrument on the patient's screen (dropped, see §1); structuring during the session (needs a GPU); mark → follow-up;
marks in dictation; offline queue of marks.

## 9. Documentation

New chapter `documentation/49-marked-moments-and-session-panel.md`; chapters 25 (new source type), 46 (replacement
positions), 47 (marks survive purge), 48 (in-call panel); index; status (F-42; H2 section complete); gaps; Confluence.
