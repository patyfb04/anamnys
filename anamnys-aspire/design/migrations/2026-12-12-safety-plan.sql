-- F-65: safety plan (design/specs/2026-12-12-safety-plan-design.md, section 2). Idempotent; all or nothing.
-- Run after 2026-12-12-mom-licence.sql.
-- SafetyPlans (new): one plan per patient, versioned. The draft is edited; signing locks it (signed); signing the next
-- version turns the previous signed one into superseded, which stays readable. At most one draft and one signed per
-- patient (partial unique indexes); versions are unique per patient. Contacts is an array of { name, phone, note }.
-- The rows go with the patient record: the composite (PatientId, ProviderId) key cascades from Patients, and the discard
-- deletes the rows of a discarded record. Only the SafetyPlans module reads this table.
-- AccessLogs: the resource check gains safety_plan (the three GET routes of the plan log their reads).
BEGIN;

CREATE TABLE IF NOT EXISTS "SafetyPlans" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"PatientId" uuid NOT NULL,
	"Version" integer NOT NULL,
	"Status" text DEFAULT 'draft' NOT NULL,
	"WarningSigns" text DEFAULT '' NOT NULL,
	"CopingStrategies" text DEFAULT '' NOT NULL,
	"Contacts" jsonb DEFAULT '[]'::jsonb NOT NULL,
	"MeansRestriction" text DEFAULT '' NOT NULL,
	"ReviewOn" date,
	"CreatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"UpdatedAt" timestamp with time zone DEFAULT now() NOT NULL,
	"SignedAt" timestamp with time zone,
	"SignedByName" text,
	"SignedByCrp" text,
	"SupersededAt" timestamp with time zone,
	CONSTRAINT "SafetyPlans_Status_ck" CHECK (("Status" = ANY (ARRAY['draft'::text, 'signed'::text, 'superseded'::text]))),
	CONSTRAINT "SafetyPlans_Version_ck" CHECK (("Version" >= 1)),
	CONSTRAINT "SafetyPlans_PatientId_Version_key" UNIQUE ("PatientId", "Version"),
	CONSTRAINT "SafetyPlans_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE,
	CONSTRAINT "SafetyPlans_Patient_fk" FOREIGN KEY ("PatientId", "ProviderId") REFERENCES "Patients"("Id", "ProviderId") ON DELETE CASCADE
);
CREATE UNIQUE INDEX IF NOT EXISTS "SafetyPlans_OneDraft_key" ON "SafetyPlans" ("PatientId") WHERE ("Status" = 'draft');
CREATE UNIQUE INDEX IF NOT EXISTS "SafetyPlans_OneSigned_key" ON "SafetyPlans" ("PatientId") WHERE ("Status" = 'signed');

ALTER TABLE "AccessLogs" DROP CONSTRAINT IF EXISTS "AccessLogs_Resource_ck";
ALTER TABLE "AccessLogs" ADD CONSTRAINT "AccessLogs_Resource_ck" CHECK (("Resource" = ANY (ARRAY['record'::text, 'note'::text, 'transcript'::text, 'marks'::text, 'document'::text, 'external_document'::text, 'facts'::text, 'intake'::text, 'scales'::text, 'analysis'::text, 'quotes'::text, 'speech_markers'::text, 'timeline'::text, 'attendance'::text, 'plans'::text, 'authorizations'::text, 'guide'::text, 'consent'::text, 'dossier'::text, 'excerpt'::text, 'integrity'::text, 'share'::text, 'export'::text, 'safety_plan'::text])));

COMMIT;
