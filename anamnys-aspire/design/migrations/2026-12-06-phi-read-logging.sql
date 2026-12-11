-- S-2: PHI read logging and appointment history (design/specs/2026-12-06-phi-read-logging-design.md, section 3).
-- Idempotent; all or nothing. Run after 2026-12-04-speech-markers.sql.
-- AccessLogs (exists, never written until now) gains the patient read, the kind of item (Resource) and its id, the 15-minute
-- window the read falls in, a counter and the last read: one row per provider, actor, patient, item and window (unique,
-- NULLS NOT DISTINCT), which the server upserts (Count + 1, LastAt). At is the first read of the window. Scope keeps its meaning
-- for staff access (break-glass) and holds the resource for provider reads. No content: ids, kinds, counts and times only.
-- AppointmentHistory (new): one row per appointment change (actor, action, start and status before and after); no free text.
-- AppointmentId has no foreign key: the history outlives a deleted occurrence. Both tables go with the patient record: the
-- composite (PatientId, ProviderId) keys cascade from Patients, and the discard deletes the rows of a discarded record.
BEGIN;

ALTER TABLE "AccessLogs" ADD COLUMN IF NOT EXISTS "PatientId" uuid;
ALTER TABLE "AccessLogs" ADD COLUMN IF NOT EXISTS "Resource" text DEFAULT 'record' NOT NULL;
ALTER TABLE "AccessLogs" ADD COLUMN IF NOT EXISTS "ResourceId" uuid;
ALTER TABLE "AccessLogs" ADD COLUMN IF NOT EXISTS "WindowStart" timestamp with time zone DEFAULT now() NOT NULL;
ALTER TABLE "AccessLogs" ADD COLUMN IF NOT EXISTS "Count" integer DEFAULT 1 NOT NULL;
ALTER TABLE "AccessLogs" ADD COLUMN IF NOT EXISTS "LastAt" timestamp with time zone DEFAULT now() NOT NULL;
ALTER TABLE "AccessLogs" DROP CONSTRAINT IF EXISTS "AccessLogs_Count_ck";
ALTER TABLE "AccessLogs" ADD CONSTRAINT "AccessLogs_Count_ck" CHECK (("Count" >= 1));
ALTER TABLE "AccessLogs" DROP CONSTRAINT IF EXISTS "AccessLogs_Resource_ck";
ALTER TABLE "AccessLogs" ADD CONSTRAINT "AccessLogs_Resource_ck" CHECK (("Resource" = ANY (ARRAY['record'::text, 'note'::text, 'transcript'::text, 'marks'::text, 'document'::text, 'external_document'::text, 'facts'::text, 'intake'::text, 'scales'::text, 'analysis'::text, 'quotes'::text, 'speech_markers'::text, 'timeline'::text, 'attendance'::text, 'plans'::text, 'authorizations'::text, 'guide'::text, 'consent'::text, 'dossier'::text, 'excerpt'::text, 'integrity'::text, 'share'::text, 'export'::text])));
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'AccessLogs_Patient_fk') THEN
    ALTER TABLE "AccessLogs" ADD CONSTRAINT "AccessLogs_Patient_fk" FOREIGN KEY ("PatientId", "ProviderId") REFERENCES "Patients"("Id", "ProviderId") ON DELETE CASCADE;
  END IF;
END $$;
CREATE UNIQUE INDEX IF NOT EXISTS "AccessLogs_Window_key"
    ON "AccessLogs" ("ProviderId", "ActorType", "Actor", "PatientId", "Resource", "ResourceId", "WindowStart") NULLS NOT DISTINCT;
CREATE INDEX IF NOT EXISTS "AccessLogs_ProviderId_PatientId_LastAt_idx" ON "AccessLogs" ("ProviderId", "PatientId", "LastAt");

CREATE TABLE IF NOT EXISTS "AppointmentHistory" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"ProviderId" uuid NOT NULL,
	"PatientId" uuid NOT NULL,
	"AppointmentId" uuid,
	"SeriesId" uuid,
	"ActorType" text NOT NULL,
	"Action" text NOT NULL,
	"FromStartsAt" timestamp with time zone,
	"ToStartsAt" timestamp with time zone,
	"FromStatus" text,
	"ToStatus" text,
	"At" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "AppointmentHistory_ActorType_ck" CHECK (("ActorType" = ANY (ARRAY['provider'::text, 'patient'::text, 'system'::text]))),
	CONSTRAINT "AppointmentHistory_Action_ck" CHECK (("Action" = ANY (ARRAY['created'::text, 'rescheduled'::text, 'cancelled'::text, 'attended'::text, 'no_show'::text, 'confirmed'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'block_cancelled'::text, 'status_changed'::text]))),
	CONSTRAINT "AppointmentHistory_FromStatus_ck" CHECK ((("FromStatus" IS NULL) OR ("FromStatus" = ANY (ARRAY['scheduled'::text, 'confirmed'::text, 'attended'::text, 'cancelled'::text, 'no_show'::text])))),
	CONSTRAINT "AppointmentHistory_ToStatus_ck" CHECK ((("ToStatus" IS NULL) OR ("ToStatus" = ANY (ARRAY['scheduled'::text, 'confirmed'::text, 'attended'::text, 'cancelled'::text, 'no_show'::text])))),
	CONSTRAINT "AppointmentHistory_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE CASCADE,
	CONSTRAINT "AppointmentHistory_Patient_fk" FOREIGN KEY ("PatientId", "ProviderId") REFERENCES "Patients"("Id", "ProviderId") ON DELETE CASCADE
);
CREATE INDEX IF NOT EXISTS "AppointmentHistory_ProviderId_AppointmentId_At_idx" ON "AppointmentHistory" ("ProviderId", "AppointmentId", "At");
CREATE INDEX IF NOT EXISTS "AppointmentHistory_ProviderId_PatientId_At_idx" ON "AppointmentHistory" ("ProviderId", "PatientId", "At");

COMMIT;
