-- H2-1: own room, basic call (F-38, F-39, F-40; design/specs/2026-11-21-own-room-call-design.md, section 2).
-- RoomSessions existed as schema only (no code ever wrote a row). It is recreated with its provider (with the
-- appointment-and-provider foreign key), the patient link's token hash (unique, for lookup) and the token encrypted with
-- ASP.NET Data Protection (so the same link can be e-mailed again; never stored in clear), when
-- the link was issued, the failed date-of-birth count (0..5), when the patient reached the waiting room and was admitted,
-- and its creation time; StartedAt, EndedAt, RejoinCount and RelayUsed stay. The old table is dropped only when it holds
-- no rows: otherwise the migration stops with an error (data is never deleted silently). Appointments gain the unique
-- (Id, ProviderId) key the foreign key needs. Providers gain OfferOwnRoom (default off). The destruction log accepts the
-- recording source room (session mode only, like the other online sources). Adds the audit actions room_link_issued,
-- room_patient_joined, room_patient_admitted, room_ended and room_settings_changed (ids and codes only). Idempotent; all or nothing.
-- Order: run after 2026-11-16-transient-audio.sql (every chain does). That migration drops and re-adds
-- AudioDestructionLogs_Sources_ck without room, so re-running it after this one silently narrows the check: if it is ever
-- re-run, run this migration again after it.
BEGIN;

ALTER TABLE "Providers" ADD COLUMN IF NOT EXISTS "OfferOwnRoom" boolean DEFAULT false NOT NULL;

DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'Appointments_Id_ProviderId_key') THEN
    ALTER TABLE "Appointments" ADD CONSTRAINT "Appointments_Id_ProviderId_key" UNIQUE ("Id", "ProviderId");
  END IF;
END $$;

-- The legacy shape (no ProviderId) is dropped only when empty; a re-run finds the new shape and leaves it alone.
DO $$
DECLARE
  rows_left boolean;
BEGIN
  IF to_regclass('public."RoomSessions"') IS NOT NULL
     AND NOT EXISTS (SELECT 1 FROM information_schema.columns
                      WHERE table_schema = 'public' AND table_name = 'RoomSessions' AND column_name = 'ProviderId') THEN
    EXECUTE 'SELECT EXISTS (SELECT 1 FROM "RoomSessions")' INTO rows_left;
    IF rows_left THEN
      RAISE EXCEPTION 'The "RoomSessions" table holds rows; it is not recreated. Move or remove them by hand, then re-run this migration.';
    END IF;
    DROP TABLE "RoomSessions";
  END IF;
END $$;

CREATE TABLE IF NOT EXISTS "RoomSessions" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"AppointmentId" uuid NOT NULL CONSTRAINT "RoomSessions_AppointmentId_key" UNIQUE,
	"ProviderId" uuid NOT NULL,
	"EntryTokenHash" bytea CONSTRAINT "RoomSessions_EntryTokenHash_key" UNIQUE,
	"EntryTokenProtected" bytea,
	"TokenIssuedAt" timestamp with time zone,
	"FailedBirthDateCount" integer DEFAULT 0 NOT NULL,
	"PatientJoinedAt" timestamp with time zone,
	"AdmittedAt" timestamp with time zone,
	"StartedAt" timestamp with time zone,
	"EndedAt" timestamp with time zone,
	"RejoinCount" integer DEFAULT 0 NOT NULL,
	"RelayUsed" boolean DEFAULT false NOT NULL,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "RoomSessions_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE,
	CONSTRAINT "RoomSessions_Appointment_fk" FOREIGN KEY ("AppointmentId", "ProviderId") REFERENCES "Appointments"("Id", "ProviderId") ON DELETE CASCADE,
	CONSTRAINT "RoomSessions_FailedBirthDateCount_ck" CHECK ((("FailedBirthDateCount" >= 0) AND ("FailedBirthDateCount" <= 5))),
	CONSTRAINT "RoomSessions_RejoinCount_ck" CHECK (("RejoinCount" >= 0)),
	CONSTRAINT "RoomSessions_Token_ck" CHECK ((("EntryTokenHash" IS NULL) = ("TokenIssuedAt" IS NULL)) AND (("EntryTokenProtected" IS NULL) OR ("EntryTokenHash" IS NOT NULL)))
);
CREATE INDEX IF NOT EXISTS "RoomSessions_ProviderId_idx" ON "RoomSessions" ("ProviderId");

-- room: the provider's microphone mixed with the call's incoming audio (H2-1); a session source, never a dictation's.
ALTER TABLE "AudioDestructionLogs" DROP CONSTRAINT IF EXISTS "AudioDestructionLogs_Sources_ck";
ALTER TABLE "AudioDestructionLogs" ADD CONSTRAINT "AudioDestructionLogs_Sources_ck" CHECK (((cardinality("Sources") >= 1) AND ("Sources" <@ ARRAY['in_person'::text, 'online_capture'::text, 'online_speaker'::text, 'room'::text]) AND (("RecordingMode" = 'session'::text) OR ("Sources" = ARRAY['in_person'::text]))));

-- This file owns the full, current action list: a re-run keeps it as it is. The guard looks for the last action.
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint
                  WHERE conname = 'AuditEntries_subject_ck' AND pg_get_constraintdef(oid) LIKE '%room_settings_changed%') THEN
    ALTER TABLE "AuditEntries" DROP CONSTRAINT IF EXISTS "AuditEntries_subject_ck";
    ALTER TABLE "AuditEntries"
      ADD CONSTRAINT "AuditEntries_subject_ck" CHECK ((("NoteId" IS NOT NULL) OR ("DocumentId" IS NOT NULL) OR ("Action" = ANY (ARRAY['account_export_requested'::text, 'account_export_downloaded'::text, 'external_document_uploaded'::text, 'external_document_opened'::text, 'external_document_deleted'::text, 'external_document_blocked'::text, 'fact_confirmed'::text, 'fact_corrected'::text, 'fact_discarded'::text, 'facts_extracted'::text, 'facts_deleted'::text, 'medication_from_fact'::text, 'patient_discarded'::text, 'plan_reviewed'::text, 'follow_up_created'::text, 'follow_up_resolved'::text, 'follow_up_reopened'::text, 'quote_recorded'::text, 'quote_removed'::text, 'disclosure_authorized'::text, 'share_link_created'::text, 'share_link_revoked'::text, 'disclosure_term_opened'::text, 'integrity_report_downloaded'::text, 'integrity_check_failed'::text, 'dossier_requested'::text, 'dossier_downloaded'::text, 'dossier_receipt_downloaded'::text, 'availability_changed'::text, 'block_created'::text, 'block_deleted'::text, 'appointment_outside_availability'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'intake_started'::text, 'intake_signed'::text, 'intake_transfer_confirmed'::text, 'intake_transfer_ignored'::text, 'intake_template_adapted'::text, 'intake_discarded'::text, 'intake_answers_unlocked'::text, 'consent_sent'::text, 'consent_signed'::text, 'consent_revoked'::text, 'consent_expired'::text, 'consent_assent_recorded'::text, 'dictation_confirmed'::text, 'consent_document_downloaded'::text,
        'audio_destroyed'::text, 'recording_source_switched'::text,
        'transcript_pseudonymized'::text, 'pseudonymization_failed'::text, 'pseudonymization_backfill_started'::text,
        'transcript_retention_changed'::text,
        'room_link_issued'::text, 'room_patient_joined'::text, 'room_patient_admitted'::text, 'room_ended'::text, 'room_settings_changed'::text]))));
  END IF;
END $$;

COMMIT;
