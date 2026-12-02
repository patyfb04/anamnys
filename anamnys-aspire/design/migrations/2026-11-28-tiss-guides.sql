-- F-1 (F-19): insurance guides in the TISS standard (design/specs/2026-11-28-tiss-guides-design.md, section 2).
-- Idempotent; all or nothing. Run after 2026-11-27-session-marks.sql.
BEGIN;

-- =====================================================================================================================
-- Section 1: the provider's professional council (CRP-only -> council type + number + state, plus the CBO code).
-- Providers: CrpNumber -> CouncilNumber, CrpRegion -> CouncilState (renamed, values kept); CouncilType ('CRP' or
-- 'CREFITO') backfilled 'CRP' where a number exists; Providers_Crp_ck (number and region both null or both set) becomes
-- Providers_Council_ck (type, number and state all null or all set). CboCode: 6 digits, backfilled from Specialty.
-- CBO codes (Classificação Brasileira de Ocupações, Ministério do Trabalho e Emprego), confirmed on 2026-11-28 in the
-- official occupation table https://www.gov.br/trabalho-e-emprego/pt-br/assuntos/cbo/servicos/downloads/cbo2002-ocupacao.csv
-- (SHA-256 ad6d51d5d139125b15ea746464b2a39fa832ae295cdb6aa63dc7eddf2d2bed00):
--   251510 Psicólogo clínico      (Specialty 'MentalHealth')
--   223605 Fisioterapeuta geral   (Specialty 'PhysicalTherapy')
-- The backfills run only in the run that adds the column, so a later run never overwrites a provider's own choice.
-- =====================================================================================================================
DO $$
BEGIN
  IF EXISTS (SELECT 1 FROM information_schema.columns
              WHERE table_schema = 'public' AND table_name = 'Providers' AND column_name = 'CrpNumber') THEN
    ALTER TABLE "Providers" RENAME COLUMN "CrpNumber" TO "CouncilNumber";
  END IF;
  IF EXISTS (SELECT 1 FROM information_schema.columns
              WHERE table_schema = 'public' AND table_name = 'Providers' AND column_name = 'CrpRegion') THEN
    ALTER TABLE "Providers" RENAME COLUMN "CrpRegion" TO "CouncilState";
  END IF;
  IF NOT EXISTS (SELECT 1 FROM information_schema.columns
                  WHERE table_schema = 'public' AND table_name = 'Providers' AND column_name = 'CouncilType') THEN
    ALTER TABLE "Providers" ADD COLUMN "CouncilType" text;
    UPDATE "Providers" SET "CouncilType" = 'CRP' WHERE "CouncilNumber" IS NOT NULL;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM information_schema.columns
                  WHERE table_schema = 'public' AND table_name = 'Providers' AND column_name = 'CboCode') THEN
    ALTER TABLE "Providers" ADD COLUMN "CboCode" text;
    UPDATE "Providers" SET "CboCode" = CASE "Specialty" WHEN 'MentalHealth' THEN '251510' WHEN 'PhysicalTherapy' THEN '223605' END;
  END IF;
END $$;

ALTER TABLE "Providers" DROP CONSTRAINT IF EXISTS "Providers_Crp_ck";
ALTER TABLE "Providers" DROP CONSTRAINT IF EXISTS "Providers_Council_ck";
ALTER TABLE "Providers" ADD CONSTRAINT "Providers_Council_ck"
  CHECK (((("CouncilType" IS NULL) = ("CouncilNumber" IS NULL)) AND (("CouncilType" IS NULL) = ("CouncilState" IS NULL))));
ALTER TABLE "Providers" DROP CONSTRAINT IF EXISTS "Providers_CouncilType_ck";
ALTER TABLE "Providers" ADD CONSTRAINT "Providers_CouncilType_ck"
  CHECK ((("CouncilType" IS NULL) OR ("CouncilType" = ANY (ARRAY['CRP'::text, 'CREFITO'::text]))));
