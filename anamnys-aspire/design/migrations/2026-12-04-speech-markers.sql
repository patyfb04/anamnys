-- F-47a: speech markers (design/specs/2026-12-04-speech-markers-design.md, section 5).
-- Idempotent; all or nothing. Run after 2026-12-03-denial-history.sql.
-- SpeechMarkers (existing, schema only and never written) becomes one numeric measure of a session recording: the provider, the
-- patient and the note (composite foreign keys, so a row never points at another provider's patient or note; deleting the note
-- removes its measures), the recording source and its place (in_person, or online for the three call sources: the baseline
-- groups by place), the attribution (channels, diarization reserved for F-47b, none), the kind, the value and the long-pause
-- threshold the measure used (so a later change of the setting never rewrites history). One row per note and kind. SessionId
-- and PatientBaseline are dropped: the baseline is computed on read. Providers gain SpeechPauseSeconds (default 8, 3..30).
-- Audit action speech_settings_changed (ids and the threshold only).
-- SpeechMarkers gets NOT NULL columns: if rows exist in the old shape the migration stops with an error.
BEGIN;

DO $$
BEGIN
  IF EXISTS (SELECT 1 FROM information_schema.columns
              WHERE table_schema = 'public' AND table_name = 'SpeechMarkers' AND column_name = 'SessionId')
     AND EXISTS (SELECT 1 FROM "SpeechMarkers") THEN
    RAISE EXCEPTION 'SpeechMarkers has rows that cannot be given a provider, patient and note; clear them first';
  END IF;
END $$;

ALTER TABLE "SpeechMarkers" DROP CONSTRAINT IF EXISTS "SpeechMarkers_SessionId_fkey";
DROP INDEX IF EXISTS "SpeechMarkers_SessionId_idx";
ALTER TABLE "SpeechMarkers" DROP COLUMN IF EXISTS "SessionId";
ALTER TABLE "SpeechMarkers" DROP COLUMN IF EXISTS "PatientBaseline";
ALTER TABLE "SpeechMarkers" ADD COLUMN IF NOT EXISTS "ProviderId" uuid NOT NULL;
ALTER TABLE "SpeechMarkers" ADD COLUMN IF NOT EXISTS "PatientId" uuid NOT NULL;
ALTER TABLE "SpeechMarkers" ADD COLUMN IF NOT EXISTS "NoteId" uuid NOT NULL;
ALTER TABLE "SpeechMarkers" ADD COLUMN IF NOT EXISTS "RecordingSource" text NOT NULL;
ALTER TABLE "SpeechMarkers" ADD COLUMN IF NOT EXISTS "Place" text NOT NULL;
ALTER TABLE "SpeechMarkers" ADD COLUMN IF NOT EXISTS "Attribution" text NOT NULL;
ALTER TABLE "SpeechMarkers" ADD COLUMN IF NOT EXISTS "PauseThresholdSeconds" integer NOT NULL;
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'SpeechMarkers_ProviderId_fkey') THEN
    ALTER TABLE "SpeechMarkers" ADD CONSTRAINT "SpeechMarkers_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'SpeechMarkers_Patient_fk') THEN
    ALTER TABLE "SpeechMarkers" ADD CONSTRAINT "SpeechMarkers_Patient_fk" FOREIGN KEY ("PatientId", "ProviderId") REFERENCES "Patients"("Id", "ProviderId") ON DELETE CASCADE;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'SpeechMarkers_Note_fk') THEN
    ALTER TABLE "SpeechMarkers" ADD CONSTRAINT "SpeechMarkers_Note_fk" FOREIGN KEY ("NoteId", "ProviderId") REFERENCES "Notes"("Id", "ProviderId") ON DELETE CASCADE;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'SpeechMarkers_NoteId_Kind_key') THEN
    ALTER TABLE "SpeechMarkers" ADD CONSTRAINT "SpeechMarkers_NoteId_Kind_key" UNIQUE ("NoteId", "Kind");
  END IF;
END $$;
ALTER TABLE "SpeechMarkers" DROP CONSTRAINT IF EXISTS "SpeechMarkers_RecordingSource_ck";
ALTER TABLE "SpeechMarkers" ADD CONSTRAINT "SpeechMarkers_RecordingSource_ck" CHECK (("RecordingSource" = ANY (ARRAY['in_person'::text, 'online_capture'::text, 'online_speaker'::text, 'room'::text])));
ALTER TABLE "SpeechMarkers" DROP CONSTRAINT IF EXISTS "SpeechMarkers_Place_ck";
ALTER TABLE "SpeechMarkers" ADD CONSTRAINT "SpeechMarkers_Place_ck" CHECK ((("Place" = 'in_person') AND ("RecordingSource" = 'in_person'))
	OR (("Place" = 'online') AND ("RecordingSource" <> 'in_person')));
