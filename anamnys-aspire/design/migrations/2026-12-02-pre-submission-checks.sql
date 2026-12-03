-- F-3 (F-20): pre-submission checks (design/specs/2026-12-02-pre-submission-checks-design.md, section 2).
-- Idempotent; all or nothing. Run after 2026-12-02-insurer-authorizations.sql.
-- InsurerRules (new): the insurer's contract rules per TUSS code, entered by the provider; the checks themselves are computed, never
-- stored. DenialFlags (existing, schema only and unused) keeps only dismissals of a warning: it gains the provider (composite key
-- with the guide) and the fingerprint of the guide's checked inputs at the time, and Message becomes nullable (messages are
-- rendered from the rule key and its parameters, never stored). Flags go with their guide (discard, F-06); rules belong to the
-- insurer. Audit actions: insurer_rules_changed, guide_warning_dismissed (ids and rule keys only).
-- DenialFlags gets NOT NULL columns: if rows exist the migration stops with an error (the table was never written).
BEGIN;

DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM information_schema.columns
                  WHERE table_schema = 'public' AND table_name = 'DenialFlags' AND column_name = 'Fingerprint')
     AND EXISTS (SELECT 1 FROM "DenialFlags") THEN
    RAISE EXCEPTION 'DenialFlags has rows that cannot be given a provider and a fingerprint; clear them first';
  END IF;
END $$;

DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'TissGuides_Id_ProviderId_key') THEN
    ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_Id_ProviderId_key" UNIQUE ("Id", "ProviderId");
  END IF;
END $$;

CREATE TABLE IF NOT EXISTS "InsurerRules" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"InsurerId" uuid NOT NULL,
	"ProcedureCode" text NOT NULL,
	"MinDurationMinutes" integer,
	"MaxSessionsPerMonth" integer,
	"MaxSessionsPerYear" integer,
	"RequiresAuthorization" boolean DEFAULT false NOT NULL,
	"RequiresCid" boolean DEFAULT false NOT NULL,
	"CidPrefixes" text[],
	"RequiredDocument" text,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"UpdatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "InsurerRules_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE,
	CONSTRAINT "InsurerRules_Insurer_fk" FOREIGN KEY ("InsurerId", "ProviderId") REFERENCES "Insurers"("Id", "ProviderId") ON DELETE CASCADE,
	CONSTRAINT "InsurerRules_ProcedureCode_fkey" FOREIGN KEY ("ProcedureCode") REFERENCES "TussProcedures"("Code") ON DELETE RESTRICT,
	CONSTRAINT "InsurerRules_Insurer_Code_key" UNIQUE ("InsurerId", "ProcedureCode"),
	CONSTRAINT "InsurerRules_MinDuration_ck" CHECK ((("MinDurationMinutes" IS NULL) OR ("MinDurationMinutes" BETWEEN 1 AND 600))),
	CONSTRAINT "InsurerRules_MaxMonth_ck" CHECK ((("MaxSessionsPerMonth" IS NULL) OR ("MaxSessionsPerMonth" >= 1))),
	CONSTRAINT "InsurerRules_MaxYear_ck" CHECK ((("MaxSessionsPerYear" IS NULL) OR ("MaxSessionsPerYear" >= 1))),
	CONSTRAINT "InsurerRules_CidPrefixes_ck" CHECK ((("CidPrefixes" IS NULL) OR ((cardinality("CidPrefixes") BETWEEN 1 AND 20)
		AND (array_to_string("CidPrefixes", ',') ~ '^[A-Z][0-9]{0,2}(,[A-Z][0-9]{0,2})*$'::text)))),
	CONSTRAINT "InsurerRules_RequiredDocument_ck" CHECK ((("RequiredDocument" IS NULL) OR (char_length("RequiredDocument") BETWEEN 1 AND 80)))
);
CREATE INDEX IF NOT EXISTS "InsurerRules_ProviderId_idx" ON "InsurerRules" ("ProviderId");

