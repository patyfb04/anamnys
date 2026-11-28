# Chapter 47: Transcript as Source (F-28)

How the session transcript is kept as a SOURCE with its own retention period after signing, while the signed note stays
the only OFFICIAL RECORD that is exported, shared or put in a dossier; the daily purge job, the transition for existing
data, the migration (which also drops the unused `Transcripts` table), and the tests that prove the transcript never
leaves. Last checked against the code on 2026-11-20 (branch `feature/transcript-source`, not yet merged into `develop`,
nothing committed). Design: `design/specs/2026-11-19-transcript-source-design.md`. Depends on chapter 46 (the transcript
is already pseudonymised), chapter 45 (it comes from the transient-audio pipeline) and chapter 30 (discard).

What a future change has to respect: the signed note is the official record and the transcript is only the source, so no
export, dossier, share or search result may carry transcript content (section 8: a new output path must be added to the
proof); the purge never touches sections, seals or unsigned notes (section 4); the setting is read and written with SQL
and is deliberately **not** mapped on the `Provider` entity (section 6); `PUT` requires `days` (section 3); `null` means
"igual ao prontuário" and never purges (section 3); the migration is applied before the new server starts, and the drop
of `Transcripts` stops with an error if the table holds rows (section 6); audit values carry ids and period codes, never
text (section 9); lengthening the period never restores purged text (section 3).

---

## 1. Purpose and scope

F-28, the fourth and last delivery of group G. Done when (backlog): it is demonstrable that export and sharing operations
cannot include transcript content; the transcript persists as SOURCE with its own retention period; the signed note is
the OFFICIAL RECORD.

Decisions agreed with the user (2026-11-19), which also settle **D-02** (transcript retention):