ALTER TABLE "Providers" DROP CONSTRAINT IF EXISTS "Providers_CboCode_ck";
ALTER TABLE "Providers" ADD CONSTRAINT "Providers_CboCode_ck"
  CHECK ((("CboCode" IS NULL) OR ("CboCode" ~ '^[0-9]{6}$'::text)));
-- ===================================================================================================== end section 1

-- =====================================================================================================================
-- Section 2: billing schema (spec section 2). Insurers and TissGuides (existing, schema only and empty in practice)
-- gain columns; InsurerPrices, TussProcedures, PatientPlans and TissBatches are new. BillingCodes, Denials, DenialFlags
-- and InsurerAuthorizations stay as they are. Composite (Id, ProviderId) keys let every row point only at its own
-- provider's rows. Audit values: ids and codes only.
-- TissGuides gets NOT NULL columns (ProviderId, PatientId, PatientPlanId, ServiceDate): if guide rows exist the
-- migration stops with an error (they cannot be backfilled), like 2026-11-21-own-room.sql does.
-- =====================================================================================================================
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM information_schema.columns
                  WHERE table_schema = 'public' AND table_name = 'TissGuides' AND column_name = 'ProviderId')
     AND EXISTS (SELECT 1 FROM "TissGuides") THEN
    RAISE EXCEPTION 'TissGuides has rows that cannot be given a provider, patient, plan and service date; clear them or backfill by hand first';
  END IF;
END $$;

-- Insurers: ANS registry (6 digits), the provider's code at the insurer, archiving.
ALTER TABLE "Insurers" ADD COLUMN IF NOT EXISTS "ProviderCode" text;
ALTER TABLE "Insurers" ADD COLUMN IF NOT EXISTS "ArchivedAt" timestamp with time zone;
ALTER TABLE "Insurers" DROP CONSTRAINT IF EXISTS "Insurers_AnsRegistry_ck";
ALTER TABLE "Insurers" ADD CONSTRAINT "Insurers_AnsRegistry_ck" CHECK ((("AnsRegistry" IS NULL) OR ("AnsRegistry" ~ '^[0-9]{6}$'::text)));
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'Insurers_Id_ProviderId_key') THEN
    ALTER TABLE "Insurers" ADD CONSTRAINT "Insurers_Id_ProviderId_key" UNIQUE ("Id", "ProviderId");
  END IF;
END $$;

-- TussProcedures: the catalog (not provider-scoped).
CREATE TABLE IF NOT EXISTS "TussProcedures" (
	"Code" text PRIMARY KEY,
	"Description" text NOT NULL,
	"Profession" text NOT NULL,
	"TussTable" text NOT NULL,
	"MinDurationMinutes" integer,
	"CheckedAgainst" text NOT NULL,
	"Active" boolean DEFAULT true NOT NULL,
	CONSTRAINT "TussProcedures_Code_ck" CHECK (("Code" ~ '^[0-9]{8}$'::text)),
	CONSTRAINT "TussProcedures_Profession_ck" CHECK (("Profession" = ANY (ARRAY['psychology'::text, 'physiotherapy'::text]))),
	CONSTRAINT "TussProcedures_MinDuration_ck" CHECK ((("MinDurationMinutes" IS NULL) OR ("MinDurationMinutes" > 0)))
);

