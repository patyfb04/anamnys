# Chapter 60: Receita Saúde support and comprovante (F-69)

Helps a particular-session provider with the receipt the patient needs for the income-tax deduction, and gives the patient a
payment proof. Anamnys does **not** issue the fiscal receipt: the provider issues it in Receita Saúde (gov.br) and marks it here as
issued. Last checked against the code on 2026-12-17 (branch `feature/session-receipts`, not merged at the time of writing; the
screens were not exercised in a browser). Design: `design/specs/2026-12-17-session-receipts-design.md`. Builds on chapter 58.

## Data

- `Patients.Cpf`, `PayerName`, `PayerCpf`: 11 bare digits, optional; payer name and CPF are both set or both null (check
  constraints). Validation (`Finance/Cpf.cs`, mirrored by `packages/shared/src/lib/cpf.ts`): strip `.`, `-` and spaces, 11 digits,
  not all equal, both check digits valid; message "CPF inválido.".
- `Appointments.ReceiptIssuedOn`: only on particular + paid sessions. Leaving paid (or particular), or moving the payment date
  after the receipt date, clears it in the same transaction with a `receipt_cleared` history row.
- Discarding a patient also nulls `Cpf`, `PayerName` and `PayerCpf` (only the name and the disposal term remain).
- History actions: `receipt_issued` (detail = date), `receipt_cleared`, `comprovante_emailed`.
- Migration `design/migrations/2026-12-17-session-receipts.sql` (idempotent, also in `anamnys-db-script.sql`).

## Routes (`/api/phi`, provider session, `no-store`)

- `PUT /appointments/{id}/receipt` `{ issuedOn: "yyyy-MM-dd" | null }`: mark or clear; the date is between the payment date and
  tomorrow. `POST /finance/receipts/mark` `{ appointmentIds (<= 500), issuedOn }` -> `{ updated }`, all or nothing.
- `GET /finance/receipts?patientId=`: paid particular sessions without a receipt date, all of them, with the patient's and the
  payer's CPF (bare digits) and `archived`. `GET /patients/{id}/finance/paid?months=12`: the patient's paid sessions by payment
  date, with `receiptIssuedOn`.
- `POST /finance/comprovante` `{ appointmentIds }` (1-100, one patient, all particular + paid) -> `application/pdf`
  (`comprovante-yyyy-MM-dd.pdf`; footer "Comprovante de pagamento sem valor fiscal. Para dedução no Imposto de Renda, utilize o
  recibo emitido pelo Receita Saúde."; no signature, no number). `POST /finance/comprovante/email`: the same PDF attached, to the
  patient's `ContactEmail`; 400 `no_email`, 409 `archived` (an archived patient may download but not be e-mailed), 502
  `email_failed` (nothing logged as sent).
- `GET /dashboard`: `pending.receipts` (total, 5 oldest by payment date), counted in `counts.pendingTotal`.

## Screens (provider app)

- Patient form: "CPF" and a collapsible "Responsável pelo pagamento (opcional)"; masked input, check digits validated in the
  browser with the same message.
- Appointment details, "Financeiro" block, paid particular session: "Receita Saúde: não emitido [Marcar como emitido]" (date
  dialog, default today) or "Emitido em dd/mm/aaaa [Desfazer]", and "Comprovante" (`ComprovanteDialog`: "Baixar PDF", or "Enviar
  por e-mail" after a confirmation that names the address; disabled with "Cadastre o e-mail do paciente." when there is none).
  The PDF is fetched with the shared client (cookie included) and saved through a blob URL; the file name has the date only.
- Patient page, "Financeiro" tab, card "Pagas" (`PatientPaidCard`, last 12 months): checkbox rows with a "recibo emitido dd/mm" or
  "recibo a emitir" badge; "Comprovante" and "Marcar recibo como emitido" act on the selection.
- Financeiro page: Situação "Recibos a emitir" (also `/financeiro?situacao=recibos`; the month filter is hidden, the patient
  filter applies; `ReceiptsToIssue`): "CPF de quem pagou" (or "CPF do paciente") with a copy button, "CPF não cadastrado" linking
  to the patient, checkboxes and "Marcar como emitidos". Archived patients' rows have no checkbox.
- Dashboard "Pendências": block "Recibos a emitir" with "Ver todas" to that view.
- Appointment history lines for the three actions (`accessLogFormat`).

## Tests

Server: `Tests/Finance/CpfTests`, `ReceiptTests`, `ReceiptListTests`, `ComprovanteTests`, `Tests/Data/SessionReceiptsMigrationTests`,
the e-mail and dashboard tests. Front: Vitest `cpf.test.ts` and the receipt cases of `accessLogFormat.test.ts`; provider type
check and lint.

## Limits

- No fiscal receipt, no Receita Saúde integration, no e-mail to the payer, no receipt numbering.
