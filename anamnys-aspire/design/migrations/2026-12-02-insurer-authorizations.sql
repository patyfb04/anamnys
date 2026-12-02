-- F-2 (F-21): insurer authorizations (design/specs/2026-12-02-insurer-authorizations-design.md, section 2).
-- Idempotent; all or nothing. Run after 2026-11-28-tiss-guides.sql.
-- InsurerAuthorizations (existing, schema only and unused) becomes a patient plan's authorization: the plan, the TUSS code, the
-- date the insurer granted it (senha) and a note are added; SessionsPerformed is dropped (performed is computed from the guides
-- linked to the authorization, never stored). Composite (..., ProviderId) keys keep every row inside its provider, and the
-- plan's patient and insurer must be the row's own. TissGuides.AuthorizationId (existing, set null) becomes provider-checked
-- and plan-checked: a guide links only to an authorization of its own plan. Audit action: authorization_changed (ids only).
-- InsurerAuthorizations gets NOT NULL columns: if rows exist the migration stops with an error (the table was never written).
BEGIN;

DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM information_schema.columns
                  WHERE table_schema = 'public' AND table_name = 'InsurerAuthorizations' AND column_name = 'PatientPlanId')
     AND EXISTS (SELECT 1 FROM "InsurerAuthorizations") THEN
    RAISE EXCEPTION 'InsurerAuthorizations has rows that cannot be given a provider, plan and procedure code; clear them or backfill by hand first';
  END IF;
END $$;

ALTER TABLE "InsurerAuthorizations" DROP CONSTRAINT IF EXISTS "InsurerAuthorizations_Sessions_ck";
ALTER TABLE "InsurerAuthorizations" DROP COLUMN IF EXISTS "SessionsPerformed";
ALTER TABLE "InsurerAuthorizations" ADD COLUMN IF NOT EXISTS "ProviderId" uuid NOT NULL;
ALTER TABLE "InsurerAuthorizations" ADD COLUMN IF NOT EXISTS "PatientPlanId" uuid NOT NULL;
ALTER TABLE "InsurerAuthorizations" ADD COLUMN IF NOT EXISTS "ProcedureCode" text NOT NULL;
ALTER TABLE "InsurerAuthorizations" ADD COLUMN IF NOT EXISTS "AuthorizationDate" date NOT NULL;
ALTER TABLE "InsurerAuthorizations" ADD COLUMN IF NOT EXISTS "Note" text;
ALTER TABLE "InsurerAuthorizations" ADD COLUMN IF NOT EXISTS "CreatedAt" timestamp with time zone DEFAULT now() NOT NULL;

-- The composite target keys: a guide points at (authorization, provider, plan); an authorization at (plan, provider, patient, insurer).
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'PatientPlans_Id_Provider_Patient_Insurer_key') THEN
    ALTER TABLE "PatientPlans" ADD CONSTRAINT "PatientPlans_Id_Provider_Patient_Insurer_key" UNIQUE ("Id", "ProviderId", "PatientId", "InsurerId");
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'InsurerAuthorizations_Id_ProviderId_PatientPlanId_key') THEN
    ALTER TABLE "InsurerAuthorizations" ADD CONSTRAINT "InsurerAuthorizations_Id_ProviderId_PatientPlanId_key" UNIQUE ("Id", "ProviderId", "PatientPlanId");
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'InsurerAuthorizations_ProviderId_fkey') THEN
    ALTER TABLE "InsurerAuthorizations" ADD CONSTRAINT "InsurerAuthorizations_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'InsurerAuthorizations_Patient_fk') THEN
    ALTER TABLE "InsurerAuthorizations" ADD CONSTRAINT "InsurerAuthorizations_Patient_fk" FOREIGN KEY ("PatientId", "ProviderId") REFERENCES "Patients"("Id", "ProviderId") ON DELETE CASCADE;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'InsurerAuthorizations_Insurer_fk') THEN
    ALTER TABLE "InsurerAuthorizations" ADD CONSTRAINT "InsurerAuthorizations_Insurer_fk" FOREIGN KEY ("InsurerId", "ProviderId") REFERENCES "Insurers"("Id", "ProviderId") ON DELETE RESTRICT;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'InsurerAuthorizations_PatientPlan_fk') THEN
    ALTER TABLE "InsurerAuthorizations" ADD CONSTRAINT "InsurerAuthorizations_PatientPlan_fk"
      FOREIGN KEY ("PatientPlanId", "ProviderId", "PatientId", "InsurerId") REFERENCES "PatientPlans"("Id", "ProviderId", "PatientId", "InsurerId") ON DELETE RESTRICT;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'InsurerAuthorizations_ProcedureCode_fkey') THEN
    ALTER TABLE "InsurerAuthorizations" ADD CONSTRAINT "InsurerAuthorizations_ProcedureCode_fkey" FOREIGN KEY ("ProcedureCode") REFERENCES "TussProcedures"("Code") ON DELETE RESTRICT;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'InsurerAuthorizations_Plan_Number_key') THEN
    ALTER TABLE "InsurerAuthorizations" ADD CONSTRAINT "InsurerAuthorizations_Plan_Number_key" UNIQUE ("ProviderId", "PatientPlanId", "Number");
  END IF;
  -- A guide links only to an authorization of its own provider and plan; deleting the authorization unlinks it (only AuthorizationId is nulled).
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'TissGuides_Authorization_fk') THEN
    ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_Authorization_fk"
      FOREIGN KEY ("AuthorizationId", "ProviderId", "PatientPlanId") REFERENCES "InsurerAuthorizations"("Id", "ProviderId", "PatientPlanId") ON DELETE SET NULL ("AuthorizationId");
  END IF;