-- Seed: exactly the 32 codes confirmed against the ANS Tabela 22 (release 202609) and validated by the user on 2026-11-29
-- (design/tuss/2026-11-28-tuss-check.md, "Lista confirmada para semear"). Re-runs keep any later edit of a row.
INSERT INTO "TussProcedures" ("Code", "Description", "Profession", "TussTable", "MinDurationMinutes", "CheckedAgainst", "Active") VALUES
    ('50000144', 'Consulta ambulatorial em fisioterapia', 'physiotherapy', '22', NULL, '202609', true),
    ('50000160', 'Atendimento fisioterapêutico ambulatorial ao paciente com disfunção decorrente de alterações do sistema músculo-esquelético', 'physiotherapy', '22', NULL, '202609', true),
    ('50000195', 'Atendimento fisioterapêutico ambulatorial ao paciente com disfunção decorrente de queimaduras', 'physiotherapy', '22', NULL, '202609', true),
    ('50000209', 'Atendimento fisioterapêutico ambulatorial ao paciente com disfunção decorrente de alterações do sistema linfático e/ou vascular periférico', 'physiotherapy', '22', NULL, '202609', true),
    ('50000217', 'Atendimento fisioterapêutico ambulatorial no pré e pós cirúrgico e em recuperação de tecidos', 'physiotherapy', '22', NULL, '202609', true),
    ('50000233', 'Atendimento fisioterapêutico ambulatorial para alterações inflamatórias e ou degenerativas do aparelho genito-urinário e reprodutor, e/ou proctológico', 'physiotherapy', '22', NULL, '202609', true),
    ('50000241', 'Consulta domiciliar em fisioterapia', 'physiotherapy', '22', NULL, '202609', true),
    ('50000250', 'Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de lesão do sistema nervoso central e/ou periférico', 'physiotherapy', '22', NULL, '202609', true),
    ('50000268', 'Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de alterações do sistema músculo-esquelético', 'physiotherapy', '22', NULL, '202609', true),
    ('50000276', 'Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de alterações no sistema respiratório', 'physiotherapy', '22', NULL, '202609', true),
    ('50000284', 'Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de alterações do sistema cardiovascular', 'physiotherapy', '22', NULL, '202609', true),
    ('50000292', 'Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de queimaduras', 'physiotherapy', '22', NULL, '202609', true),
    ('50000306', 'Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de alterações do sistema linfático e/ou vascular periférico', 'physiotherapy', '22', NULL, '202609', true),
    ('50000314', 'Atendimento fisioterapêutico domiciliar no pré e pós cirúrgico e em recuperação de tecidos', 'physiotherapy', '22', NULL, '202609', true),
    ('50000322', 'Atendimento fisioterapêutico domiciliar por alterações endocrino-metabólicas', 'physiotherapy', '22', NULL, '202609', true),
    ('50000330', 'Atendimento fisioterapêutico domiciliar para alterações inflamatórias e ou degenerativas do aparelho genito-urinário, reprodutor e/ou proctológico', 'physiotherapy', '22', NULL, '202609', true),
    ('50000470', 'Sessão de psicoterapia individual por psicólogo', 'psychology', '22', NULL, '202609', true),
    ('50000489', 'Sessão de psicoterapia em grupo por psicólogo', 'psychology', '22', NULL, '202609', true),
    ('50000497', 'Sessão de psicoterapia em casal por psicólogo', 'psychology', '22', NULL, '202609', true),
    ('50000500', 'Sessão de psicoterapia familiar por psicólogo', 'psychology', '22', NULL, '202609', true),
    ('50000713', 'Atendimento fisioterapêutico ambulatorial ao paciente independente ou com dependência parcial, com disfunção decorrente de lesão do sistema nervoso central e/ou periférico', 'physiotherapy', '22', NULL, '202609', true),
    ('50000730', 'Atendimento fisioterapêutico ambulatorial individual ao paciente com disfunção decorrente de alterações no sistema respiratório', 'physiotherapy', '22', NULL, '202609', true),
    ('50000748', 'Atendimento fisioterapêutico ambulatorial em grupo aos pacientes com disfunção decorrente de alterações no sistema respiratório', 'physiotherapy', '22', NULL, '202609', true),
    ('50000756', 'Atendimento fisioterapêutico ambulatorial individual ao paciente com disfunção decorrente de alterações do sistema cardiovascular', 'physiotherapy', '22', NULL, '202609', true),
    ('50000764', 'Atendimento fisioterapêutico ambulatorial em grupo aos pacientes com disfunção decorrente de alterações do sistema cardiovascular', 'physiotherapy', '22', NULL, '202609', true),
    ('50000772', 'Atendimento fisioterapêutico ambulatorial individual por alterações endocrino-metabólicas', 'physiotherapy', '22', NULL, '202609', true),
    ('50000780', 'Atendimento fisioterapêutico ambulatorial em grupo por alterações endocrino-metabólicas', 'physiotherapy', '22', NULL, '202609', true),
    ('50001078', 'Atendimento fisioterapêutico ambulatorial ao paciente com dependência total com disfunção decorrente de lesão do sistema nervoso central e/ou periférico', 'physiotherapy', '22', NULL, '202609', true),
    ('50001183', 'Sessão em psicologia individual', 'psychology', '22', NULL, '202609', true),
    ('50001191', 'Sessão em psicologia em grupo', 'psychology', '22', NULL, '202609', true),
    ('50001221', 'CONSULTA AMBULATORIAL EM PSICOLOGIA', 'psychology', '22', NULL, '202609', true),
    ('50001248', 'CONSULTA DOMICILIAR EM PSICOLOGIA', 'psychology', '22', NULL, '202609', true)

