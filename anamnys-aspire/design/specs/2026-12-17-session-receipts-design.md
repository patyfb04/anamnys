# F-69 Receita Saúde support and payment comprovante — design

Date: 2026-12-17. Backlog item F-69 ("Recibo de sessão"). Approved in chat on 2026-12-17 (option C; download or e-mail;
generated on demand, not stored; data/rules and screens approved).

**Why the scope changed.** Since 2025-01-01 a health professional who works as a natural person (psicólogo, fisioterapeuta)
must issue receipts through the Receita Federal's **Receita Saúde**; only those count for the patient's IRPF deduction, and
from IRPF 2026 the Receita cross-checks almost every declared medical expense. Receita Saúde has no public API. So Anamnys
does **not** issue fiscal receipts: it (1) prepares and tracks the Receita Saúde issuance and (2) produces an optional
**comprovante de pagamento without fiscal value**. Clinics/companies (PJ) issue NFS-e — out of scope.

Builds on F-72 (session finance, `documentation/58-session-finance.md`, spec `2026-12-15-session-finance-design.md`).

## 1. Data (migration `design/migrations/2026-12-17-session-receipts.sql`, idempotent, also appended to `anamnys-db-script.sql`)

- `Patients."Cpf"` text null — 11 digits only (stored without punctuation), check `^[0-9]{11}$`.
- `Patients."PayerName"` text null (max 200), `Patients."PayerCpf"` text null (11 digits, same check); check: both null or both set.
- `Appointments."ReceiptIssuedOn"` date null — the day the provider issued the Receita Saúde receipt for this session.
  Check: null unless `PaymentStatus = 'paid'` and `BillingType = 'particular'`.
- `AppointmentHistory` actions: `receipt_issued`, `receipt_cleared` (with the date in `Detail` or the existing date columns,
  following how F-72 stores `payment_changed`), and `comprovante_emailed` (no PHI in `Detail`; recipient not stored).
- Every migration-test chain gets the new file (as F-72 did).

CPF validation (server and UI): 11 digits after stripping `.`/`-`/spaces, not all equal digits, both check digits valid.
API accepts formatted or bare; stores bare; returns bare; UI shows `000.000.000-00`.

## 2. Rules

- Patient create/update carries `cpf`, `payerName`, `payerCpf` (whole replacement like the rest of the patient update; the
  UI always sends them). Invalid CPF → 400 field error "CPF inválido.".
- Marking a receipt: only a particular, paid session; date between the session's `PaidOn` … today+1 (practice zone);
  default today. Clearing: sets null. If a session leaves `paid` (F-72 back to pending/exempt, or type to convênio), its
  `ReceiptIssuedOn` is cleared in the same transaction and a `receipt_cleared` history row is written.
- Archived patient: read-only (409 `{code:"archived"}`), as in F-72.
- "Recibos a emitir" = particular, paid, `ReceiptIssuedOn` null, patient not discarded; any month; ordered by `PaidOn`, then
  start. Archived patients listed read-only.
- Comprovante: 1–100 appointment ids, all of one patient, all particular and paid, all the provider's; otherwise 400.
  Content: provider name, council type/number/UF (if set), patient full name, payer name and CPF (if set, formatted) or the
  patient's CPF (if set), table of sessions (date, value, payment method, paid on), total, "<PracticeCity or empty>, <today
  written out>", footer exactly: "Comprovante de pagamento sem valor fiscal. Para dedução no Imposto de Renda, utilize o
  recibo emitido pelo Receita Saúde." No signature line, no number. Built with QuestPDF like the other PDFs.
  File name `comprovante-<yyyy-MM-dd>.pdf` (date of generation; no name in the file name).
- E-mail: to the patient's `ContactEmail` only (400 `{code:"no_email"}` without one); subject "Comprovante de pagamento";
  body neutral (no clinical words), PDF attached. `IEmailSender` gains attachment support (Resend `attachments` base64,
  Mailpit equivalent). A send writes one `comprovante_emailed` history row per session.
- Read logging: the comprovante download/e-mail and the receipts list log one `"record"` read per patient, through the
  shared bulk read-log helper (`BulkReadLog`). New routes declare read-log metadata.

