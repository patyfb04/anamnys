-- F-28: transcript as source (design/specs/2026-11-19-transcript-source-design.md, section 2).
-- The signed note is the official record; its transcript (Notes.RawTranscript) is the source and is deleted after a
-- provider-configurable period after signing. Providers gain TranscriptRetentionDays (0 = "apagar ao assinar", 30, 90
-- (default), 365, or null = "igual ao prontuário": never deleted by this rule) and TranscriptPurgeStartsAt (the
-- transition: 30 days after this migration for the providers that exist now; the creation time for later ones). Notes
-- gain TranscriptPurgedAt, only ever set on a signed note whose transcript is gone. The unused Transcripts table is
-- dropped, but only when it holds no rows: otherwise the migration stops with an error (data is never deleted
-- silently). Adds the audit action transcript_retention_changed (a provider setting: no note); transcript_purged is
-- written per note. Idempotent; all or nothing.
BEGIN;

ALTER TABLE "Providers" ADD COLUMN IF NOT EXISTS "TranscriptRetentionDays" integer DEFAULT 90;
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'Providers_TranscriptRetentionDays_ck') THEN
    ALTER TABLE "Providers" ADD CONSTRAINT "Providers_TranscriptRetentionDays_ck"
      CHECK ((("TranscriptRetentionDays" IS NULL) OR ("TranscriptRetentionDays" = ANY (ARRAY[0, 30, 90, 365]))));
  END IF;
END $$;

-- Existing providers: the rule starts deleting 30 days from now. A re-run finds no null and changes nothing.
ALTER TABLE "Providers" ADD COLUMN IF NOT EXISTS "TranscriptPurgeStartsAt" timestamp with time zone;
UPDATE "Providers" SET "TranscriptPurgeStartsAt" = now() + interval '30 days' WHERE "TranscriptPurgeStartsAt" IS NULL;
ALTER TABLE "Providers" ALTER COLUMN "TranscriptPurgeStartsAt" SET DEFAULT now();
ALTER TABLE "Providers" ALTER COLUMN "TranscriptPurgeStartsAt" SET NOT NULL;

ALTER TABLE "Notes" ADD COLUMN IF NOT EXISTS "TranscriptPurgedAt" timestamp with time zone;
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'Notes_TranscriptPurged_ck') THEN
    ALTER TABLE "Notes" ADD CONSTRAINT "Notes_TranscriptPurged_ck"
      CHECK ((("TranscriptPurgedAt" IS NULL) OR (("RawTranscript" IS NULL) AND ("SignedAt" IS NOT NULL))));
  END IF;
END $$;
-- The purge looks for signed notes that still hold a transcript, per provider.
CREATE INDEX IF NOT EXISTS "Notes_Provider_SignedAt_transcript_idx" ON "Notes" ("ProviderId", "SignedAt")
  WHERE "RawTranscript" IS NOT NULL AND "SignedAt" IS NOT NULL;

-- The legacy Transcripts table was never written by the application. Dropped only when empty.
DO $$
DECLARE
  rows_left boolean;
BEGIN
  IF to_regclass('public."Transcripts"') IS NOT NULL THEN
    EXECUTE 'SELECT EXISTS (SELECT 1 FROM "Transcripts")' INTO rows_left;
    IF rows_left THEN
      RAISE EXCEPTION 'The "Transcripts" table holds rows; it is not dropped. Move or remove them by hand, then re-run this migration.';
    END IF;
    DROP TABLE "Transcripts";
  END IF;
END $$;

-- This file owns the full, current action list: a re-run keeps it as it is. The guard looks for the last action.
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint
                  WHERE conname = 'AuditEntries_subject_ck' AND pg_get_constraintdef(oid) LIKE '%transcript_retention_changed%') THEN
    ALTER TABLE "AuditEntries" DROP CONSTRAINT IF EXISTS "AuditEntries_subject_ck";
    ALTER TABLE "AuditEntries"
      ADD CONSTRAINT "AuditEntries_subject_ck" CHECK ((("NoteId" IS NOT NULL) OR ("DocumentId" IS NOT NULL) OR ("Action" = ANY (ARRAY['account_export_requested'::text, 'account_export_downloaded'::text, 'external_document_uploaded'::text, 'external_document_opened'::text, 'external_document_deleted'::text, 'external_document_blocked'::text, 'fact_confirmed'::text, 'fact_corrected'::text, 'fact_discarded'::text, 'facts_extracted'::text, 'facts_deleted'::text, 'medication_from_fact'::text, 'patient_discarded'::text, 'plan_reviewed'::text, 'follow_up_created'::text, 'follow_up_resolved'::text, 'follow_up_reopened'::text, 'quote_recorded'::text, 'quote_removed'::text, 'disclosure_authorized'::text, 'share_link_created'::text, 'share_link_revoked'::text, 'disclosure_term_opened'::text, 'integrity_report_downloaded'::text, 'integrity_check_failed'::text, 'dossier_requested'::text, 'dossier_downloaded'::text, 'dossier_receipt_downloaded'::text, 'availability_changed'::text, 'block_created'::text, 'block_deleted'::text, 'appointment_outside_availability'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'intake_started'::text, 'intake_signed'::text, 'intake_transfer_confirmed'::text, 'intake_transfer_ignored'::text, 'intake_template_adapted'::text, 'intake_discarded'::text, 'intake_answers_unlocked'::text, 'consent_sent'::text, 'consent_signed'::text, 'consent_revoked'::text, 'consent_expired'::text, 'consent_assent_recorded'::text, 'dictation_confirmed'::text, 'consent_document_downloaded'::text,
        'audio_destroyed'::text, 'recording_source_switched'::text,
        'transcript_pseudonymized'::text, 'pseudonymization_failed'::text, 'pseudonymization_backfill_started'::text,
        'transcript_retention_changed'::text]))));
  END IF;
END $$;

COMMIT;