ON CONFLICT ("Code") DO NOTHING;

-- InsurerPrices: what an insurer pays the provider per procedure, from a date.
CREATE TABLE IF NOT EXISTS "InsurerPrices" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"InsurerId" uuid NOT NULL,
	"ProcedureCode" text NOT NULL,
	"UnitValue" numeric(10,2) NOT NULL,
	"ValidFrom" date NOT NULL,
	CONSTRAINT "InsurerPrices_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE,
	CONSTRAINT "InsurerPrices_Insurer_fk" FOREIGN KEY ("InsurerId", "ProviderId") REFERENCES "Insurers"("Id", "ProviderId") ON DELETE CASCADE,
	CONSTRAINT "InsurerPrices_ProcedureCode_fkey" FOREIGN KEY ("ProcedureCode") REFERENCES "TussProcedures"("Code") ON DELETE RESTRICT,
	CONSTRAINT "InsurerPrices_UnitValue_ck" CHECK (("UnitValue" > 0)),
	CONSTRAINT "InsurerPrices_Insurer_Code_From_key" UNIQUE ("InsurerId", "ProcedureCode", "ValidFrom")
);
CREATE INDEX IF NOT EXISTS "InsurerPrices_ProviderId_idx" ON "InsurerPrices" ("ProviderId");

-- PatientPlans: a patient's health plan at an insurer; at most one primary per patient.
CREATE TABLE IF NOT EXISTS "PatientPlans" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"PatientId" uuid NOT NULL,
	"InsurerId" uuid NOT NULL,
	"CardNumber" text NOT NULL,
	"PlanName" text,
	"ValidUntil" date,
	"IsPrimary" boolean DEFAULT false NOT NULL,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "PatientPlans_Id_ProviderId_key" UNIQUE ("Id", "ProviderId"),
	CONSTRAINT "PatientPlans_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE,
	CONSTRAINT "PatientPlans_Patient_fk" FOREIGN KEY ("PatientId", "ProviderId") REFERENCES "Patients"("Id", "ProviderId") ON DELETE CASCADE,
	CONSTRAINT "PatientPlans_Insurer_fk" FOREIGN KEY ("InsurerId", "ProviderId") REFERENCES "Insurers"("Id", "ProviderId") ON DELETE RESTRICT,
	CONSTRAINT "PatientPlans_CardNumber_ck" CHECK ((char_length("CardNumber") BETWEEN 1 AND 20))
);
CREATE UNIQUE INDEX IF NOT EXISTS "PatientPlans_PatientId_primary_key" ON "PatientPlans" ("PatientId") WHERE "IsPrimary";
CREATE INDEX IF NOT EXISTS "PatientPlans_ProviderId_PatientId_idx" ON "PatientPlans" ("ProviderId", "PatientId");
CREATE INDEX IF NOT EXISTS "PatientPlans_InsurerId_idx" ON "PatientPlans" ("InsurerId");

