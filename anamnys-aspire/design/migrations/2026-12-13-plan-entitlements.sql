-- F-50: plans and entitlements (design/specs/2026-12-13-plan-entitlements-design.md, section 3). Idempotent; all or nothing.
-- Run after 2026-12-12-safety-plan.sql.
-- Plans and PlanFeatures (existing, unused until now): seeds the three plans, version 1 (essencial, profissional, completo),
-- and the feature keys each one unlocks. Keys exist only where plans differ; what every plan has needs no key. A plan
-- version with subscribers is never edited: a content change is a new row (Version + 1) and the old one is set inactive.
-- PlanFeatures: the key check lists the six keys.
-- TrialClaims (new): one free trial per council registration, whatever the e-mail. The number and the state are stored
-- trimmed and upper-cased, so " 06/123 " and "06/123" collide on the unique index.
-- Subscriptions is unchanged.
BEGIN;

INSERT INTO "Plans" ("Code", "Name", "Version", "Active")
VALUES ('essencial', 'Essencial', 1, true), ('profissional', 'Profissional', 1, true), ('completo', 'Completo', 1, true)
ON CONFLICT ("Code", "Version") DO NOTHING;

ALTER TABLE "PlanFeatures" DROP CONSTRAINT IF EXISTS "PlanFeatures_FeatureKey_ck";
ALTER TABLE "PlanFeatures" ADD CONSTRAINT "PlanFeatures_FeatureKey_ck" CHECK (("FeatureKey" = ANY (ARRAY['external_documents'::text, 'scales'::text, 'longitudinal'::text, 'sharing'::text, 'own_room'::text, 'tiss'::text])));

INSERT INTO "PlanFeatures" ("PlanId", "FeatureKey")
SELECT p."Id", f."FeatureKey"
  FROM "Plans" p
  JOIN (VALUES
	('profissional', 'external_documents'), ('profissional', 'scales'), ('profissional', 'longitudinal'), ('profissional', 'sharing'),
	('completo', 'external_documents'), ('completo', 'scales'), ('completo', 'longitudinal'), ('completo', 'sharing'),
	('completo', 'own_room'), ('completo', 'tiss')
  ) AS f ("Code", "FeatureKey") ON f."Code" = p."Code"
 WHERE p."Version" = 1
ON CONFLICT ("PlanId", "FeatureKey") DO NOTHING;

CREATE TABLE IF NOT EXISTS "TrialClaims" (
	"Id" uuid PRIMARY KEY DEFAULT gen_random_uuid(),
	"CouncilType" text NOT NULL,
	"CouncilNumber" text NOT NULL,
	"CouncilState" text NOT NULL,
	"ProviderId" uuid NOT NULL,
	"ClaimedAt" timestamp with time zone DEFAULT now() NOT NULL,
	CONSTRAINT "TrialClaims_ProviderId_fkey" FOREIGN KEY ("ProviderId") REFERENCES "Providers"("Id") ON DELETE RESTRICT
);
CREATE UNIQUE INDEX IF NOT EXISTS "TrialClaims_Council_key" ON "TrialClaims" ("CouncilType", "CouncilNumber", "CouncilState");

COMMIT;