ALTER TABLE "DenialFlags" ADD COLUMN IF NOT EXISTS "ProviderId" uuid NOT NULL;
ALTER TABLE "DenialFlags" ADD COLUMN IF NOT EXISTS "Fingerprint" text NOT NULL;
ALTER TABLE "DenialFlags" ALTER COLUMN "Message" DROP NOT NULL;
ALTER TABLE "DenialFlags" DROP CONSTRAINT IF EXISTS "DenialFlags_GuideId_fkey";
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'DenialFlags_ProviderId_fkey') THEN
    ALTER TABLE "DenialFlags" ADD CONSTRAINT "DenialFlags_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'DenialFlags_Guide_fk') THEN
    ALTER TABLE "DenialFlags" ADD CONSTRAINT "DenialFlags_Guide_fk" FOREIGN KEY ("GuideId", "ProviderId") REFERENCES "TissGuides"("Id", "ProviderId") ON DELETE CASCADE;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'DenialFlags_Guide_Rule_Fingerprint_key') THEN
    ALTER TABLE "DenialFlags" ADD CONSTRAINT "DenialFlags_Guide_Rule_Fingerprint_key" UNIQUE ("GuideId", "RuleKey", "Fingerprint");
  END IF;
END $$;
ALTER TABLE "DenialFlags" DROP CONSTRAINT IF EXISTS "DenialFlags_RuleKey_ck";
ALTER TABLE "DenialFlags" ADD CONSTRAINT "DenialFlags_RuleKey_ck" CHECK (("RuleKey" = ANY (ARRAY['min_duration'::text, 'max_month'::text, 'max_year'::text, 'authorization_required'::text, 'cid_required'::text, 'cid_prefix'::text, 'document_required'::text])));
ALTER TABLE "DenialFlags" DROP CONSTRAINT IF EXISTS "DenialFlags_Fingerprint_ck";
ALTER TABLE "DenialFlags" ADD CONSTRAINT "DenialFlags_Fingerprint_ck" CHECK (("Fingerprint" ~ '^[0-9a-f]{64}$'::text));

-- Audit actions insurer_rules_changed and guide_warning_dismissed (ids and rule keys only). The guard looks for the new action; the list is the full current one.
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint
                  WHERE conname = 'AuditEntries_subject_ck' AND pg_get_constraintdef(oid) LIKE '%guide_warning_dismissed%') THEN
    ALTER TABLE "AuditEntries" DROP CONSTRAINT IF EXISTS "AuditEntries_subject_ck";
    ALTER TABLE "AuditEntries"ADD CONSTRAINT "AuditEntries_subject_ck" CHECK ((("NoteId" IS NOT NULL) OR ("DocumentId" IS NOT NULL) OR ("Action" = ANY (ARRAY['account_export_requested'::text, 'account_export_downloaded'::text, 'external_document_uploaded'::text, 'external_document_opened'::text, 'external_document_deleted'::text, 'external_document_blocked'::text, 'fact_confirmed'::text, 'fact_corrected'::text, 'fact_discarded'::text, 'facts_extracted'::text, 'facts_deleted'::text, 'medication_from_fact'::text, 'patient_discarded'::text, 'plan_reviewed'::text, 'follow_up_created'::text, 'follow_up_resolved'::text, 'follow_up_reopened'::text, 'quote_recorded'::text, 'quote_removed'::text, 'disclosure_authorized'::text, 'share_link_created'::text, 'share_link_revoked'::text, 'disclosure_term_opened'::text, 'integrity_report_downloaded'::text, 'integrity_check_failed'::text, 'dossier_requested'::text, 'dossier_downloaded'::text, 'dossier_receipt_downloaded'::text, 'availability_changed'::text, 'block_created'::text, 'block_deleted'::text, 'appointment_outside_availability'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'intake_started'::text, 'intake_signed'::text, 'intake_transfer_confirmed'::text, 'intake_transfer_ignored'::text, 'intake_template_adapted'::text, 'intake_discarded'::text, 'intake_answers_unlocked'::text, 'consent_sent'::text, 'consent_signed'::text, 'consent_revoked'::text, 'consent_expired'::text, 'consent_assent_recorded'::text, 'dictation_confirmed'::text, 'consent_document_downloaded'::text,
        'audio_destroyed'::text, 'recording_source_switched'::text,
        'transcript_pseudonymized'::text, 'pseudonymization_failed'::text, 'pseudonymization_backfill_started'::text,
        'transcript_retention_changed'::text,
        'room_link_issued'::text, 'room_patient_joined'::text, 'room_patient_admitted'::text, 'room_ended'::text, 'room_settings_changed'::text,
        'session_mark_created'::text, 'session_mark_removed'::text, 'session_mark_relabelled'::text,
        'insurer_changed'::text, 'patient_plan_changed'::text, 'tiss_guide_changed'::text, 'tiss_batch_generated'::text, 'tiss_batch_downloaded'::text, 'tiss_batch_sent'::text, 'authorization_changed'::text, 'insurer_rules_changed'::text, 'guide_warning_dismissed'::text]))));
  END IF;
END $$;

COMMIT;
