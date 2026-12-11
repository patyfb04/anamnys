# PHI Read Logging and Appointment History S-2 — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Record who read which patient data (grouped in 15-minute windows) and every appointment change, and show both to the provider on the patient record and in the appointment panel.

**Architecture:** Endpoint metadata (`LogsRead` / `NoReadLog`) on every `/api/phi` route plus one endpoint filter that upserts `AccessLogs` after a 2xx; a coverage test keeps every route declared. Appointment mutations add an `AppointmentHistory` row in the same `SaveChanges`. Two read endpoints feed a record tab and a panel section.

**Tech Stack:** .NET 10 minimal APIs (endpoint filters, endpoint metadata), EF Core + Npgsql (raw upsert), React 19 + TanStack Query, i18next, Vitest.

**Spec:** `design/specs/2026-12-06-phi-read-logging-design.md` (binding). Background: `design/specs/2026-09-05-keycloak-implementation-design.md` §2 (groups, `AccessLogs` for staff), chapters on the calendar, series and confirmations in `documentation/`, `Retention/DiscardService.cs`.

## Global Constraints

- Work ONLY in the git worktree `C:/git-repos/anamnys-s2` (branch `feature/phi-read-logging`, from `develop` c07061c). Never touch `C:/git-repos/anamnys` (it holds the uncommitted F-47a under user test). **Subagents never commit, stage, stash or switch branches.**
- Server tests: `timeout 1500 dotnet run --project anamnys-aspire.Tests/anamnys-aspire.Tests.csproj --artifacts-path C:/Users/patri/AppData/Local/Temp/claude/cddb4cc4d594bfe5/5c14b98d-81b1-4ae5-b440-b22a589e8105/scratchpad/art-s2 -- -class "*X*"` from `C:/git-repos/anamnys-s2/anamnys-aspire/` (never `dotnet test`), one at a time, output to the scratchpad. Pure tests (no database, no AppHost) run any time. Tests that need the test database or the test AppHost must not run while the user's Aspire is up (it is up now for the F-47a browser test): write them, make them compile, and list them as "pending run" in the report; the controller runs them later. Never stop or start Aspire, never apply migrations to the dev DB.
- Front: run `npm install` once at `C:/git-repos/anamnys-s2/anamnys-aspire` before the first front command.
- Front: `npx vitest run` in `packages/shared`; `npm run build` / `npm run lint` in `apps/provider`.
- No content in the log: ids, kinds, counts, times only. No free text in `AppointmentHistory`. No PHI in application logs.
- Provider scoping on every query; 404 for foreign; 401 first; `no-store`. A read-log write failure never changes the response; appointment history commits or rolls back with its change.
- Resource kinds (exact): `record`, `note`, `transcript`, `marks`, `document`, `external_document`, `facts`, `intake`, `scales`, `analysis`, `quotes`, `speech_markers`, `timeline`, `attendance`, `plans`, `authorizations`, `guide`, `consent`, `dossier`, `excerpt`, `integrity`, `share`, `export`. `NoReadLog` reasons: `list`, `settings`, `catalog`, `own_profile`, `access_log`.
- Appointment actions (exact): `created`, `rescheduled`, `cancelled`, `attended`, `no_show`, `confirmed`, `series_created`, `series_split`, `series_ended`, `block_cancelled`, `status_changed` (a status change no other action names, e.g. back to `scheduled`). Actor types: `provider`, `patient`, `system`.
- Edit/Write only; keep UTF-8 and each file's line endings. UI psychology-only; copy in `pt.json`. Style per `anamnys-aspire/CLAUDE.md`. Bounded commands; append a line per step to the task's progress file in `.superpowers/sdd/2026-12-06-phi-read-logging/`.

---

### Task 1: Server — schema, read logging filter, route coverage, access-log endpoint

**Files:**
- Create: `anamnys-aspire.Server/AccessLog/ReadLogMetadata.cs` (`LogsReadAttribute`/metadata record, `NoReadLog`, extension methods `.LogsRead(string resource)` and `.NoReadLog(string reason)`), `ReadLogFilter.cs` (endpoint filter + `http.ReadOf(Guid patientId, Guid? resourceId)`), `AccessLogWriter.cs` (upsert), `AccessLogQueries.cs`, `AccessLogEndpoints.cs`, `AccessLogContracts.cs`; `Data/Entities/AppointmentHistoryEntry.cs` (+ DbContext mapping, `AccessLog` entity new columns); `design/migrations/2026-12-06-phi-read-logging.sql`.
- Modify: `anamnys-db-script.sql` and the migration-test chains; every `/api/phi` endpoint file listed by `grep -rn "MapGet(\|MapPost(" anamnys-aspire.Server` (add `.LogsRead(...)` / `.NoReadLog(...)`, and `http.ReadOf(...)` where the patient is not a route value); the `/api/phi` group gets the filter; `Retention/DiscardService.cs` only if the cascade does not cover both tables; `anamnys-aspire.Server.http`; endpoint registration in `Program.cs`.
- Test: `Tests/AccessLog/ReadLogCoverageTests.cs`, `ReadLogFilterTests.cs`, `AccessLogQueriesTests.cs`, `AccessLogEndpointsTests.cs`; `Tests/Data/PhiReadLoggingMigrationTests.cs`; addition to `DiscardServiceTests`.