-- TissBatches: one generated batch (XML + zip of the guide PDFs in the private bucket). The object keys are null and
-- FilesRemovedAt is set when a patient discard removed the files of a batch that also held other patients.
CREATE TABLE IF NOT EXISTS "TissBatches" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"InsurerId" uuid NOT NULL,
	"BatchNumber" integer NOT NULL,
	"PeriodFrom" date NOT NULL,
	"PeriodTo" date NOT NULL,
	"TissVersion" text NOT NULL,
	"XmlObjectKey" text,
	"PdfObjectKey" text,
	"Hash" text NOT NULL,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"SentAt" timestamp with time zone,
	"FilesRemovedAt" timestamp with time zone,
	CONSTRAINT "TissBatches_Id_ProviderId_key" UNIQUE ("Id", "ProviderId"),
	CONSTRAINT "TissBatches_Provider_Number_key" UNIQUE ("ProviderId", "BatchNumber"),
	CONSTRAINT "TissBatches_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE,
	CONSTRAINT "TissBatches_Insurer_fk" FOREIGN KEY ("InsurerId", "ProviderId") REFERENCES "Insurers"("Id", "ProviderId") ON DELETE RESTRICT,
	CONSTRAINT "TissBatches_Period_ck" CHECK (("PeriodTo" >= "PeriodFrom")),
	CONSTRAINT "TissBatches_BatchNumber_ck" CHECK (("BatchNumber" > 0)),
	CONSTRAINT "TissBatches_Files_ck" CHECK (("FilesRemovedAt" IS NOT NULL) OR (("XmlObjectKey" IS NOT NULL) AND ("PdfObjectKey" IS NOT NULL)))
);
CREATE INDEX IF NOT EXISTS "TissBatches_InsurerId_idx" ON "TissBatches" ("InsurerId");

-- TissGuides: the SP/SADT guide of a signed note. Value, procedure and CID-10 stay null until the provider fills them.
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "ProviderId" uuid NOT NULL;
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "PatientId" uuid NOT NULL;
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "PatientPlanId" uuid NOT NULL;
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "ProcedureCode" text;
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "ServiceDate" date NOT NULL;
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "DurationMinutes" integer;
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "Cid10" text;
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "AuthorizationNumber" text;
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "Quantity" integer DEFAULT 1 NOT NULL;
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "UnitValue" numeric(10,2);
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "BatchId" uuid;
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "ReadyAt" timestamp with time zone;
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "CreatedAt" timestamp with time zone DEFAULT now() NOT NULL;
-- The plan's card number frozen when the guide is marked ready (fix round 1 of Task 4): later plan edits never change it.
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "CardNumber" text;

DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'TissGuides_ProviderId_fkey') THEN
    ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE;
  END IF;
  -- Each guide points only at its own provider's note, patient, plan, insurer and batch.
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'TissGuides_Note_fk') THEN
    ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_Note_fk" FOREIGN KEY ("NoteId", "ProviderId") REFERENCES "Notes"("Id", "ProviderId") ON DELETE RESTRICT;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'TissGuides_Patient_fk') THEN
    ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_Patient_fk" FOREIGN KEY ("PatientId", "ProviderId") REFERENCES "Patients"("Id", "ProviderId") ON DELETE CASCADE;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'TissGuides_PatientPlan_fk') THEN
    ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_PatientPlan_fk" FOREIGN KEY ("PatientPlanId", "ProviderId") REFERENCES "PatientPlans"("Id", "ProviderId") ON DELETE RESTRICT;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'TissGuides_Insurer_fk') THEN
    ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_Insurer_fk" FOREIGN KEY ("InsurerId", "ProviderId") REFERENCES "Insurers"("Id", "ProviderId") ON DELETE RESTRICT;
  END IF;
  -- Deleting a batch frees its guides: only BatchId is nulled (the provider stays).
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'TissGuides_Batch_fk') THEN
    ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_Batch_fk" FOREIGN KEY ("BatchId", "ProviderId") REFERENCES "TissBatches"("Id", "ProviderId") ON DELETE SET NULL ("BatchId");
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'TissGuides_ProcedureCode_fkey') THEN
    ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_ProcedureCode_fkey" FOREIGN KEY ("ProcedureCode") REFERENCES "TussProcedures"("Code") ON DELETE RESTRICT;
  END IF;
  -- One guide per note; the guide number is the provider's own sequence.
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'TissGuides_NoteId_key') THEN
    ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_NoteId_key" UNIQUE ("NoteId");
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'TissGuides_Provider_GuideNumber_key') THEN
    ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_Provider_GuideNumber_key" UNIQUE ("ProviderId", "GuideNumber");
  END IF;
