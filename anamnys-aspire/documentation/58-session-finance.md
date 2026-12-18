# Chapter 58: Session Finance (F-72)

The minimal money side of a session: what a session is worth, whether a particular session was paid, and what insurers still
owe. Last checked against the code on 2026-12-15 (branch `feature/session-finance`, not merged at the time of writing).
Design: `design/specs/2026-12-15-session-finance-design.md`. Not a ledger: no expenses, cash flow, NFS-e, bank
reconciliation, partial payments, prepayments or convênio copay (section "Limits").

Finance is in **every plan**: no feature key, no `.RequiresFeature`, and the routes are not in a gated module (the feature-gate
coverage test stays green).

## Data

Migration `design/migrations/2026-12-15-session-finance.sql` (run after `2026-12-13-plan-entitlements.sql`, idempotent,
mirrored in `anamnys-db-script.sql`; it must be applied to every persistent environment before the new server starts):

- `Providers.DefaultSessionPriceCents`, `Patients.SessionPriceCents` (integer cents, both nullable).
- `Appointments`: `BillingType` (`particular` | `convenio`), `PriceCentsSnapshot`, `PaymentStatus` (`pending` | `paid` |
  `exempt`), `PaidOn`, `PaymentMethod` (`pix` | `cash` | `card` | `transfer`), `ChargeNoShow`; check constraints keep a convênio
  session free of price and payment and a paid one complete.
- `AppointmentHistory`: actions `price_changed`, `payment_changed`, `billing_type_changed`, and the columns `FromPriceCents`,
  `ToPriceCents`, `FromPayment`, `ToPayment`, `Detail`.

## Rules

- **Billable session:** attended, or a no-show with `ChargeNoShow = true` (always particular). Cancelled never. Leaving the state
  (undo attended, "Não cobrar") keeps the columns; the session just drops out of every finance view.
- **Filling on entry** (first time only, while `BillingType` is null): convênio when the patient has a plan valid on the
  appointment date, else particular. Particular price = patient price, else provider default, else null ("sem valor": the provider
  types it). Changing a default or a patient price never touches recorded sessions.
- **Sessions attended before F-72** have no `BillingType` and are not in any finance view; they are filled on their first
  finance change.
- **Convênio session:** its TISS guide is matched by session id, then by service date among the guides tied to no session (same
  provider and patient; a guide of another session is never borrowed); the guide's
  status is shown as it is, and its value is `UnitValue x Quantity` in cents (a `long`: a TISS guide can pass R$ 21 million).
- **Month** = the appointment's local date in `America/Sao_Paulo`. "Received" counts sessions whose `PaidOn` is in the month. `pending` and `convenioOpen` list every open session of any date (an unpaid session of an earlier month stays visible, each with its date); `month` drives only the totals: `receivedCents`, `pendingCents` and `convenioOpenCount`/`convenioOpenCents` count the month, `pendingAllCents` counts every pending session. The CSV export stays month-scoped.
- Changes are refused on an archived patient (409 `archived`) and on a non-billable appointment (409 `not_billable`); reads are
  allowed. Undoing "realizada" (or un-charging a no-show) takes the session out of every sum while its history rows stay; it returns when the
  session becomes billable again. Price: 0 to R$ 100.000,00. A session cannot be marked paid without a price: single update is 400 on `priceCents`
  ("Informe o valor da sessão antes de marcar como paga.") unless the same request sets one, and the bulk action treats such an id as a bad id
  (the UI disables "Marcar como paga" and leaves a "sem valor" session unselectable). `paidOn` must be from 2000-01-01 to tomorrow in the
  practice zone (400 on `paidOn`, single and bulk); the bulk action takes at most 500 ids (400 on `appointmentIds`). `month` must be a year
  from 2000 to 2100. A paid no-show cannot be waived ("Não cobrar" is refused until the payment is undone); "Voltar para pendente"
  undoes a payment; switching to convênio clears price and payment. Every change writes one history row in the same transaction.

## Routes (`/api/phi`, provider session, 401 first, no-store)

