# F-72 Minimal session finance — design

Date: 2026-12-15. Backlog item F-72 (Notion, group H). Decisions by the user on 2026-12-15, answers 1/1/1/1.

Goal: the provider records what each session costs and whether it was paid, sees what is owed per patient and per month,
and every change lands in the appointment history. It is not an ERP: no expenses, cash flow, invoices (NFS-e), bank
reconciliation, partial payments or prepayments. All plans; no feature key.

## 1. Data

No new table. One migration, `design/migrations/2026-12-15-session-finance.sql`, appended to `anamnys-db-script.sql`.

- `Providers."DefaultSessionPriceCents" integer NULL`, check `>= 0`. Set in Settings.
- `Patients."SessionPriceCents" integer NULL`, check `>= 0`. Optional per-patient override.
- `Appointments` keeps `"PriceCentsSnapshot"` (already present, unused until now) and gains:
  - `"BillingType" text NULL`, check in (`particular`, `convenio`);
  - `"PaymentStatus" text NULL`, check in (`pending`, `paid`, `exempt`);
  - `"PaidOn" date NULL`;
  - `"PaymentMethod" text NULL`, check in (`pix`, `cash`, `card`, `transfer`);
  - `"ChargeNoShow" boolean NOT NULL DEFAULT false`.
  - Checks: `PaymentStatus` is null when `BillingType` is `convenio`; `PaidOn` and `PaymentMethod` are both set exactly
    when `PaymentStatus = 'paid'`.
- `AppointmentHistory."Action"` check gains `price_changed`, `payment_changed`, `billing_type_changed`; new nullable
  columns `"FromPriceCents"`, `"ToPriceCents"` (integer), `"FromPayment"`, `"ToPayment"` (text, a payment status),
  `"Detail"` (text, e.g. `pix 2026-12-15` or `particular→convenio`).

## 2. Rules

**Entering finance.** An appointment is a *billable session* when `Status = 'attended'`, or `Status = 'no_show'` and
`ChargeNoShow = true` with `BillingType = 'particular'`. Cancelled appointments never are.

**Filling on entry.** The first time an appointment becomes billable (marking it attended, or "Cobrar falta" on a
no-show), and `BillingType` is still null:
- `BillingType` = `convenio` when the patient has a `PatientPlans` row whose `ValidUntil` is null or not before the
  appointment date; otherwise `particular`. A no-show is always `particular` (insurers do not pay no-shows).