## 3. API (`/api/phi`, provider realm, `no-store`)

- `PUT /appointments/{id}/receipt` body `{ "issuedOn": "YYYY-MM-DD" | null }` → 200 appointment finance view / 400 / 404 / 409.
- `POST /finance/receipts/mark` body `{ "appointmentIds": [...], "issuedOn": "YYYY-MM-DD" }` (≤ 500) → `{ updated }`.
- `GET /finance/receipts?patientId=` → `{ total, sessions: [{ appointmentId, patientId, patientName, startsAt, priceCents,
  paidOn, paymentMethod, patientCpf, payerName, payerCpf, archived }] }` (all of them; no cap — it is a to-do list).
- `GET /patients/{id}/finance/paid?months=12` → the patient's paid particular sessions of the last N months (1–36, default
  12), newest first, each with `receiptIssuedOn`.
- `POST /finance/comprovante` body `{ "appointmentIds": [...] }` → `application/pdf`.
- `POST /finance/comprovante/email` body `{ "appointmentIds": [...] }` → 204 / 400 (`no_email`, bad ids) / 502 on send failure
  (`{code:"email_failed"}`; nothing logged as sent).
- Appointment list/detail finance fields gain `receiptIssuedOn`; patient detail gains `cpf`, `payerName`, `payerCpf`.
- `GET /dashboard`: `pending.receipts` `{ total, items (5 oldest by PaidOn): [{ appointmentId, patientId, patientName, paidOn,
  priceCents }] }`, counted in `counts.pendingTotal`.

## 4. Screens

1. Patient form: "CPF" next to the session price; collapsible "Responsável pelo pagamento (opcional)" with name and CPF;
   masked input, client-side check-digit validation with the same message.
2. Appointment details, Financeiro block (paid particular): "Receita Saúde: não emitido [Marcar como emitido]" (date
   picker defaulting today) or "Emitido em dd/mm/aaaa [Desfazer]"; button "Comprovante" → small dialog "Baixar PDF" /
   "Enviar por e-mail" (disabled with hint "Cadastre o e-mail do paciente." when none).
3. Patient Financeiro tab: new card "Pagas" (last 12 months): checkbox rows with date, value, method and a badge "recibo
   emitido dd/mm" or "recibo a emitir"; actions for the selection: "Comprovante" (same dialog) and "Marcar recibo como
   emitido" (date dialog).
4. Financeiro page: Situação gains "Recibos a emitir" (all months; patient filter applies; month filter hidden): rows with
   patient, date, value, method, "CPF de quem pagou" / "CPF do paciente" each with a copy button; patient without CPF shows
   "CPF não cadastrado" linking to the patient's edit; checkboxes + "Marcar como emitidos".
5. E-mail confirmation dialog: "O comprovante contém dados de saúde e será enviado como anexo para <email>. Enviar?";
   success toast "Comprovante enviado."; failure toast "Não foi possível enviar o e-mail.".
6. Dashboard: Pendências block "Recibos a emitir" (total, 5 oldest, "Ver todos" → `/financeiro?situacao=recibos`; the
   Financeiro page accepts that search param to preselect the view).
7. Appointment history lines for the three new actions (shared `accessLogFormat`).

## 5. Tests

Server: CPF validator (valid, wrong digit, all-equal, formatted input); patient create/update/detail with CPF and payer
(both-or-none); receipt mark/clear rules (not paid → 400, convênio → 400, archived → 409, date bounds, history rows);
leaving paid clears the receipt; bulk mark; receipts list (scoping, discarded excluded, archived flagged, order);
patient paid list (months window, order); comprovante (validation of ids, mixed patients 400, PDF bytes non-empty and the
footer text present via a text extraction or content-stream check as existing PDF tests do); e-mail (attachment passed to
the sender fake, `no_email`, failure → 502 and no history row); read logging; dashboard `receipts` block and pendingTotal.
Front: CPF validator in `packages/shared/src/lib/cpf.ts` with Vitest; provider build and lint.

## 6. Docs

Chapter `documentation/60-receita-saude-and-comprovante.md`, index, status, `.http`, chapter 58 cross-reference, Notion
(F-69 rewritten to this scope and ticked).
