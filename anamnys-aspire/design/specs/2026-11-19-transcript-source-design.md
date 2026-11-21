# Transcript as Source (G4: F-28)

**Date:** 2026-11-19
**Status:** Approved for implementation
**Scope:** Backlog F-28, the last delivery of Group G. Decides D-02 (transcript retention).

Done when (backlog): it is demonstrable that export and sharing operations cannot include transcript content; the
transcript persists as SOURCE with its own retention period; the signed note is the OFFICIAL RECORD — the only thing
exported, shared or put in a dossier.

## 1. Decisions (agreed with the user, 2026-11-19)

| Topic | Decision |
|---|---|
| Retention (D-02) | The transcript (`Notes.RawTranscript`) of a signed note is deleted after a provider-configurable period after signing: "apagar ao assinar" (0), 30 days, **90 days (default)**, 1 year, or "igual ao prontuário" (never deleted by this rule; follows the record's own retention/discard). Unsigned notes are never affected. |
| Existing data | Transition: the rule only starts deleting 30 days after the deploy (per provider, from when the setting row is created by the migration); Settings shows "As transcrições de N notas assinadas serão apagadas em {data}" until then. |
| Proof | Tests that a unique marker stored in a transcript never appears in the note PDF, the dossier ZIP, the account export ZIP, a shared document, or record search results; and an architecture test that the types used to build exports/dossiers/shares/search results have no transcript field. |
| Legacy table | The unused `Transcripts` table is dropped. |

## 2. Data

Migration `design/migrations/2026-11-19-transcript-source.sql` (idempotent, mirrored in `anamnys-db-script.sql`,
migration-test chains after `2026-11-17-pseudonymization.sql`):
- Provider setting for transcript retention: add to the existing provider retention settings table (find where the F-06
  retention setting lives) `TranscriptRetentionDays` int null (null = "igual ao prontuário"; check in (0, 30, 90, 365)
  or null) default 90, and `TranscriptPurgeStartsAt` timestamptz (set to `now() + interval '30 days'` for existing
  providers by the migration; for providers created later, their creation time — no transition needed).
- `Notes.TranscriptPurgedAt` timestamptz null.
- Drop table `Transcripts` (guard: only if it holds no rows; otherwise stop with an error, never delete data silently).
- Audit action `transcript_purged` (ids only) and `transcript_retention_changed` (old/new code, no text).

## 3. Rules

- `TranscriptRetention.PurgeDueAsync(db, now, ct)`: for each provider whose `TranscriptPurgeStartsAt <= now` and
  `TranscriptRetentionDays` is not null, set `RawTranscript = null`, `TranscriptPurgedAt = now` on their signed notes
  (`SignedAt is not null`) with `SignedAt + days <= now` and `RawTranscript is not null`, in batches, audited per note
  (ids only). Never touches sections, seals or unsigned notes. Idempotent.
- "Apagar ao assinar" (0): the same rule purges at the next run after signing (the daily job), and the signing path
  also purges immediately when the setting is 0 and the transition has passed.
- A hosted daily job (pattern of the existing scheduled jobs, e.g. retention/backup monitors) runs `PurgeDueAsync`;
  failures are logged (counts and exception type) and retried the next day.
- Changing the setting applies to all notes from the next run; lengthening it never restores purged text (copy says so).
- Note view gains `transcriptPurgedAt` and `transcriptKeptUntil` (signed notes with a transcript: `SignedAt + days`,
  or the transition date if later; null when "igual ao prontuário" or unsigned).
- Settings endpoint: `GET/PUT /api/phi/providers/me/transcript-retention` → `{ days: 0|30|90|365|null, purgeStartsAt,
  pendingCount, nextPurgeAt }` (pendingCount = signed notes whose transcript will be deleted at the first run after the
  transition, for the notice).

## 4. UI

- Settings → Prontuário: "Guardar a transcrição após a assinatura" select with the five options, explanatory text (the
  signed note is the official record; the transcript is the source, never exported or shared; lengthening does not
  restore deleted text), and the transition notice while `purgeStartsAt` is in the future.
- Note page: "Transcrição apagada em {data}, conforme o prazo de guarda" when purged; "Transcrição guardada até {data}"
  when `transcriptKeptUntil` is set.
- Copy in `pt.json` under `transcriptRetention.*`.

## 5. Testing

- Purge: due purged; not due kept; transition respected; 0 purges at signing after the transition; null never purges;
  unsigned untouched; sections and integrity chain still verify; scoping per provider; audit; idempotent.
- Proof: marker in `RawTranscript` absent from note PDF, dossier ZIP, account export ZIP, shared document, record
  search results; architecture test over the export/dossier/share/search DTOs (reflection: no property whose name
  contains "Transcript").
- Settings endpoint validation, 401, scoping; migration (incl. the guarded drop) and chains. Front: build and lint.

## 6. Out of scope / gaps

Per-note override of the retention; restoring a purged transcript; retention of audio (already destroyed, chapter 45).

## 7. Documentation

Chapter `documentation/47-transcript-source.md`; chapter 30 (retention panel) cross-reference; index; status (F-28;
D-02 decided); gaps; Confluence (F-28; Group G complete).