| Route | What |
|---|---|
| `GET`/`PUT /settings/session-price` | default price `{ priceCents }` |
| `PUT /appointments/{id}/finance` | `{ billingType?, priceCents?, paymentStatus?, paidOn?, paymentMethod? }` for one session |
| `POST /appointments/{id}/charge-no-show` | `{ charge }`: "Cobrar falta" / "Não cobrar" |
| `POST /finance/mark-paid` | bulk, all-or-nothing, one date and method; 400 `appointmentIds` lists the bad ids |
| `GET /finance?month=YYYY-MM[&patientId=]` | month totals; all pending sessions of any date grouped by patient; all open convênio sessions |
| `GET /finance/settled?month=YYYY-MM&status=paid\|exempt[&patientId=]` | `{ month, status, totalCents, sessions[] }`: paid sessions by `PaidOn` in the month (sum equals `receivedCents`) or exempt sessions by session date (no `paidOn`/method); 400 for a bad month or status; one read logged per patient listed |
| `GET /finance/export?month=YYYY-MM` | CSV, UTF-8 with BOM, `;` separator, decimal comma, header `Data;Paciente;Tipo;Valor;Situação;Pago em;Forma;Guia` |

Patient create/update accept `sessionPriceCents` (the update is whole replacement: omitting it clears the price); the patient
detail returns it. Appointment list items carry `billingType`, `priceCents`, `paymentStatus`, `paidOn`, `paymentMethod`,
`chargeNoShow`, `guideStatus`, `guideId` (the matched guide) and `patientArchived` (read from the same list query, so the details modal does no extra patient read). Each pending group of `GET /finance` carries `archived`. The two finance reads log one read per patient listed (the export as an export); `GET /finance?patientId=` always logs one read of that patient, even with nothing listed. Documented in
`anamnys-aspire.Server.http`.

## Screens (provider app)

- **Configurações > Geral:** "Valor padrão da sessão" (`SessionPriceSection`).
- **Patient form:** optional "Valor da sessão" (empty = default). The form always sends the field, or an edit would clear the
  patient's price.
- **Appointment details, "Financeiro" block** (`components/finance/FinanceBlock.tsx`): on a particular session the value (edit),
  type (particular or convênio, both ways; not offered on a no-show), status, "Marcar como paga" (date, default today, and method, default Pix, in `PaymentDialog`), "Isentar", "Voltar para
  pendente"; on a convênio session the guide status and a link to the guide (`/convenios/$guideId`; the Convênios list when there is no guide); on a no-show "Cobrar falta" / "Não cobrar" (hidden
  once paid). An archived patient sees the block without actions.
- **Calendar card:** `FinanceBadge`: green "pago", amber "a receber", grey "isento"; convênio shows the guide status.
- **Nav "Financeiro" (`/financeiro`),** right below Convênios: month picker (current month by default; it drives the totals and the CSV), three month totals, "A receber (todos os meses)" with `pendingAllCents`,
  grouped by patient with checkboxes and "Marcar como pagas" (`PendingList`; an archived patient's group is read-only, marked "arquivado", with no checkboxes), "Convênio em aberto" with a link to
  `/convenios/$guideId`, "Exportar CSV de <mês>" (a plain link to the export route, same-origin cookie; the month is the totals month). The month picker sits above the totals ("Totais de ‹ mês ›", month written in the app language). Above the lists, client-side filters over the open items already loaded: Paciente, Situação (A receber particular / Convênio em aberto / Pagas / Isentas) and Mês da sessão; "Pagas" and "Isentas" replace the lists with the read-only sessions paid (by payment date) or exempt (by session date) in the totals month, hide Mês da sessão, and keep the patient filter client-side; with a patient or month filter the heading shows the filtered sum instead of `pendingAllCents`.
- **Patient page, tab "Financeiro" (with the health-plan card "Planos de saúde"; the safety plan moved to "Avaliação"), "Financeiro" card:** the same `PendingList` filtered to the patient, listing all of its open sessions of any month (no month picker).
- Money is shown as `R$ 1.234,56` (`lib/money.ts`: `formatBRL`, `parseBRL` accepts `150`, `150,00`, `1.234,56` and refuses
  negatives and junk). The appointment history lines word the three finance actions.

Receipt marking (Receita Saúde) and the payment comprovante built on top of this are chapter 60.

## Tests

Server: `Tests/Finance/*` (rules, service, endpoints) and `Tests/Data/SessionFinanceMigrationTests.cs`. Front: Vitest
`money.test.ts` and the finance cases of `accessLogFormat.test.ts`; provider build and lint. The screens were not exercised in a
browser at the time of writing.

## Limits

- No expenses, cash flow, NFS-e, bank reconciliation, partial payments, prepayments or convênio copay.
