-- H2-3: marked moments (F-42; design/specs/2026-11-27-instrumented-room-design.md, section 2).
-- SessionMarks: a moment the provider marked during a session recording (AtMs = milliseconds of audio buffered when the mark
-- was taken, label up to 80 characters), tied to the note and its provider (composite foreign key, so a mark can never point
-- at another provider's note) and, once the transcript is resolved, to a transcript ExcerptRef (set null when that reference
-- is removed). Notes gain the unique (Id, ProviderId) key the foreign key needs. ExcerptRefs already accepts the source type
-- 'transcript' (ExcerptRefs_SourceType_ck) and its Exact check, so nothing changes there. Adds the audit actions
-- session_mark_created, session_mark_removed and session_mark_relabelled (ids and codes only, never the label).
-- Idempotent; all or nothing. Run after 2026-11-21-own-room.sql.
BEGIN;

DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'Notes_Id_ProviderId_key') THEN
    ALTER TABLE "Notes" ADD CONSTRAINT "Notes_Id_ProviderId_key" UNIQUE ("Id", "ProviderId");
  END IF;
END $$;

CREATE TABLE IF NOT EXISTS "SessionMarks" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"NoteId" uuid NOT NULL,
	"RecordingId" uuid NOT NULL,
	"AtMs" integer NOT NULL,
	"Label" text,
	"ExcerptRefId" uuid,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "SessionMarks_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE,
	CONSTRAINT "SessionMarks_Note_fk" FOREIGN KEY ("NoteId", "ProviderId") REFERENCES "Notes"("Id", "ProviderId") ON DELETE CASCADE,
	CONSTRAINT "SessionMarks_ExcerptRefId_fkey" FOREIGN KEY ("ExcerptRefId") REFERENCES "ExcerptRefs"("Id") ON DELETE SET NULL,
	CONSTRAINT "SessionMarks_AtMs_ck" CHECK (("AtMs" >= 0)),
	CONSTRAINT "SessionMarks_Label_ck" CHECK (("Label" IS NULL) OR (char_length("Label") <= 80))
);
CREATE INDEX IF NOT EXISTS "SessionMarks_ProviderId_NoteId_idx" ON "SessionMarks" ("ProviderId", "NoteId");

-- The guard looks for the new last action; the list is the full current one (room actions included).
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint
                  WHERE conname = 'AuditEntries_subject_ck' AND pg_get_constraintdef(oid) LIKE '%session_mark_relabelled%') THEN
    ALTER TABLE "AuditEntries" DROP CONSTRAINT IF EXISTS "AuditEntries_subject_ck";
    ALTER TABLE "AuditEntries"
      ADD CONSTRAINT "AuditEntries_subject_ck" CHECK ((("NoteId" IS NOT NULL) OR ("DocumentId" IS NOT NULL) OR ("Action" = ANY (ARRAY['account_export_requested'::text, 'account_export_downloaded'::text, 'external_document_uploaded'::text, 'external_document_opened'::text, 'external_document_deleted'::text, 'external_document_blocked'::text, 'fact_confirmed'::text, 'fact_corrected'::text, 'fact_discarded'::text, 'facts_extracted'::text, 'facts_deleted'::text, 'medication_from_fact'::text, 'patient_discarded'::text, 'plan_reviewed'::text, 'follow_up_created'::text, 'follow_up_resolved'::text, 'follow_up_reopened'::text, 'quote_recorded'::text, 'quote_removed'::text, 'disclosure_authorized'::text, 'share_link_created'::text, 'share_link_revoked'::text, 'disclosure_term_opened'::text, 'integrity_report_downloaded'::text, 'integrity_check_failed'::text, 'dossier_requested'::text, 'dossier_downloaded'::text, 'dossier_receipt_downloaded'::text, 'availability_changed'::text, 'block_created'::text, 'block_deleted'::text, 'appointment_outside_availability'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'intake_started'::text, 'intake_signed'::text, 'intake_transfer_confirmed'::text, 'intake_transfer_ignored'::text, 'intake_template_adapted'::text, 'intake_discarded'::text, 'intake_answers_unlocked'::text, 'consent_sent'::text, 'consent_signed'::text, 'consent_revoked'::text, 'consent_expired'::text, 'consent_assent_recorded'::text, 'dictation_confirmed'::text, 'consent_document_downloaded'::text,
        'audio_destroyed'::text, 'recording_source_switched'::text,
        'transcript_pseudonymized'::text, 'pseudonymization_failed'::text, 'pseudonymization_backfill_started'::text,
        'transcript_retention_changed'::text,
        'room_link_issued'::text, 'room_patient_joined'::text, 'room_patient_admitted'::text, 'room_ended'::text, 'room_settings_changed'::text,
        'session_mark_created'::text, 'session_mark_removed'::text, 'session_mark_relabelled'::text]))));
  END IF;
END $$;

COMMIT;