**Interfaces (produced, used by Tasks 2-3):**
- `AppointmentHistoryEntry` entity and `db.AppointmentHistory` set (columns per spec §3).
- `GET /api/phi/patients/{patientId}/access-log?from=&to=&page=` → `{ items: [{ kind: "read" | "appointment", resource, resourceId, actorType, count, firstAt, lastAt, action, fromStartsAt, toStartsAt, fromStatus, toStatus, appointmentId }], page, hasMore }` (fields not applicable to a kind are null; newest first by `lastAt`/`at`; 50 per page; default last 90 days).
- `GET /api/phi/appointments/{appointmentId}/history` → `{ items: [{ actorType, action, fromStartsAt, toStartsAt, fromStatus, toStatus, at }] }` (oldest first).

- [ ] **Step 1:** Migration per spec §3 (both tables: `AccessLogs` new columns, unique index with `NULLS NOT DISTINCT`, check on `Resource`, composite FK to `Patients` with cascade; `AppointmentHistory` with checks on `ActorType` and `Action`, cascade from `Patients`) + entities + script + migration test; run `*PhiReadLoggingMigrationTests*`.
- [ ] **Step 2:** Tests first for `AccessLogWriter` (first read inserts Count 1; second in the same 15-minute window increments Count and LastAt; a read in the next window inserts; different resourceId/actor/patient → separate rows) and the filter (2xx writes; 4xx/5xx do not; anonymous does not; writer throwing leaves the response unchanged and logs a code; `LogsRead` route with no patient known logs a warning). Implement until green.
- [ ] **Step 3:** Coverage test: enumerate `EndpointDataSource` endpoints whose route starts with `/api/phi`; every GET and every POST in an explicit allowlist of content-returning POSTs (download links, PDF/receipt generation — find them by reading the endpoint files) must carry exactly one of `LogsRead` / `NoReadLog`; the failure message lists the offending routes. Then annotate every route (record the route → kind mapping table in the task report) and add `http.ReadOf` where needed until the coverage test and the filter tests pass.
- [ ] **Step 4:** `AccessLogQueries` + endpoints + discard assertion (both tables emptied for the discarded patient) with tests: merge order, paging (`hasMore`), period filter, provider scoping, 404 foreign patient/appointment, 401 first, `no-store`; both routes `.NoReadLog("access_log")`. Update `.http`.
- [ ] **Step 5:** Run the new classes, then `*Discard*`, `*MigrationTests*`, `*PatientRecord*`, `*Note*Endpoint*`, `*SpeechMarkerEndpoints*`; record counts in the progress file.

### Task 2: Server — appointment history in every mutation path

**Files:** Create `anamnys-aspire.Server/Appointments/AppointmentHistoryLog.cs` (`static void Add(AnamnysDbContext db, Appointment appointment, string actorType, string action, DateTimeOffset? fromStartsAt, DateTimeOffset? toStartsAt, string? fromStatus, string? toStatus)`, plus a series overload with `SeriesId`). Modify `Appointments/Appointments.cs` (`CreateWithReasonsAsync`, `UpdateWithReasonsAsync`, `SetStatusAsync`, `CancelByProviderAsync`, `ApplyAttendedAsync`), `Notifications/AppointmentConfirmations.cs` (`ConfirmAsync`: actor `patient`), `Appointments/Series/SeriesService.cs` (`CreateAsync`, `SplitAsync`, `EndAsync`), `SeriesGenerator.cs` / `SeriesExtensionJob.cs` (generated occurrences: actor `system`, action `created`), `Availability/Blocks.cs` (`CreateAsync` cancellations: `block_cancelled`), and any other writer of `Appointment.StartsAt` or `Appointment.Status` found by `grep -rn "StartsAt =\|\.Status =" anamnys-aspire.Server` (e.g. `NotificationWorkerSteps.cs`, `ProviderNotifications.cs`, `Excerpts`, `Scales/ScaleRecording.cs` — log only real appointment changes; list each site and its ruling in the report).

**Interfaces:** consumes `AppointmentHistoryEntry` from Task 1.

- [ ] **Step 1:** Tests first, one per path (`Tests/Appointments/AppointmentHistoryTests.cs`): the row exists after the change with the right actor, action and from/to values; a reschedule records old and new start; a status change records old and new status; a failing save (e.g. conflict outcome) leaves no history row; generated series occurrences are `system`; token confirmation is `patient`.
- [ ] **Step 2:** Implement the helper and the calls before each existing `SaveChanges`; run `*AppointmentHistory*`, then `*Appointment*`, `*Series*`, `*Confirmation*`, `*Block*`, `*AccessLog*`; record counts.

### Task 3: Provider UI

**Files:** `packages/shared/src/api/` (access-log client + query keys), `packages/shared/src/lib/accessLogFormat.ts` (+ `.test.ts`: one sentence per entry kind/action/resource, pt-BR dates and times, "3 vezes, 14:02–14:10", actor wording "Você" / "Paciente" / "Sistema"), patient record tab "Acessos" (period filter, paging "Carregar mais", item links to the note/document when present), appointment panel section "Histórico", `pt.json`.

**Interfaces:** consumes the two endpoints of Task 1. Wording per spec §7 examples.

- [ ] **Step 1:** Vitest first for `accessLogFormat`; implement; `npx vitest run` green.
- [ ] **Step 2:** Tab and panel section; invalidate the appointment history query after any appointment mutation the panel performs; provider build + lint.

### Task 4: Documentation

Chapter 55 `documentation/55-access-log-and-appointment-history.md` (what is logged and not, grouping, route metadata and the coverage test, how to declare a new route, history actions per path, endpoints, UI, retention/discard, limits), cross-links from the calendar/series/confirmation chapters and from the Keycloak design note on `AccessLogs`; index; status (S-2 done entry with real test counts); gaps (strike the "PHI read logging" item; add: export of the log, patient-portal view in phase 2, break-glass endpoints still absent); spec "As built" where reality differs. Notion by the controller (not Confluence, user 2026-12-06).