END $$;
ALTER TABLE "TissGuides" DROP CONSTRAINT IF EXISTS "TissGuides_Cid10_ck";
ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_Cid10_ck" CHECK ((("Cid10" IS NULL) OR ("Cid10" ~ '^[A-Z][0-9]{2}(\.[0-9]{1,2})?$'::text)));
ALTER TABLE "TissGuides" DROP CONSTRAINT IF EXISTS "TissGuides_AuthorizationNumber_ck";
ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_AuthorizationNumber_ck" CHECK ((("AuthorizationNumber" IS NULL) OR (char_length("AuthorizationNumber") BETWEEN 1 AND 20)));
ALTER TABLE "TissGuides" DROP CONSTRAINT IF EXISTS "TissGuides_CardNumber_ck";
ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_CardNumber_ck" CHECK ((("CardNumber" IS NULL) OR (char_length("CardNumber") BETWEEN 1 AND 20)));
ALTER TABLE "TissGuides" DROP CONSTRAINT IF EXISTS "TissGuides_UnitValue_ck";
ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_UnitValue_ck" CHECK ((("UnitValue" IS NULL) OR ("UnitValue" > 0)));
ALTER TABLE "TissGuides" DROP CONSTRAINT IF EXISTS "TissGuides_Quantity_ck";
ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_Quantity_ck" CHECK (("Quantity" > 0));
ALTER TABLE "TissGuides" DROP CONSTRAINT IF EXISTS "TissGuides_Duration_ck";
ALTER TABLE "TissGuides" ADD CONSTRAINT "TissGuides_Duration_ck" CHECK ((("DurationMinutes" IS NULL) OR ("DurationMinutes" > 0)));
CREATE INDEX IF NOT EXISTS "TissGuides_ProviderId_Status_idx" ON "TissGuides" ("ProviderId", "Status");
CREATE INDEX IF NOT EXISTS "TissGuides_PatientId_idx" ON "TissGuides" ("PatientId");
CREATE INDEX IF NOT EXISTS "TissGuides_BatchId_idx" ON "TissGuides" ("BatchId");
CREATE INDEX IF NOT EXISTS "TissGuides_PatientPlanId_idx" ON "TissGuides" ("PatientPlanId");

-- A discarded record takes no new plans or guides (same trigger as the other patient tables, F-06).
DROP TRIGGER IF EXISTS "PatientPlans_patient_not_discarded" ON "PatientPlans";
CREATE TRIGGER "PatientPlans_patient_not_discarded" BEFORE INSERT ON "PatientPlans" FOR EACH ROW EXECUTE FUNCTION "Patients_not_discarded"();
DROP TRIGGER IF EXISTS "TissGuides_patient_not_discarded" ON "TissGuides";
CREATE TRIGGER "TissGuides_patient_not_discarded" BEFORE INSERT ON "TissGuides" FOR EACH ROW EXECUTE FUNCTION "Patients_not_discarded"();

