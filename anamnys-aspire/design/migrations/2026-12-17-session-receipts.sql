-- F-69: Receita Saude support and payment comprovante (design/specs/2026-12-17-session-receipts-design.md, section 1). Idempotent; all or nothing.
-- Run after 2026-12-15-session-finance.sql.
-- Patients."Cpf" is the patient's CPF and Patients."PayerName"/"PayerCpf" the person who pays when it is not the patient: CPFs are
-- stored as 11 bare digits; the payer name and CPF are both null or both set. Appointments."ReceiptIssuedOn" is the day the
-- provider issued the Receita Saude receipt for the session; it exists only on a paid particular session.
-- AppointmentHistory: the action check gains receipt_issued, receipt_cleared and comprovante_emailed.
BEGIN;

ALTER TABLE "Patients" ADD COLUMN IF NOT EXISTS "Cpf" text;
ALTER TABLE "Patients" ADD COLUMN IF NOT EXISTS "PayerName" text;
ALTER TABLE "Patients" ADD COLUMN IF NOT EXISTS "PayerCpf" text;
ALTER TABLE "Patients" DROP CONSTRAINT IF EXISTS "Patients_Cpf_ck";
ALTER TABLE "Patients" ADD CONSTRAINT "Patients_Cpf_ck" CHECK ((("Cpf" IS NULL) OR ("Cpf" ~ '^[0-9]{11}$'::text)));
ALTER TABLE "Patients" DROP CONSTRAINT IF EXISTS "Patients_PayerCpf_ck";
ALTER TABLE "Patients" ADD CONSTRAINT "Patients_PayerCpf_ck" CHECK ((("PayerCpf" IS NULL) OR ("PayerCpf" ~ '^[0-9]{11}$'::text)));
ALTER TABLE "Patients" DROP CONSTRAINT IF EXISTS "Patients_PayerName_ck";
ALTER TABLE "Patients" ADD CONSTRAINT "Patients_PayerName_ck" CHECK ((("PayerName" IS NULL) OR (char_length("PayerName") <= 200)));
ALTER TABLE "Patients" DROP CONSTRAINT IF EXISTS "Patients_Payer_ck";
ALTER TABLE "Patients" ADD CONSTRAINT "Patients_Payer_ck" CHECK ((("PayerName" IS NULL) = ("PayerCpf" IS NULL)));

ALTER TABLE "Appointments" ADD COLUMN IF NOT EXISTS "ReceiptIssuedOn" date;
ALTER TABLE "Appointments" DROP CONSTRAINT IF EXISTS "Appointments_Receipt_ck";
ALTER TABLE "Appointments" ADD CONSTRAINT "Appointments_Receipt_ck" CHECK ((("ReceiptIssuedOn" IS NULL) OR COALESCE((("PaymentStatus" = 'paid'::text) AND ("BillingType" = 'particular'::text)), false)));

ALTER TABLE "AppointmentHistory" DROP CONSTRAINT IF EXISTS "AppointmentHistory_Action_ck";
ALTER TABLE "AppointmentHistory" ADD CONSTRAINT "AppointmentHistory_Action_ck" CHECK (("Action" = ANY (ARRAY['created'::text, 'rescheduled'::text, 'cancelled'::text, 'attended'::text, 'no_show'::text, 'confirmed'::text, 'series_created'::text, 'series_split'::text, 'series_ended'::text, 'block_cancelled'::text, 'status_changed'::text, 'price_changed'::text, 'payment_changed'::text, 'billing_type_changed'::text, 'receipt_issued'::text, 'receipt_cleared'::text, 'comprovante_emailed'::text])));

COMMIT;
