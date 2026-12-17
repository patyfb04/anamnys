# Minimal Session Finance F-72 — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Each attended (or charged no-show) session carries a price, a billing type and a payment state; the provider marks sessions paid one by one or in bulk, sees a monthly "A receber" view and exports CSV; every change lands in `AppointmentHistory`.

**Architecture:** New columns only (spec §1). A `Finance/` server module: `SessionFinance` (pure rules: fill on entry, guide matching, money), `FinanceService` (EF changes + history rows in one transaction), `FinanceEndpoints` (single-session change, charge no-show, bulk mark-paid, month view, CSV, session price setting). The existing attended/no-show transition in `Appointments/Appointments.cs` calls the fill-on-entry rule. Provider app: finance block in the appointment modal, calendar badge, `/financeiro` page, patient card, settings and patient form fields.

**Tech Stack:** .NET 10 minimal APIs, EF Core + Npgsql, xUnit v3 + FluentAssertions; React 19 + TanStack Query, i18next, Vitest.

**Spec:** `design/specs/2026-12-15-session-finance-design.md` (binding). Patterns to copy: `Appointments/AppointmentHistoryLog.cs` (history rows), `Appointments/AppointmentEndpoints.cs` + `AppointmentContracts.cs` (routes, validation, 404 for another provider's id), `Tiss/GuideDrafts.cs` (session ↔ guide), `Tests/Appointments/AppointmentHistoryTests.cs` and `Tests/Data/*MigrationTests.cs` (test shapes), `AccessLog/ReadLog*` (read logging metadata), `apps/provider/src/routes/_app/convenios/index.tsx` (list page with tabs), `packages/shared/src/api/*.ts` (client + query keys).

## Global Constraints

- Repository `C:/git-repos/anamnys`, branch `feature/session-finance`. **Subagents never commit, stage, stash or switch branches.**
- **Only one test run at a time on this machine.** Before any `dotnet run --project anamnys-aspire.Tests`, check that no other `anamnys-aspire.Tests`/`dcp` process and no test containers are alive; never kill `dcp` while its Postgres containers run. Aspire may be running for the user: if a test run needs it stopped, stop and report instead of stopping it.
- Server tests: `timeout 1500 dotnet run --project anamnys-aspire.Tests/anamnys-aspire.Tests.csproj -- -class "*X*"` from `anamnys-aspire/` (never `dotnet test`). Never apply migrations to the dev DB; DB tests needing the new columns on the dev DB: write them, make them compile, report "pending run".
- Front: `npx vitest run` in `packages/shared`; `npm run build` and `npm run lint` in `apps/provider` (bare `npx vite build` first if `src/routeTree.gen.ts` is missing).
- Values exact: `BillingType` ∈ `particular`, `convenio`; `PaymentStatus` ∈ `pending`, `paid`, `exempt`; `PaymentMethod` ∈ `pix`, `cash`, `card`, `transfer`; history actions `price_changed`, `payment_changed`, `billing_type_changed`. Money in integer cents; guide value = `UnitValue × Quantity` converted to cents.
- Month = appointment local date in the practice zone (`America/Sao_Paulo`, the existing practice-zone helper). "Received" = sessions with `PaidOn` in the month.
- CSV exact: UTF-8 with BOM, `;` separator, decimal comma, header `Data;Paciente;Tipo;Valor;Situação;Pago em;Forma;Guia`.
- All plans: no `RequiresFeature`; finance routes are not in a gated module (the feature-gate coverage test must stay green). PHI read logging on the finance reads as spec §3. Provider scoping everywhere; 401 first; no PHI in logs. Archived patient: changes refused (reads allowed).
- Style per `anamnys-aspire/CLAUDE.md`. Keep each file's encoding and line endings. Never touch `apps/web/src/routes/_marketing/contact-support.tsx` or `packages/shared/src/assets/*.png`.

---

### Task 1: Server — data, rules, single-session changes, history

**Files:**
- Create: `design/migrations/2026-12-15-session-finance.sql`; `anamnys-aspire.Server/Finance/SessionFinance.cs`, `FinanceService.cs`, `FinanceContracts.cs`, `FinanceEndpoints.cs`.
- Modify: `anamnys-db-script.sql` (append between banners); migration test chains (append the new file); entities `Provider`, `Patient`, `Appointment`, `AppointmentHistory` + their mappings in `AnamnysDbContext`; `Appointments/Appointments.cs` (on transition to `attended`: call the fill rule); `Appointments/AppointmentContracts.cs` (appointment reads gain `billingType`, `priceCents`, `paymentStatus`, `paidOn`, `paymentMethod`, `chargeNoShow`, `guideStatus`); `Patients/*` create/update/read (`sessionPriceCents`); `PhiApi.cs` (`MapFinanceEndpoints`); `anamnys-aspire.Server.http`.
- Test: `anamnys-aspire.Tests/Finance/SessionFinanceTests.cs` (pure), `FinanceServiceTests.cs`, `FinanceEndpointTests.cs`; `Tests/Data/SessionFinanceMigrationTests.cs`.

**Interfaces (produced):**
- `SessionFinance.IsBillable(Appointment a)` → bool (spec §2).
- `SessionFinance.FillOnEntry(Appointment a, int? patientPriceCents, int? providerDefaultCents, bool hasActivePlan)` — sets `BillingType`, `PriceCentsSnapshot`, `PaymentStatus` only when `BillingType` is null.
- `SessionFinance.MatchGuide(Appointment a, IReadOnlyList<TissGuide> patientGuides, TimeZoneInfo zone)` → `TissGuide?` (session id first, then local date).
- `SessionFinance.GuideCents(TissGuide g)` → `int?`.
- `FinanceService.ChargeNoShowAsync(db, providerId, appointmentId, bool charge, now, ct)`, `FinanceService.UpdateAsync(db, providerId, appointmentId, FinanceUpdate update, now, ct)` → `FinanceResult` (`Ok`, `NotFound`, `NotBillable`, `Archived`, `Invalid(errors)`); every change writes its `AppointmentHistory` row in the same `SaveChanges`.
- Routes: `GET`/`PUT /api/phi/settings/session-price` (`{ priceCents: int? }`); `POST /api/phi/appointments/{id}/charge-no-show` `{ charge }`; `PUT /api/phi/appointments/{id}/finance` `{ billingType?, priceCents?, paymentStatus?, paidOn?, paymentMethod? }`.

- [ ] **Step 1:** Migration per spec §1 (columns, checks, history action check widened with drop-if-exists + add, new history columns). Entities, mappings, script, chains, `SessionFinanceMigrationTests` (old chain vs bootstrap agree, re-run no-op, checks reject `convenio` + `paid`, `paid` without `PaidOn`). Run `*SessionFinanceMigrationTests*` and `*MigrationTests*`.
- [ ] **Step 2:** `SessionFinanceTests` first: billable cases (attended; no-show only with `ChargeNoShow` and particular; cancelled never); fill on entry (patient price wins, default next, null → "sem valor" with `pending`; active plan → `convenio` with null price/status; no-show always `particular`; already filled → untouched); guide match by session id, then by local date, none → null; `GuideCents` (12.5 × 2 → 2500). Implement `SessionFinance`.
- [ ] **Step 3:** `FinanceServiceTests` first: attended transition fills (through `Appointments`), undo attended keeps columns and `IsBillable` false, re-attend reuses them; price change writes `price_changed` with from/to cents; mark paid requires `paidOn` + `paymentMethod` and writes `payment_changed` with `Detail` `pix 2026-12-15`; exempt and back to pending; type switch to `convenio` clears payment and writes `billing_type_changed`; switch back fills price and `pending`; not billable → `NotBillable`; archived patient → `Archived`; another provider's appointment → `NotFound`. Implement `FinanceService` and the hook in `Appointments.cs`.
- [ ] **Step 4:** Endpoints + contracts + `.http` + `FinanceEndpointTests` (401 without cookie; 404 other provider; 400 with field errors for `paid` without date/method, negative price, unknown method; 200 bodies; settings price round trip; patient `sessionPriceCents` round trip; appointment read carries the new fields). Run `*Finance*`, `*Appointment*`, `*Patient*`, `*ReadLog*`, `*FeatureGate*`.

### Task 2: Server — month view, bulk mark-paid, CSV

**Files:**
- Create: `anamnys-aspire.Server/Finance/FinanceQueries.cs`, `FinanceCsv.cs`.
- Modify: `Finance/FinanceEndpoints.cs`, `FinanceContracts.cs`, `FinanceService.cs` (bulk), `anamnys-aspire.Server.http`.
- Test: `anamnys-aspire.Tests/Finance/FinanceQueriesTests.cs`, `FinanceCsvTests.cs` (pure), `FinanceBulkTests.cs`; extend `FinanceEndpointTests.cs`.

**Interfaces:**
- Consumes Task 1: `SessionFinance.*`, `FinanceService`, the columns.
- Produces: `POST /api/phi/finance/mark-paid` `{ appointmentIds, paidOn, paymentMethod }` → 200 `{ updated }` or 400 `{ errors: { appointmentIds: [...bad ids] } }`, all-or-nothing, one `payment_changed` row per session; `GET /api/phi/finance?month=YYYY-MM[&patientId=]` → `{ month, totals: { receivedCents, pendingCents, convenioOpenCount, convenioOpenCents }, pending: [{ patientId, patientName, totalCents, sessions: [{ appointmentId, startsAt, priceCents, isNoShow }] }], convenioOpen: [{ appointmentId, patientId, patientName, startsAt, guideId?, guideStatus?, valueCents? }] }`; `GET /api/phi/finance/export?month=YYYY-MM` → `text/csv` (`financeiro-YYYY-MM.csv`).

- [ ] **Step 1:** `FinanceCsvTests` first (BOM, header exact, `1234,56`, `;` inside a name quoted, dates `dd/MM/yyyy`, Portuguese labels for type/status/method/guide status). Implement `FinanceCsv`.
- [ ] **Step 2:** `FinanceQueriesTests` first: month boundaries in the practice zone (a session at 23:30 local on the last day belongs to that month); received counts by `PaidOn`; pending grouped by patient sorted by name, sessions by date; sessions with null price listed with `priceCents` null and excluded from totals; convenio open = guide missing or status ≠ `paid`; `patientId` filter; non-billable and cancelled excluded; another provider's data never appears. Implement `FinanceQueries`.
- [ ] **Step 3:** `FinanceBulkTests` first (all valid → all paid + history rows; one id of another provider, not billable, convenio or archived → 400 listing it and nothing changes). Implement.
- [ ] **Step 4:** Endpoints, read logging (finance view and export log one read per patient listed; the export with the export reason the coverage test accepts), `.http`, endpoint tests (401, month validation 400, CSV content type and file name). Run `*Finance*`, `*ReadLog*`, `*FeatureGate*`.

### Task 3: Provider UI and documentation

**Files:**
- Create: `packages/shared/src/api/finance.ts` (client + hooks; keys `["finance", month, patientId?]`, invalidate them and the appointment queries after any change); `packages/shared/src/lib/money.ts` + `money.test.ts` (`formatBRL(cents)` → `R$ 1.234,56`, `parseBRL(text)` accepting `150`, `150,00`, `1.234,56`, rejecting negatives and junk → null); `apps/provider/src/components/finance/FinanceBlock.tsx` (appointment modal block), `PaymentDialog.tsx` (date default today, method default Pix; used single and bulk), `PendingList.tsx` (grouped, checkboxes, bulk action; used by the page and the patient card), `FinanceBadge.tsx`; `apps/provider/src/routes/_app/financeiro.tsx`.
- Modify: `AppointmentDetailsModal.tsx` (block; "Cobrar falta"/"Não cobrar" on no-show), calendar card (`FinanceBadge`), nav (item "Financeiro" below "Convênios"), patient page (card with `PendingList` filtered), patient form (`Valor da sessão`), settings page (`Valor padrão da sessão`), `pt.json` (`finance.*`).
- Docs: `documentation/58-session-finance.md` (what, rules, routes, screens, tests, limits), `00-index.md`, status file entry, gaps section "Financeiro", Notion is done by the controller.

- [ ] **Step 1:** Vitest first for `money.ts`; implement; green.
- [ ] **Step 2:** API client + hooks; settings and patient form fields; appointment block, payment dialog, badge.
- [ ] **Step 3:** `/financeiro` page (month picker defaulting to the current month, three totals, "A receber" with bulk "Marcar como pagas", "Convênio em aberto" with guide link to `/convenios/$guideId`, "Exportar CSV" downloading the export route); patient card. Provider build + lint green; shared Vitest green.
- [ ] **Step 4:** Docs (English, like the other chapters; keep CRLF where present).