-- Audit actions: insurer_changed, patient_plan_changed, tiss_guide_changed, tiss_batch_generated, tiss_batch_downloaded,
-- tiss_batch_sent (ids and codes only). The guard looks for the new last action; the list is the full current one.
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint
                  WHERE conname = 'AuditEntries_subject_ck' AND pg_get_constraintdef(oid) LIKE '%tiss_batch_sent%') THEN
    ALTER TABLE "AuditEntries" DROP CONSTRAINT IF EXISTS "AuditEntries_subject_ck";
    ALTER TABLE "AuditEntries"ADD CONSTRAINT "AuditEntries_subject_ck" CHECK ((("NoteId" IS NOT NULL) OR ("DocumentId" IS NOT NULL) OR ("Action" = ANY (ARRAY['account_export_requested'::text, 'account_export_downloaded'::text, 'external_document_uploaded'::text, 'external_document_opened'::text, 'external_document_deleted'::text, 'external_document_blocked'::text, 'fact_confirmed'::text, 'fact_corrected'::text, 'fact_discarded'::text, 'facts_extracted'::text, 'facts_deleted'::text, 'medication_from_fact'::text, 'patient_discarded'::text, 'plan_reviewed'::text, 'follow_up_created'::text, 'follow_up_resolved'::text, 'follow_up_reopened'::text, 'quote_recorded'::text, 'quote_removed'::text, 'disclosure_authorized'::text, 'share_link_created'::text, 'share_link_revoked'::text, 'disclosure_term_opened'::text, 'integrity_report_downloaded'::text, 'integrity_check_failed'::text, 'dossier_requested'::text, 'dossier_downloaded'::text, 'dossier_receipt_downloaded'::text, 'availability_changed'::text, 'block_created'::text, 'block_deleted'::text, 'appointment_outside_availability'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'intake_started'::text, 'intake_signed'::text, 'intake_transfer_confirmed'::text, 'intake_transfer_ignored'::text, 'intake_template_adapted'::text, 'intake_discarded'::text, 'intake_answers_unlocked'::text, 'consent_sent'::text, 'consent_signed'::text, 'consent_revoked'::text, 'consent_expired'::text, 'consent_assent_recorded'::text, 'dictation_confirmed'::text, 'consent_document_downloaded'::text,
        'audio_destroyed'::text, 'recording_source_switched'::text,
        'transcript_pseudonymized'::text, 'pseudonymization_failed'::text, 'pseudonymization_backfill_started'::text,
        'transcript_retention_changed'::text,
        'room_link_issued'::text, 'room_patient_joined'::text, 'room_patient_admitted'::text, 'room_ended'::text, 'room_settings_changed'::text,
        'session_mark_created'::text, 'session_mark_removed'::text, 'session_mark_relabelled'::text,
        'insurer_changed'::text, 'patient_plan_changed'::text, 'tiss_guide_changed'::text, 'tiss_batch_generated'::text, 'tiss_batch_downloaded'::text, 'tiss_batch_sent'::text]))));
  END IF;
END $$;

-- Fix round 1 of Task 5. TissGuides.AuthorizationDate: the date the insurer granted the authorization (senha); the TISS
-- schema requires it whenever a senha is sent (ct_autorizacaoSADT/dataAutorizacao), so a guide with a senha cannot be
-- marked ready without it. Providers.CouncilUf: the state (UF acronym) of the council registration, which the guide needs
-- (dm_UF); CouncilState keeps the region printed with the registration ("CRP 06/12345"). Not backfilled: a region number
-- does not determine a state.
ALTER TABLE "TissGuides" ADD COLUMN IF NOT EXISTS "AuthorizationDate" date;
ALTER TABLE "Providers" ADD COLUMN IF NOT EXISTS "CouncilUf" text;
ALTER TABLE "Providers" DROP CONSTRAINT IF EXISTS "Providers_CouncilUf_ck";
ALTER TABLE "Providers" ADD CONSTRAINT "Providers_CouncilUf_ck"
  CHECK ((("CouncilUf" IS NULL) OR ("CouncilUf" = ANY (ARRAY['AC'::text, 'AL'::text, 'AP'::text, 'AM'::text, 'BA'::text, 'CE'::text, 'DF'::text, 'ES'::text, 'GO'::text, 'MA'::text, 'MT'::text, 'MS'::text, 'MG'::text, 'PA'::text, 'PB'::text, 'PR'::text, 'PE'::text, 'PI'::text, 'RJ'::text, 'RN'::text, 'RS'::text, 'RO'::text, 'RR'::text, 'SC'::text, 'SP'::text, 'SE'::text, 'TO'::text]))));
-- ===================================================================================================== end section 2

COMMIT;
