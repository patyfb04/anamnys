# Insurer Authorizations (Group F, F-2: F-21) — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Authorizations per patient plan with computed balance, automatic link to guides, fixed-threshold alerts (bell, Convênios tab, patient page, calendar warning).

**Architecture:** Migration completes the schema-only `InsurerAuthorizations`; pure `AuthorizationRules`; endpoints under `/api/phi`; the F-1 draft step and guide PUT link guides; a daily job inserts deduplicated bell notices; provider UI in the patient plans card, a new Convênios tab, the guide form and the calendar.

**Tech Stack:** .NET 10, EF Core + Npgsql, React 19 + TanStack Query, i18next, Vitest.

**Spec:** `design/specs/2026-12-02-insurer-authorizations-design.md` (binding). Background: chapter 50.

## Global Constraints

- Branch `feature/insurer-authorizations` (already created from develop). **Subagents never commit, stage, stash or switch branches;** nothing is committed before the user has seen the changes.
- Server tests: `timeout 1500 dotnet run --project anamnys-aspire.Tests/anamnys-aspire.Tests.csproj -- -class "*X*"` from `anamnys-aspire/` (never `dotnet test`), one process at a time, output to a file in `C:/Users/patri/AppData/Local/Temp/claude/cddb4cc4d594bfe5/5c14b98d-81b1-4ae5-b440-b22a589e8105/scratchpad/`. Aspire stopped; never start it. New-schema tests on scratch DBs; never apply migrations to the dev DB (the controller does, with the user's OK). If AppHost npm installers fail with "Cannot read properties of null (reading 'location')", run `npm install` once in `anamnys-aspire/` and retry.
- Front: `npx vitest run` in `packages/shared`; `npm run build` / `npm run lint` in `apps/provider`.
- Edit/Write only; keep UTF-8. No PHI in logs; audit ids only; provider scoping; 404 foreign; 401 first; no-store.
- Thresholds verbatim: alerta when balance ≤ 2 or ≤ 15 days to the end of validity; encerrada when balance = 0 or validity ended.
- UI is psychology-only (no CREFITO mention); copy in `pt.json`. Code style per `anamnys-aspire/CLAUDE.md`.
- Keep every command bounded and append a line per step to the task's progress file (previous agents stalled).

---

### Task 1: Server — schema, rules, endpoints, guide link

**Files:** `design/migrations/2026-12-02-insurer-authorizations.sql` + `anamnys-db-script.sql` + migration-test chains; entity `InsurerAuthorization` + mapping; `Tiss/AuthorizationRules.cs`; `Tiss/AuthorizationEndpoints.cs`; changes in `Tiss/GuideDrafts.cs`, `Tiss/GuideEndpoints.cs`, `Tiss/GuideRules.cs`, contracts; `Retention/DiscardService.cs` (count); `.http`; tests `anamnys-aspire.Tests/Data/InsurerAuthorizationsMigrationTests.cs`, `anamnys-aspire.Tests/Tiss/Authorization*Tests.cs`.

Spec §2 and §3 (all but the daily job and the bell list). Interfaces produced: JSON shapes documented in the `.http` file (authorization: `id, patientPlanId, insurerName, procedureCode, number, authorizationDate, sessionsAuthorized, performed, balance, validFrom, validUntil, status, note`; forecast: `warnings[]` with `code`, `authorizationId`, `appointmentId?`, `validUntil?`, `balance?`); guide detail gains `authorizationId`, `authorizationBalance`.

- [ ] Tests first (spec §5 server items except job), then implement; run the new classes, `*Tiss*`, `*TissGuidesMigrationTests*`, `*Discard*`.

### Task 2: Server — daily job and bell notices

**Files:** `Tiss/AuthorizationAlertJob.cs` (scheduler pattern of the existing daily jobs), `Notifications/ProviderNotifications.cs` (new subject type, opens the patient page), tests.

Spec §2 Notifications and §3 Daily job; backlog check from spec §5.

- [ ] Tests first; implement; run new classes and `*Notification*`.

### Task 3: Provider UI

**Files:** `packages/shared/src/api/billing.ts` (authorizations, forecast), `packages/shared/src/lib/authorizationFormat.ts` (+ test: status badge, balance text, forecast messages), `apps/provider/src/components/billing/PatientPlansCard.tsx` + new `AuthorizationsDialog.tsx`, `apps/provider/src/routes/_app/convenios/index.tsx` (tab Autorizações), `$guideId.tsx` (authorization select, read-only number/date when linked), calendar appointment form (forecast warnings), bell item rendering, `pt.json`.

Spec §4.

- [ ] Vitest first; implement; build + lint provider; vitest shared.

### Task 4: Documentation

Chapter 50 new section (or chapter 51), index, status (F-21 row, dated entry with real test counts), gaps, spec updated where the build differs. Confluence by the controller.