END $$;
ALTER TABLE "TissGuides" DROP CONSTRAINT IF EXISTS "TissGuides_AuthorizationId_fkey";

ALTER TABLE "InsurerAuthorizations" DROP CONSTRAINT IF EXISTS "InsurerAuthorizations_Sessions_ck";
ALTER TABLE "InsurerAuthorizations" ADD CONSTRAINT "InsurerAuthorizations_Sessions_ck" CHECK (("SessionsAuthorized" > 0));
ALTER TABLE "InsurerAuthorizations" DROP CONSTRAINT IF EXISTS "InsurerAuthorizations_Number_ck";
ALTER TABLE "InsurerAuthorizations" ADD CONSTRAINT "InsurerAuthorizations_Number_ck" CHECK ((char_length("Number") BETWEEN 1 AND 20));
ALTER TABLE "InsurerAuthorizations" DROP CONSTRAINT IF EXISTS "InsurerAuthorizations_Note_ck";
ALTER TABLE "InsurerAuthorizations" ADD CONSTRAINT "InsurerAuthorizations_Note_ck" CHECK ((("Note" IS NULL) OR (char_length("Note") <= 200)));
CREATE INDEX IF NOT EXISTS "InsurerAuthorizations_ProviderId_PatientId_idx" ON "InsurerAuthorizations" ("ProviderId", "PatientId");
CREATE INDEX IF NOT EXISTS "InsurerAuthorizations_PatientPlanId_idx" ON "InsurerAuthorizations" ("PatientPlanId");
CREATE INDEX IF NOT EXISTS "TissGuides_AuthorizationId_idx" ON "TissGuides" ("AuthorizationId");

-- A discarded record takes no new authorizations (same trigger as the other patient tables, F-06).
DROP TRIGGER IF EXISTS "InsurerAuthorizations_patient_not_discarded" ON "InsurerAuthorizations";
CREATE TRIGGER "InsurerAuthorizations_patient_not_discarded" BEFORE INSERT ON "InsurerAuthorizations" FOR EACH ROW EXECUTE FUNCTION "Patients_not_discarded"();

-- Audit action authorization_changed (ids only). The guard looks for the new action; the list is the full current one.
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint
                  WHERE conname = 'AuditEntries_subject_ck' AND pg_get_constraintdef(oid) LIKE '%authorization_changed%') THEN
    ALTER TABLE "AuditEntries" DROP CONSTRAINT IF EXISTS "AuditEntries_subject_ck";
    ALTER TABLE "AuditEntries"ADD CONSTRAINT "AuditEntries_subject_ck" CHECK ((("NoteId" IS NOT NULL) OR ("DocumentId" IS NOT NULL) OR ("Action" = ANY (ARRAY['account_export_requested'::text, 'account_export_downloaded'::text, 'external_document_uploaded'::text, 'external_document_opened'::text, 'external_document_deleted'::text, 'external_document_blocked'::text, 'fact_confirmed'::text, 'fact_corrected'::text, 'fact_discarded'::text, 'facts_extracted'::text, 'facts_deleted'::text, 'medication_from_fact'::text, 'patient_discarded'::text, 'plan_reviewed'::text, 'follow_up_created'::text, 'follow_up_resolved'::text, 'follow_up_reopened'::text, 'quote_recorded'::text, 'quote_removed'::text, 'disclosure_authorized'::text, 'share_link_created'::text, 'share_link_revoked'::text, 'disclosure_term_opened'::text, 'integrity_report_downloaded'::text, 'integrity_check_failed'::text, 'dossier_requested'::text, 'dossier_downloaded'::text, 'dossier_receipt_downloaded'::text, 'availability_changed'::text, 'block_created'::text, 'block_deleted'::text, 'appointment_outside_availability'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'intake_started'::text, 'intake_signed'::text, 'intake_transfer_confirmed'::text, 'intake_transfer_ignored'::text, 'intake_template_adapted'::text, 'intake_discarded'::text, 'intake_answers_unlocked'::text, 'consent_sent'::text, 'consent_signed'::text, 'consent_revoked'::text, 'consent_expired'::text, 'consent_assent_recorded'::text, 'dictation_confirmed'::text, 'consent_document_downloaded'::text,
        'audio_destroyed'::text, 'recording_source_switched'::text,
        'transcript_pseudonymized'::text, 'pseudonymization_failed'::text, 'pseudonymization_backfill_started'::text,
        'transcript_retention_changed'::text,
        'room_link_issued'::text, 'room_patient_joined'::text, 'room_patient_admitted'::text, 'room_ended'::text, 'room_settings_changed'::text,
        'session_mark_created'::text, 'session_mark_removed'::text, 'session_mark_relabelled'::text,
        'insurer_changed'::text, 'patient_plan_changed'::text, 'tiss_guide_changed'::text, 'tiss_batch_generated'::text, 'tiss_batch_downloaded'::text, 'tiss_batch_sent'::text, 'authorization_changed'::text]))));
  END IF;
END $$;

COMMIT;