- Particular: `PriceCentsSnapshot` = patient `SessionPriceCents` ?? provider `DefaultSessionPriceCents` ?? null ("sem
  valor", the provider types it); `PaymentStatus = 'pending'`.
- Convenio: `PriceCentsSnapshot` stays null and `PaymentStatus` null; the state comes from the guide (below).

Leaving the billable state (undo attended, un-charge a no-show) keeps the columns; the session just drops out of every
finance view. Coming back reuses them. Changing the default or patient price never touches recorded sessions.

**Guide of a convenio session.** The `TissGuides` row of the same provider and patient with `SessionId` equal to the
appointment's `SessionId`; failing that, the one whose `ServiceDate` is the appointment's local date (practice zone). No
guide = "sem guia". Its status (`draft`, `ready`, `submitted`, `paid`, `denied`) is shown as is. Value shown = the guide's `UnitValue` ×
`Quantity` when set.

**Changes.** Price, billing type and payment changes are allowed only on billable sessions of a non-archived patient.
Switching to `convenio` clears payment fields; switching to `particular` fills price as above and sets `pending`. Each
change writes one `AppointmentHistory` row in the same transaction (§1 actions), actor `provider`.

## 3. API (`/api/phi`, provider-scoped, not a gated module: no `.RequiresFeature`)

- `GET` and `PUT /settings/session-price` `{ priceCents: int? }`.
- Patient create/update accept `sessionPriceCents: int?`; patient reads return it.
- `POST /appointments/{id}/charge-no-show` `{ charge: bool }`.
- `PUT /appointments/{id}/finance` `{ billingType?, priceCents?, paymentStatus?, paidOn?, paymentMethod? }` — one
  session. Validation errors as 400 with field errors, as elsewhere.
- `POST /finance/mark-paid` `{ appointmentIds: Guid[], paidOn, paymentMethod }` — bulk; all-or-nothing; every id must be a
  billable particular session of this provider, else 400 listing the bad ids.
- `GET /finance?month=YYYY-MM[&patientId=]` → totals `{ receivedCents, pendingCents, pendingAllCents, convenioOpenCount, convenioOpenCents }`,
  `pending` grouped by patient (patient id, name, total, sessions) and `convenioOpen` (sessions with guide status ≠ `paid`): both list
  ALL open sessions of any date (each keeps its date, so an unpaid session of an earlier month stays visible). Month = appointment local
  date in the practice zone and drives only the totals: `pendingCents` and `convenioOpenCount/Cents` count the sessions dated in the
  month, `pendingAllCents` every pending session, `receivedCents` the sessions paid with `PaidOn` in the month. `patientId` keeps all
  open sessions of that patient.
- `GET /finance/settled?month=YYYY-MM&status=paid|exempt[&patientId=]` → `{ month, status, totalCents, sessions }`, each session
  `{ appointmentId, patientId, patientName, startsAt, priceCents, paidOn, paymentMethod, archived }`. `paid`: particular sessions with
  `PaidOn` in the month (the same rows as `receivedCents`, so `totalCents` equals it for the same month without a patient filter),
  newest payment first. `exempt`: sessions with status exempt dated (practice zone) in the month, `paidOn`/`paymentMethod` null,
  `totalCents` a reference value. Missing or other `status`, or a bad month: 400. Archived patients are listed, flagged.
- `GET /finance/export?month=YYYY-MM` → CSV (UTF-8 with BOM, `;` separator, Brazilian decimal comma): date, patient,
  type, value, status, paid on, method, guide status.
- Appointment reads (calendar and details) gain `billingType`, `priceCents`, `paymentStatus`, `paidOn`, `paymentMethod`,
  `chargeNoShow`, `guideStatus`.
- PHI read logging (S-2): `GET /finance`, `GET /finance/settled` and the export log a read per patient listed, like other list reads; the export
  as an export.

## 4. Screens (provider app)

1. Settings: "Valor padrão da sessão" (R$).
2. Patient form: optional "Valor da sessão" (empty = default).
3. Appointment details modal, "Financeiro" block on billable sessions: particular — value (editable), type, status,
   "Marcar como paga" (asks date, default today, and method, default Pix), "Isentar", "Voltar para pendente"; convenio —
   guide status and a link to the guide. On a no-show: "Cobrar falta" / "Não cobrar".
4. Calendar card badge: green "pago", amber "a receber", grey "isento"; convenio shows the guide status.
5. New nav item "Financeiro" (below Convênios): month picker; three month totals; "A receber (todos os meses)" grouped by patient with
   checkboxes and "Marcar como pagas" (one date and method); "Convênio em aberto"; "Exportar CSV". The month picker sits above the totals; the lists have client-side filters by patient, kind (particular a receber / convênio em aberto / pagas / isentas) and session month. "Pagas" and "Isentas" list, read-only, the sessions paid (by payment date) or exempt (by session date) in the totals month ("Pagas em {mês}: valor"), hide the session-month filter, and keep the patient filter client-side.
6. Patient page: "Financeiro" card with all the patient's open sessions, of any month, and their total (same component, filtered; no month picker).

Money shown as `R$ 1.234,56`; input accepts `150`, `150,00`.

## 5. Tests

Server: filling on entry (default, patient override, no price, convenio by active plan, no-show always particular),
leaving and re-entering finance keeps values, guide matching (session id, then date), single-session changes and their
history rows in the same transaction, bulk mark-paid all-or-nothing, provider scoping (another provider's id = 404/400),
archived patient refused, month totals, CSV format, migration test. Shared Vitest: money parse/format and CSV-independent
total helpers.

## 6. Out of scope

Expenses, cash flow, NFS-e, bank reconciliation, partial payments, prepayments, copay on convenio (may come later),
receipts (F-69), dashboard summary (F-73).
