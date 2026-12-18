# F-69 Receita Saúde support and comprovante Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Track Receita Saúde receipt issuance per paid particular session, list what still needs a receipt, and generate (download or e-mail) a non-fiscal payment comprovante PDF.

**Architecture:** Extends F-72's `anamnys-aspire.Server/Finance/` module (rules, endpoints, queries) plus patient fields; a new `Finance/ComprovantePdf.cs` (QuestPDF) and attachment support in `Email/Email.cs`; provider UI in `apps/provider/src/components/finance/` and existing patient/appointment/financeiro/dashboard screens.

**Tech Stack:** .NET 10 minimal API, EF Core + Npgsql, QuestPDF, xUnit v3 (via `dotnet run`); React 19, TanStack Query/Router, i18next, Vitest (shared).

**Spec:** `anamnys-aspire/design/specs/2026-12-17-session-receipts-design.md` — binding; read it whole.

## Global Constraints

- Every query filters by the authenticated provider id; discarded patients skipped; archived patients read-only (409 `{code:"archived"}`).
- CPF: stored as 11 bare digits; validation = strip `.`/`-`/spaces, 11 digits, not all equal, both check digits valid; error message "CPF inválido.". Payer name and CPF both null or both set.
- `ReceiptIssuedOn` only on particular + paid sessions; leaving paid (or particular) clears it in the same transaction with a `receipt_cleared` history row.
- Comprovante: 1–100 ids, one patient, all particular + paid; footer exactly "Comprovante de pagamento sem valor fiscal. Para dedução no Imposto de Renda, utilize o recibo emitido pelo Receita Saúde."; no signature, no number; file name `comprovante-<yyyy-MM-dd>.pdf`.
- E-mail: patient `ContactEmail` only; subject "Comprovante de pagamento"; neutral body; PDF attached; failure → 502 `{code:"email_failed"}` and no `comprovante_emailed` rows.
- New `/api/phi` routes: `no-store`, read-log metadata, one `"record"` read per patient through `BulkReadLog`.
- Migration `design/migrations/2026-12-17-session-receipts.sql`, idempotent, appended to `anamnys-db-script.sql`, added to every migration-test chain (as F-72 did with `2026-12-15-session-finance.sql`, incl. `PhiReadLoggingMigrationTests`). Do not apply it to the dev DB (the controller asks the user).
- UI strings only in `packages/shared/src/lib/i18n/locales/pt.json` (keep line endings). No new packages.
- Tests: `cd anamnys-aspire && timeout 1500 dotnet run --project anamnys-aspire.Tests/anamnys-aspire.Tests.csproj -- -class "<pattern>" 2>&1 | tail -30`, foreground, one run at a time, never in the background, never `dotnet test`. If a run hits the timeout, stop and report BLOCKED. Aspire stays stopped.
- Never commit; no subagents. Code style per CLAUDE.md (AAA comments, `<Method>_<Conditions>_<Outcome>`).

---

### Task 1: Data, CPF and receipt marking (server)

**Files:** migration + `anamnys-db-script.sql`; `Data/Entities/Patient.cs`, `Appointment.cs`, `AppointmentHistoryEntry.cs` (+ DbContext config); `Patients/*` (contracts, create/update/detail); new `Finance/Cpf.cs`; `Finance/FinanceService.cs`, `FinanceEndpoints.cs`, `FinanceContracts.cs`, `Appointments/AppointmentHistoryLog.cs`, appointment list/detail contract (`receiptIssuedOn`); migration-test chains; `.http`.
**Tests:** `anamnys-aspire.Tests/Finance/CpfTests.cs`, `ReceiptTests.cs` (service + endpoints), `Data/SessionReceiptsMigrationTests.cs`, patient tests for the new fields.

Spec §1, §2 (patient fields, marking/clearing rules, auto-clear on leaving paid), §3 `PUT /appointments/{id}/receipt`, `POST /finance/receipts/mark`, appointment/patient field additions.

- [ ] Write failing tests (CPF validator cases; patient fields round-trip and both-or-none; mark/clear rules incl. 400s, 409 archived, date bounds PaidOn..today+1, history rows; auto-clear when F-72 update moves paid→pending/exempt or particular→convênio; bulk mark ≤500; migration test).
- [ ] Run `-class "*Cpf*" -class "*Receipt*"` → FAIL.
- [ ] Implement.
- [ ] Run `-class "*Cpf*" -class "*Receipt*" -class "*Finance*" -class "*Patient*" -class "*Migration*" -class "*ReadLog*"` → PASS.
- [ ] Report to `task-1-report.md`.

### Task 2: Lists, comprovante PDF, e-mail, dashboard block (server)

**Files:** `Finance/FinanceQueries.cs` (receipts list, patient paid list), new `Finance/ComprovantePdf.cs`, `Finance/FinanceEndpoints.cs`, `Email/Email.cs` (`EmailMessage` gains optional attachments; Resend and Mailpit senders send them), `Dashboard/*` (`pending.receipts`, `pendingTotal`), `.http`.
**Tests:** `Finance/ReceiptListTests.cs`, `ComprovanteTests.cs`, e-mail attachment test with the existing fake sender (find how other tests fake `IEmailSender`), `Dashboard/*` update.

Spec §2 (list rules, comprovante, e-mail), §3 `GET /finance/receipts`, `GET /patients/{id}/finance/paid`, `POST /finance/comprovante`, `POST /finance/comprovante/email`, dashboard `pending.receipts`.

- [ ] Failing tests; run `-class "*Receipt*" -class "*Comprovante*" -class "*Dashboard*"` → FAIL.
- [ ] Implement.
- [ ] Run `-class "*Receipt*" -class "*Comprovante*" -class "*Dashboard*" -class "*Finance*" -class "*Email*" -class "*ReadLog*"` → PASS.
- [ ] Report to `task-2-report.md`.

### Task 3: Provider UI and docs

**Files:** `packages/shared/src/lib/cpf.ts` + `cpf.test.ts`; `packages/shared/src/api/finance.ts`, `patients` API types, `dashboard.ts`, `accessLogFormat` (3 history lines), `pt.json`; provider: `components/patients/PatientFormModal.tsx`, `components/finance/FinanceBlock.tsx` (+ new `ComprovanteDialog.tsx`, `ReceiptDateDialog.tsx`), `components/finance/PatientFinanceCard.tsx` or a new `PatientPaidCard.tsx` in the patient Financeiro tab, `routes/_app/financeiro.tsx` (+ `situacao` search param, "Recibos a emitir" view with copy buttons), `components/dashboard/PendingBlocks.tsx`; docs: `documentation/60-receita-saude-and-comprovante.md`, index, chapter 58 cross-ref, status file (F-69 row + dated line "not merged").

Spec §4 screens 1–7.

- [ ] Implement; Vitest for `cpf.ts`.
- [ ] `timeout 300 npx tsc -b --noEmit` + eslint (apps/provider), `npx vitest run` (packages/shared) → clean.
- [ ] Docs. Report to `task-3-report.md`.