ALTER TABLE "SpeechMarkers" DROP CONSTRAINT IF EXISTS "SpeechMarkers_Attribution_ck";
ALTER TABLE "SpeechMarkers" ADD CONSTRAINT "SpeechMarkers_Attribution_ck" CHECK (("Attribution" = ANY (ARRAY['channels'::text, 'diarization'::text, 'none'::text])));
ALTER TABLE "SpeechMarkers" DROP CONSTRAINT IF EXISTS "SpeechMarkers_Kind_ck";
ALTER TABLE "SpeechMarkers" ADD CONSTRAINT "SpeechMarkers_Kind_ck" CHECK (("Kind" = ANY (ARRAY['patient_speech_share'::text, 'long_pause_count'::text, 'long_pause_seconds'::text, 'speech_rate_wpm'::text, 'speech_rate_variation'::text])));
ALTER TABLE "SpeechMarkers" DROP CONSTRAINT IF EXISTS "SpeechMarkers_Value_ck";
ALTER TABLE "SpeechMarkers" ADD CONSTRAINT "SpeechMarkers_Value_ck" CHECK (("Value" >= 0) AND (("Kind" <> 'patient_speech_share') OR ("Value" <= 1)));
ALTER TABLE "SpeechMarkers" DROP CONSTRAINT IF EXISTS "SpeechMarkers_PauseThresholdSeconds_ck";
ALTER TABLE "SpeechMarkers" ADD CONSTRAINT "SpeechMarkers_PauseThresholdSeconds_ck" CHECK (("PauseThresholdSeconds" BETWEEN 3 AND 30));
CREATE INDEX IF NOT EXISTS "SpeechMarkers_Baseline_idx" ON "SpeechMarkers" ("ProviderId", "PatientId", "Place", "Kind", "MeasuredAt");

ALTER TABLE "Providers" ADD COLUMN IF NOT EXISTS "SpeechPauseSeconds" integer DEFAULT 8 NOT NULL;
ALTER TABLE "Providers" DROP CONSTRAINT IF EXISTS "Providers_SpeechPauseSeconds_ck";
ALTER TABLE "Providers" ADD CONSTRAINT "Providers_SpeechPauseSeconds_ck" CHECK (("SpeechPauseSeconds" BETWEEN 3 AND 30));

-- Audit action speech_settings_changed (ids and the threshold only). The guard looks for the new action; the list is the full current one.
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint
                  WHERE conname = 'AuditEntries_subject_ck' AND pg_get_constraintdef(oid) LIKE '%speech_settings_changed%') THEN
    ALTER TABLE "AuditEntries" DROP CONSTRAINT IF EXISTS "AuditEntries_subject_ck";
    ALTER TABLE "AuditEntries" ADD CONSTRAINT "AuditEntries_subject_ck" CHECK ((("NoteId" IS NOT NULL) OR ("DocumentId" IS NOT NULL) OR ("Action" = ANY (ARRAY['account_export_requested'::text, 'account_export_downloaded'::text, 'external_document_uploaded'::text, 'external_document_opened'::text, 'external_document_deleted'::text, 'external_document_blocked'::text, 'fact_confirmed'::text, 'fact_corrected'::text, 'fact_discarded'::text, 'facts_extracted'::text, 'facts_deleted'::text, 'medication_from_fact'::text, 'patient_discarded'::text, 'plan_reviewed'::text, 'follow_up_created'::text, 'follow_up_resolved'::text, 'follow_up_reopened'::text, 'quote_recorded'::text, 'quote_removed'::text, 'disclosure_authorized'::text, 'share_link_created'::text, 'share_link_revoked'::text, 'disclosure_term_opened'::text, 'integrity_report_downloaded'::text, 'integrity_check_failed'::text, 'dossier_requested'::text, 'dossier_downloaded'::text, 'dossier_receipt_downloaded'::text, 'availability_changed'::text, 'block_created'::text, 'block_deleted'::text, 'appointment_outside_availability'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'intake_started'::text, 'intake_signed'::text, 'intake_transfer_confirmed'::text, 'intake_transfer_ignored'::text, 'intake_template_adapted'::text, 'intake_discarded'::text, 'intake_answers_unlocked'::text, 'consent_sent'::text, 'consent_signed'::text, 'consent_revoked'::text, 'consent_expired'::text, 'consent_assent_recorded'::text, 'dictation_confirmed'::text, 'consent_document_downloaded'::text,
        'audio_destroyed'::text, 'recording_source_switched'::text,
        'transcript_pseudonymized'::text, 'pseudonymization_failed'::text, 'pseudonymization_backfill_started'::text,
        'transcript_retention_changed'::text,
        'room_link_issued'::text, 'room_patient_joined'::text, 'room_patient_admitted'::text, 'room_ended'::text, 'room_settings_changed'::text,
        'session_mark_created'::text, 'session_mark_removed'::text, 'session_mark_relabelled'::text,
        'insurer_changed'::text, 'patient_plan_changed'::text, 'tiss_guide_changed'::text, 'tiss_batch_generated'::text, 'tiss_batch_downloaded'::text, 'tiss_batch_sent'::text, 'authorization_changed'::text, 'insurer_rules_changed'::text, 'guide_warning_dismissed'::text, 'guide_return_registered'::text, 'denial_appeal_changed'::text,
        'speech_settings_changed'::text]))));
  END IF;
END $$;

COMMIT;
