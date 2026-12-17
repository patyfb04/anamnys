-- F-72: minimal session finance (design/specs/2026-12-15-session-finance-design.md, section 1). Idempotent; all or nothing.
-- Run after 2026-12-13-plan-entitlements.sql.
-- Providers.DefaultSessionPriceCents and Patients.SessionPriceCents: the default price of a session and the optional
-- per-patient override, in cents (>= 0). Appointments.PriceCentsSnapshot (existing, unused until now) is the price recorded
-- for the session; BillingType, PaymentStatus, PaidOn, PaymentMethod and ChargeNoShow are new. A convenio session has no
-- payment status (its state comes from the guide); PaidOn and PaymentMethod are both set exactly when the status is paid.
-- AppointmentHistory: the action check gains price_changed, payment_changed and billing_type_changed, and the history gets
-- the from/to price in cents, the from/to payment status and a short detail (e.g. "pix 2026-12-15", "particular→convenio").
BEGIN;

ALTER TABLE "Providers" ADD COLUMN IF NOT EXISTS "DefaultSessionPriceCents" integer;
ALTER TABLE "Providers" DROP CONSTRAINT IF EXISTS "Providers_DefaultSessionPrice_ck";
ALTER TABLE "Providers" ADD CONSTRAINT "Providers_DefaultSessionPrice_ck" CHECK ((("DefaultSessionPriceCents" IS NULL) OR ("DefaultSessionPriceCents" >= 0)));

ALTER TABLE "Patients" ADD COLUMN IF NOT EXISTS "SessionPriceCents" integer;
ALTER TABLE "Patients" DROP CONSTRAINT IF EXISTS "Patients_SessionPrice_ck";
ALTER TABLE "Patients" ADD CONSTRAINT "Patients_SessionPrice_ck" CHECK ((("SessionPriceCents" IS NULL) OR ("SessionPriceCents" >= 0)));

ALTER TABLE "Appointments" ADD COLUMN IF NOT EXISTS "BillingType" text;
ALTER TABLE "Appointments" ADD COLUMN IF NOT EXISTS "PaymentStatus" text;
ALTER TABLE "Appointments" ADD COLUMN IF NOT EXISTS "PaidOn" date;
ALTER TABLE "Appointments" ADD COLUMN IF NOT EXISTS "PaymentMethod" text;
ALTER TABLE "Appointments" ADD COLUMN IF NOT EXISTS "ChargeNoShow" boolean DEFAULT false NOT NULL;

ALTER TABLE "Appointments" DROP CONSTRAINT IF EXISTS "Appointments_BillingType_ck";
ALTER TABLE "Appointments" ADD CONSTRAINT "Appointments_BillingType_ck" CHECK ((("BillingType" IS NULL) OR ("BillingType" = ANY (ARRAY['particular'::text, 'convenio'::text]))));
ALTER TABLE "Appointments" DROP CONSTRAINT IF EXISTS "Appointments_PaymentStatus_ck";
ALTER TABLE "Appointments" ADD CONSTRAINT "Appointments_PaymentStatus_ck" CHECK ((("PaymentStatus" IS NULL) OR ("PaymentStatus" = ANY (ARRAY['pending'::text, 'paid'::text, 'exempt'::text]))));
ALTER TABLE "Appointments" DROP CONSTRAINT IF EXISTS "Appointments_PaymentMethod_ck";
ALTER TABLE "Appointments" ADD CONSTRAINT "Appointments_PaymentMethod_ck" CHECK ((("PaymentMethod" IS NULL) OR ("PaymentMethod" = ANY (ARRAY['pix'::text, 'cash'::text, 'card'::text, 'transfer'::text]))));
ALTER TABLE "Appointments" DROP CONSTRAINT IF EXISTS "Appointments_ConvenioPayment_ck";
ALTER TABLE "Appointments" ADD CONSTRAINT "Appointments_ConvenioPayment_ck" CHECK ((("BillingType" IS DISTINCT FROM 'convenio'::text) OR ("PaymentStatus" IS NULL)));
ALTER TABLE "Appointments" DROP CONSTRAINT IF EXISTS "Appointments_Paid_ck";
ALTER TABLE "Appointments" ADD CONSTRAINT "Appointments_Paid_ck" CHECK ((("PaidOn" IS NOT NULL) = COALESCE(("PaymentStatus" = 'paid'::text), false)) AND (("PaymentMethod" IS NOT NULL) = COALESCE(("PaymentStatus" = 'paid'::text), false)));

ALTER TABLE "AppointmentHistory" DROP CONSTRAINT IF EXISTS "AppointmentHistory_Action_ck";
ALTER TABLE "AppointmentHistory" ADD CONSTRAINT "AppointmentHistory_Action_ck" CHECK (("Action" = ANY (ARRAY['created'::text, 'rescheduled'::text, 'cancelled'::text, 'attended'::text, 'no_show'::text, 'confirmed'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'block_cancelled'::text, 'status_changed'::text, 'price_changed'::text, 'payment_changed'::text, 'billing_type_changed'::text])));
ALTER TABLE "AppointmentHistory" ADD COLUMN IF NOT EXISTS "FromPriceCents" integer;
ALTER TABLE "AppointmentHistory" ADD COLUMN IF NOT EXISTS "ToPriceCents" integer;
ALTER TABLE "AppointmentHistory" ADD COLUMN IF NOT EXISTS "FromPayment" text;
ALTER TABLE "AppointmentHistory" ADD COLUMN IF NOT EXISTS "ToPayment" text;
ALTER TABLE "AppointmentHistory" ADD COLUMN IF NOT EXISTS "Detail" text;

COMMIT;
