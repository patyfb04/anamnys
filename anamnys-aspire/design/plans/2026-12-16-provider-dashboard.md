# F-73 Provider dashboard Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Replace the placeholder `/dashboard` with a read-only "Painel": counters, today's schedule and pending lists, fed by one endpoint `GET /api/phi/dashboard`.

**Architecture:** One server module `anamnys-aspire.Server/Dashboard/` (contracts, query, endpoint) that reuses existing rules (note-list predicates, finance pending sum, `AuthorizationRules`, safety-plan overdue rule, `Entitlements`, room settings). One provider route `apps/provider/src/routes/_app/dashboard.tsx` with small components under `apps/provider/src/components/dashboard/`, and a shared API module `packages/shared/src/api/dashboard.ts`.

**Tech Stack:** .NET 10 minimal API, EF Core + Npgsql, xUnit v3 (run through `dotnet run`, never `dotnet test`); React 19, TanStack Query/Router, i18next.

**Spec:** `anamnys-aspire/design/specs/2026-12-16-provider-dashboard-design.md` — read it first; it is binding.

## Global Constraints

- Route: `GET /api/phi/dashboard`, in the `/api/phi` group; `Cache-Control: no-store`; declares read-log metadata so `ReadLogCoverageTests` passes; logs one `"record"` read per distinct patient in the response (same helper/mechanism the finance routes use).
- Every query filters by the authenticated provider id and skips discarded patients (`DiscardedAt != null`). Archived patients are listed.
- Lists: at most 5 items plus the true `total`. `authorizations` and `denials` are `null` when the provider lacks the `tiss` key; `ownRoom` requires the `own_room` key AND the provider's "offer own room" setting AND modality `online`.
- Response JSON names exactly as in spec §1 (`counts.notesToReview`, `counts.notesFailed`, `counts.receivableCents`, `today[]`, `pending.safetyPlans|authorizations|denials` with `total` and `items`).
- `receivableCents` equals finance `totals.pendingAllCents` for the same data; `notesToReview`/`notesFailed` use the note list's `pending`/`failed` predicates (`Notes/NoteList.cs`) — share them, do not copy them.
- "Today" and "overdue" use the practice zone `AvailabilityTime.Provider`.
- UI strings only in `packages/shared/src/lib/i18n/locales/pt.json` under `dashboard.*` (keep the file's line endings).
- Tests: `cd anamnys-aspire && timeout 1500 dotnet run --project anamnys-aspire.Tests/anamnys-aspire.Tests.csproj -- -class "*Dashboard*"`. Aspire must be stopped (shared Postgres volume); never run two test runs at once. Test naming `<Method>_<Conditions>_<Outcome>`, AAA comments.
- Never commit (the controller commits after the user sees the work). No subagents.
- No new NuGet/npm packages. No repository pattern, no AutoMapper, no exceptions for business errors.

---

### Task 1: Server — `GET /api/phi/dashboard`

**Files:**
- Create: `anamnys-aspire.Server/Dashboard/DashboardContracts.cs`, `DashboardQueries.cs`, `DashboardEndpoints.cs`
- Modify: `anamnys-aspire.Server/PhiApi.cs` (map the endpoints like the finance ones), `Notes/NoteList.cs` (expose the pending/failed predicates for reuse), `Finance/FinanceQueries.cs` (add `PendingAllCentsAsync`), `anamnys-aspire.Server.http`
- Test: `anamnys-aspire.Tests/Dashboard/DashboardQueriesTests.cs`, `DashboardEndpointTests.cs` (reuse seeding helpers such as `Finance/FinanceSeed.cs` and the existing fixtures; follow `Finance/FinanceQueriesTests.cs` and `Finance/FinanceEndpointTests.cs` for structure)

**Interfaces:**
- Produces (JSON, consumed by Task 2):

```csharp
public sealed record DashboardView(DashboardCounts Counts, IReadOnlyList<DashboardAppointment> Today, DashboardPending Pending);
public sealed record DashboardCounts(int NotesToReview, int NotesFailed, long ReceivableCents);
public sealed record DashboardAppointment(Guid AppointmentId, Guid PatientId, string PatientName, DateTimeOffset StartsAt,
    DateTimeOffset EndsAt, string Status, string Modality, bool OwnRoom);
public sealed record DashboardList<T>(int Total, IReadOnlyList<T> Items);
public sealed record DashboardPending(DashboardList<DashboardSafetyPlan> SafetyPlans,
    DashboardList<DashboardAuthorization>? Authorizations, DashboardList<DashboardDenial>? Denials);
public sealed record DashboardSafetyPlan(Guid PatientId, string PatientName, DateOnly ReviewOn);
public sealed record DashboardAuthorization(Guid AuthorizationId, Guid PatientId, string PatientName, string Status, int Balance, DateOnly ValidUntil);
public sealed record DashboardDenial(Guid GuideId, Guid PatientId, string PatientName, DateOnly ServiceDate, decimal Amount);
```

- `FinanceQueries.PendingAllCentsAsync(AnamnysDbContext db, Guid providerId, CancellationToken ct) : Task<long>` — the sum `GetAsync` reports as `pendingAllCents` (particular, pending, open billable sessions, any month); refactor `GetAsync` to use the same code path or prove equality in a test.
- `DashboardQueries.GetAsync(AnamnysDbContext db, BillingOptions billing, Guid providerId, DateTimeOffset now, CancellationToken ct) : Task<DashboardView>`; `DashboardQueries.PatientsOf(DashboardView view) : IReadOnlyCollection<Guid>`.

Rules (spec §1, verbatim intent):
- today: start on today's practice-zone date (`AvailabilityTime.DayStart(today)` .. `DayStart(today+1)`), status not `cancelled`, ordered by start then id.
- safetyPlans: current plan = signed (`SignedAt != null`) and `SupersededAt == null`, `ReviewOn < today`; same rule as the safety-plan `ReviewOverdue`; order `ReviewOn` asc.
- authorizations: status from `AuthorizationRules.Status(AuthorizationRules.Balance(authorized, performed), validUntil, today)` with `performed` counted as in `Tiss/AuthorizationAlertJob.RunOnceAsync`; keep `Alert` and `Closed`; order Closed first then `ValidUntil` asc.
- denials: `Denial.AppealStatus == Denial.None && ResolvedAt == null`, grouped by `GuideId` (sum `Amount`), joined to the guide's `PatientId`/`ServiceDate`; order `ServiceDate` desc.
- Entitlements via `Entitlements.ResolveAsync(db, billing, providerId, now, ct)`; feature key constants from `FeatureKeys`.
- Room setting: read it the way `OwnRoom/RoomService.GetSettingsAsync` does.

- [ ] **Step 1:** Write the failing tests listed in spec §3 "Server" (queries test class for counts/today/lists/cap/entitlements; endpoint test class for read logging, `no-store` and 401). Seed through the existing helpers.
- [ ] **Step 2:** Run `-class "*Dashboard*"`; expect compile failure / FAIL.
- [ ] **Step 3:** Implement contracts, `PendingAllCentsAsync`, the shared note predicates, `DashboardQueries`, `DashboardEndpoints` (mirror `FinanceEndpoints` for provider id resolution, `NoStore`, read-log metadata and `LogReadsAsync`-style logging; if that helper is private, move it to a shared internal place rather than copying it).
- [ ] **Step 4:** Run `-class "*Dashboard*"` then `-class "*Finance*" -class "*ReadLog*" -class "*Note*"`; all PASS.
- [ ] **Step 5:** Add the `.http` entry. Write the report; do not commit.

### Task 2: Provider UI — the Painel page

**Files:**
- Create: `packages/shared/src/api/dashboard.ts` (types mirroring Task 1 in camelCase, `dashboardApi.get()`, `useDashboard()` with query key `["dashboard"]`), `apps/provider/src/components/dashboard/CounterCards.tsx`, `TodaySchedule.tsx`, `PendingBlocks.tsx`, `dashboardUi.ts` (greeting by practice-zone hour 05–12 "bom dia", 12–18 "boa tarde", else "boa noite"; room-window check: now ≥ start − 15 min and now ≤ end + 30 min)
- Modify: `apps/provider/src/routes/_app/dashboard.tsx` (replace placeholder), `apps/provider/src/routes/_app/note-editor/index.tsx` (optional `status` search param `pending|signed|failed|all` seeding the filter), `packages/shared/src/lib/i18n/locales/pt.json` (`dashboard.*`, keep existing `dashboard.greeting` users working or update them)
- Docs: `documentation/59-provider-dashboard.md` (+ index entry wherever chapters are listed), `design/status/2026-10-15-implementation-status.md` (F-73 row + dated log line, "not merged"), `design/gaps/2026-10-03-patient-flows-gaps.md` only if a gap is found

**Interfaces:**
- Consumes: `GET /api/phi/dashboard` JSON from Task 1.

Screen (spec §2): greeting + date written out; three counter links (`/note-editor?status=pending`, `/note-editor?status=failed` muted at 0, `/financeiro` with `formatBRL`); shortcuts "Nova consulta" (`AppointmentFormModal` as used in `routes/_app/calendar.tsx`), "Novo paciente" (`PatientFormModal` as in `routes/_app/patients/index.tsx`), "Sessão ao vivo" (`/live-session`); "Agenda de hoje" with "Ver agenda" (`/calendar?view=day&date=<today>`), rows linking there, status badge `calendar.status.*`, modality icon as on `AppointmentCard`, "Entrar na sala" link `/live-session` with search `{ patientId, appointmentId, method: "room" }` when `ownRoom` and in window; "Pendências" blocks (safety plans → `/patients/$patientId?tab=avaliacao`; authorizations → `/convenios?tab=autorizacoes`; denials → `/convenios/$guideId`; "Ver todas (N)" to `/convenios?tab=autorizacoes` / `/convenios?tab=glosas` when total > 5; safety plans show the total in the heading, no "Ver todas"); empty texts "Nenhuma consulta hoje." and "Nada pendente."; loading/error like `financeiro.tsx`.

- [ ] **Step 1:** Implement the shared API module and the components; replace the route.
- [ ] **Step 2:** `npx tsc -b --noEmit` and `npx eslint <changed files>` in `apps/provider`; `npx vitest run` in `packages/shared` if shared code changed. All clean.
- [ ] **Step 3:** Docs as listed. Write the report; do not commit.