| Topic | Decision |
|---|---|
| Retention (D-02) | The transcript (`Notes.RawTranscript`) of a signed note is deleted after a provider-configurable period after signing: "apagar ao assinar" (0), 30 days, **90 days (default)**, 1 year, or "igual ao prontuário" (never deleted by this rule; follows the record's own retention and discard). Unsigned notes are never affected. |
| Existing data | A transition: the rule only starts deleting 30 days after the migration (per provider); Settings shows how many signed notes will lose their transcript, and when. |
| Proof | Tests that a unique marker stored in a transcript never appears in the note PDF, the dossier ZIP, the account export ZIP, a shared document or record search results, plus a reflection test over the output types. |
| Legacy table | The unused `Transcripts` table is dropped. |

Out of scope (section 12): a per-note override of the retention, restoring a purged transcript, audio retention (the audio
is already destroyed, chapter 45).

---

## 2. The source and the official record

- **Source:** `Notes.RawTranscript` (a Sessão ao vivo transcript or the text of "Nota com IA", pseudonymised by chapter
  46). It exists to let the provider check the draft against what was said. No output reads it (nothing exports, shares
  or searches it); only the note page and the server's internal pipeline do: structuring (`NoteStructuringJob`),
  restructure (`NoteRestructure`), theme proposals on drafts (`ThemeProposals`, as a fallback when a draft has no
  sections) and the pseudonymisation backfill (`BackfillWorker`).
- **Official record:** the signed note, i.e. its `NoteSections` sealed by the integrity chain (chapter 38). Note PDFs, the
  dossier, the account export, shared documents and record search are built from the signed sections only.
- The sealed hash of a note (`IntegrityCanonical.ForNote`: id, patient, format, sections, CRP and `SignedAt`) never covers
  the transcript, so purging it does not break the chain; the purge tests verify the chain afterwards.
- An empty string is **no transcript**: `TranscriptRetention.HasTranscript` (non-empty text) is the one definition used by
  the purge, the pending count and the note view.

---

## 3. The retention setting (D-02)

`Providers.TranscriptRetentionDays`: `0`, `30`, `90` (default), `365`, or `null` = "igual ao prontuário". A check
constraint (`Providers_TranscriptRetentionDays_ck`) accepts only these values.

Endpoint (`Retention/TranscriptRetentionEndpoints.cs`):

- `GET /api/phi/providers/me/transcript-retention` returns `{ days, purgeStartsAt, pendingCount, nextPurgeAt }`.
  `nextPurgeAt` is the first daily run at or after `max(now, purgeStartsAt)` (null when `days` is null); `pendingCount`
  is the number of signed notes with a transcript whose `SignedAt <= nextPurgeAt - days`, i.e. the notes that lose their
  transcript at the first run.
- `PUT` with `{ "days": 0|30|90|365|null }` saves the setting and returns the new state. **`days` is required**: a missing
  field, a JSON `null` body or a body that is not JSON is a 400 ValidationProblem `{ days }` (`TranscriptRetentionRequest`
  with `[JsonRequired]`, read by `ReadAsync` after the session check); an explicit `{"days": null}` is accepted and means
  "igual ao prontuário". Any other value is a 400.
- Both answer 401 first (before the body is read), `Cache-Control: no-store`, and take the provider from the session only.
- Changing the setting applies to all notes from the next run. **Lengthening it never restores text that was already
  purged** (the UI says so). Shortening it purges at the next run what is then due.

---

## 4. The purge job

- `TranscriptRetention.PurgeDueAsync(db, now, ct, providerId?, batchSize)` (default batch 500). For each provider whose
  `TranscriptPurgeStartsAt <= now` and `TranscriptRetentionDays` is not null: the signed notes (`SignedAt is not null`)
  with `SignedAt <= now - days`, a non-empty `RawTranscript`, get `RawTranscript = null` and `TranscriptPurgedAt = now`.
  The cutoff is computed in C# so the partial index `Notes_Provider_SignedAt_transcript_idx` serves it as a range.
- **Batches:** each batch is one SQL statement: select the due notes `FOR UPDATE SKIP LOCKED`, update them, and insert one
  `transcript_purged` audit entry per note. Idempotent; never touches sections, seals, status or unsigned notes; a note
  that is locked is skipped and taken by the next run.
- **Setting 0 ("apagar ao assinar").** The signing path (`NoteEditing.SignAsync`) calls `PurgeOnSigningAsync` inside the
  signing transaction, after the seal: when the setting is 0 and the transition has passed, the transcript goes at once
  (audit actor = the provider). Before the transition has passed, the daily job takes it after the transition. The daily
  job is the backstop.
- **The job:** `TranscriptPurgeJob` (a `BackgroundService`) waits with `Task.Delay(delay, TimeProvider)` until the next
  **03:00 America/Sao_Paulo** (`TranscriptRetention.NextRunAt`, via `AvailabilityTime`) and then runs `RunOnceAsync`.
  Registered in `Program.cs` inside the `Notifications:WorkerEnabled` block with the other daily jobs. A failure is logged
  with counts, or the exception type only, and retried the next day.
- **Marks and quotes survive (F-42, chapter 49).** The purge clears only `RawTranscript`: the session marks of the note
  (`SessionMarks`: time, label) and their transcript `ExcerptRefs` (the quote) stay. The offsets then mean nothing; the
  passage endpoint answers `purged: true` with the stored quote and the note page shows only the quote with
  "transcrição removida pela regra de guarda". A patient discard deletes the marks and their references (section 10).
- **`null` never purges.** A provider with "igual ao prontuário" keeps the transcript for as long as the note exists; it
  is removed by the discard (section 10).

---

## 5. Transition for existing data

`Providers.TranscriptPurgeStartsAt` (timestamptz, not null, default `now()`): the migration sets it to `now() + 30 days`
for the providers that exist when it runs (only where it was still null, so a re-run does not move it); a provider
created later gets its creation time, so there is no transition for it. Nothing is purged for a provider before that
date, whatever the setting. Settings shows the notice while `purgeStartsAt` is in the future, with `pendingCount` and
`nextPurgeAt` (the date of the first run that deletes).

---

## 6. Data and migration

Migration `design/migrations/2026-11-19-transcript-source.sql` (idempotent, mirrored at the end of `anamnys-db-script.sql`,
appended to the migration-test chains after `2026-11-17-pseudonymization.sql`). **It must be applied to every persistent
environment before the new server starts.** Without it every read or write of `Notes` through EF fails (`42703: column
"TranscriptPurgedAt" of relation "Notes" does not exist`). It is **not yet applied to the dev database**: until then the
dev-database suites that load a full `Note` (`LiveSession.NoteTranscriptionTests`, `TranscriptionWorkerTests`,
`TranscriptionHubTests` and the like) fail; stop Aspire before running the suite.

- `Providers.TranscriptRetentionDays` and `Providers.TranscriptPurgeStartsAt` (sections 3 and 5). The F-06 retention
  settings live on `Providers` (`UnsignedNoteDays`) and `RetentionRules`; the new setting sits beside `UnsignedNoteDays`.
  **They are read and written with SQL and are not mapped on the `Provider` entity**, so a `Provider` load does not depend
  on them and `DossierData` (which carries the entity) cannot leak anything; the reflection test (section 8) stays clean.
- `Notes.TranscriptPurgedAt` timestamptz null, mapped on `Note`, with check `Notes_TranscriptPurged_ck`: it may be set
  only on a signed note whose `RawTranscript` is null.
- **Guarded drop of `Transcripts`:** the table was never written. If it holds rows the migration raises an exception and
  the whole file rolls back: data is never deleted silently. The bootstrap script no longer creates it (nor its two
  foreign keys).
- `AuditEntries_subject_ck` list gains `transcript_retention_changed`; `transcript_purged` always has a `NoteId`, so it
  is not in the list.
- Chains: the new file follows `2026-11-17-pseudonymization.sql` in every migration-test chain.

---

## 7. Note view and UI

Server: the note view (`NoteDetail`) gains `transcriptPurgedAt` and `transcriptKeptUntil`. `transcriptKeptUntil` is set
for a signed note that still has a transcript: `NextRunAt(max(SignedAt + days, PurgeStartsAt))`, **the date of the daily
run that actually deletes it**; it is null when the period is "igual ao prontuário", or the note is unsigned or has no
transcript. `.http` has examples of the endpoints and fields.

UI (spec section 4; built in parallel, copy under `transcriptRetention.*` in
`packages/shared/src/lib/i18n/locales/pt.json`, where the exact strings live):

- **Settings → Prontuário:** the select "Guardar a transcrição de uma nota assinada" with the five options, the explanatory
  text (the signed note is the official record; the transcript is the source and is never exported or shared; lengthening
  does not restore deleted text; this hint is outside the `<label>` and linked with `aria-describedby`), and the
  transition notice only while `purgeStartsAt` is in the future, `days` is not null and `pendingCount > 0`, dated with
  `nextPurgeAt`. The PUT always sends `days`.
- **Note page:** "Transcrição apagada em {data}, conforme o prazo de guarda" when `transcriptPurgedAt` is set;
  "Transcrição guardada até {data}" when `transcriptKeptUntil` is set. For a "Nota com IA" (`inputMode` Text) the
  wording is "Texto original apagado em …" / "Texto original guardado até …" (`purgedOnText`, `keptUntilText`).
  `transcriptKeptUntil` is never earlier than the next run (the server clamps with now).

---

## 8. The proof that the transcript never leaves

`anamnys-aspire.Tests/Exports/TranscriptNeverLeavesTests.cs`. A unique marker is stored in the `RawTranscript` of a signed
note that also has section text (the positive control). The marker must be absent from:

- **Note PDF:** the PDF stored by the real `NoteExport`. PDFs are compressed (QuestPDF), so a raw-byte search proves
  nothing; every PDF is checked by its **text extracted with PdfPig** (spaces stripped, as `DossierFlowTests` does), with
  a positive control that the section word is present.
- **Dossier ZIP:** all entries; some PDF entry contains the section word, no entry contains the marker.
- **Account export ZIP:** the JSON entries contain the section word, some PDF contains it, no entry contains the marker.
- **Shared document:** `PublicShareService.OpenAsync` PDF text, with the document linked to the marked note
  (`ClinicalDocuments.NoteId`); the positive control is the patient's name.
- **Record search results:** the marker that exists only in the transcript finds 0 results, the section word finds the
  note. `RecordSearchQuery` never read `RawTranscript`: the text search runs over `NoteSections.Content` of signed notes
  only, and theme passages come from `ExcerptRefs` with `SourceType = 'note'`.

**Reflection test:** it walks the types that build outputs (`NotePdfModel`, the `Dossier*` data and models, `AccountData`,
`ExportNote`, `PatientExport` and the JSON types, `DocumentPdfModel`, `DocumentWatermark`, `PublicOpenResult`, every record
in `Anamnys.Server.Sharing`, `RecordSearchRequest`/`Result`/`Passage`), recursively through the server types they reach,
and asserts that no property name contains "Transcript". A control walk over `Note` shows the test would catch
`RawTranscript`. **A new export, share or search path must be added to this test**; otherwise the proof does not cover it.

---

## 9. Audit

| Action | Value | Written |
|---|---|---|
| `transcript_purged` | the period code (`NewValue`, e.g. `90`; field `transcript_retention`), `NoteId` set; no text | one per note, by the purge (job actor null; the signing path uses the provider as actor) |
| `transcript_retention_changed` | old and new code (`0`, `30`, `90`, `365`, `record` for "igual ao prontuário"); no text | when the setting is saved with a different value (a save that changes nothing is not audited) |

---

## 10. Discard

`DiscardService` referenced the dropped table in two places: the `ExcerptRefs` subquery lost its `Transcripts` branch
(the `Sessions` branch stays), and the `transcripts` count now clears `Notes.RawTranscript` of the patient's notes, which
are then deleted with the notes. The disposal term (`DisposalTermPdf`) keeps its "Transcrições" line, which now means the
**notes that still held a transcript** at the discard; older terms keep the count they were made with (chapter 30).

---

## 11. Testing

Server (scratch databases, Aspire stopped):

- `Retention/TranscriptRetentionTests.cs`: due purged; not due kept; transition respected; 0 purges at signing after the
  transition (and not before); 90 keeps it; `null` never purges; unsigned untouched; empty transcript not stamped or
  audited; sections unchanged and the integrity chain verifies; scoping per provider and per period; batches (five notes
  in batches of 2); audit ids only; idempotent; note view fields; settings get/save, pending count, `nextPurgeAt`, audit;
  validation theory and the `days`-required theory (seven bodies); `NextRunAt` theory; the job fires at the fixed hour
  with `FakeTimeProvider` and a failure is returned; 401 on GET and PUT.
- `Exports/TranscriptNeverLeavesTests.cs`: section 8.
- `Data/TranscriptSourceMigrationTests.cs`: chain plus a second run equals the bootstrap shape; `Transcripts` dropped; an
  existing provider gets 90 days and now plus 30 days; the guarded drop (a row means error and nothing changes);
  constraints and defaults. `DiscardServiceTests` seed adapted; all migration chains include the new file.
- Results: `-class "*TranscriptRetention*" -class "*TranscriptNeverLeaves*" -class "*TranscriptSourceMigration*"` 39/39
  after the review fixes; `*MigrationTests`, `*Discard*` and `*Integrity*` 259/259. Before the migration is applied to the
  dev database, 11 dev-database tests that load a full `Note` fail with `42703` (section 6).
- UI: built in parallel, `npm run build` and `npm run lint`; not exercised in a browser.

---

## 12. Where things are, and gaps

| Piece | Path |
|---|---|
| Migration | `design/migrations/2026-11-19-transcript-source.sql` |
| Server code | `anamnys-aspire.Server/Retention/` (`TranscriptRetention`, `TranscriptPurgeJob`, `TranscriptRetentionEndpoints`, `DiscardService`, `DisposalTermPdf`), `Notes/` (`NoteEditing`, `NoteQueries`), `Data/Entities/Note.cs`, `Program.cs` |
| Provider UI | Settings → Prontuário and the note page (`apps/provider/src`); copy in `packages/shared/src/lib/i18n/locales/pt.json` under `transcriptRetention.*` |
| Tests | `anamnys-aspire.Tests/Retention/TranscriptRetentionTests.cs`, `Exports/TranscriptNeverLeavesTests.cs`, `Data/TranscriptSourceMigrationTests.cs` |

Deployment: apply the migration to every persistent environment before the new server starts (it stops if `Transcripts`
holds rows). The Confluence page is updated separately (spec section 7); Group G is complete once this branch is merged.

Limits and known gaps (full list in `design/gaps/2026-10-03-patient-flows-gaps.md`, section "Transcrição como fonte"):

- No per-note override of the retention; a purged transcript cannot be restored; audio retention is out of scope.
- The purge granularity is the daily 03:00 run: "guardada até" is the day of that run.
- The PDF proof relies on extracted text and on the DTO reflection test; a new output path must be added by hand.
- Not exercised in a browser; the migration is not yet applied to the dev database.
