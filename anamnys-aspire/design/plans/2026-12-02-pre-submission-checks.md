# Pre-Submission Checks (Group F, F-3: F-20) — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Per-insurer rules (duration, session limits, authorization, CID, documents) checked on each guide, shown as dismissible warnings before a guide becomes ready.

**Architecture:** New `InsurerRules` table and the schema-only `DenialFlags` (dismissals with a fingerprint of the checked inputs); pure `GuideChecks`; rules endpoints; guide detail/list/ready/batch extended; provider UI for rules, warnings, badges and the batch summary.

**Tech Stack:** .NET 10, EF Core + Npgsql, React 19 + TanStack Query, i18next, Vitest.

**Spec:** `design/specs/2026-12-02-pre-submission-checks-design.md` (binding). Background: chapters 50, 51.

## Global Constraints

- Branch `feature/pre-submission-checks` (already created). **Subagents never commit, stage, stash or switch branches;** nothing is committed before the user has seen the changes.
- Server tests: `timeout 1500 dotnet run --project anamnys-aspire.Tests/anamnys-aspire.Tests.csproj -- -class "*X*"` from `anamnys-aspire/` (never `dotnet test`), one process at a time, output to a file in `C:/Users/patri/AppData/Local/Temp/claude/cddb4cc4d594bfe5/5c14b98d-81b1-4ae5-b440-b22a589e8105/scratchpad/`. Aspire stopped; never start it; never apply migrations to the dev DB (controller does, with the user's OK); new-schema tests on scratch DBs. If AppHost npm installers fail with "Cannot read properties of null (reading 'location')", run `npm install` once in `anamnys-aspire/` and retry.
- Front: `npx vitest run` in `packages/shared`; `npm run build` / `npm run lint` in `apps/provider`.
- Edit/Write only; keep UTF-8. No PHI in logs or flags; audit ids/keys only; provider scoping; 404 foreign; 401 first; no-store.
- Warnings never block; acknowledgement records dismissals tied to a fingerprint; any change of the checked inputs or of the rule re-raises.
- UI is psychology-only (no CREFITO mention); copy in `pt.json`. Code style per `anamnys-aspire/CLAUDE.md`.
- Keep commands bounded; append a line per step to the task's progress file.

---

### Task 1: Server — schema, checks, rules endpoints, ready/batch integration

**Files:** `design/migrations/2026-12-02-pre-submission-checks.sql` + `anamnys-db-script.sql` + migration-test chains; entities `InsurerRule`, `DenialFlag` (+ mapping); `Tiss/GuideChecks.cs` (pure) and fingerprint; `Tiss/InsurerRuleEndpoints.cs`; changes in `Tiss/GuideEndpoints.cs` (detail/list warnings, ready acknowledgement), `Tiss/BatchService.cs` / batch contracts (count); `.http`; tests `Data/PreSubmissionChecksMigrationTests.cs`, `Tiss/GuideChecksTests.cs`, `Tiss/InsurerRuleEndpointTests.cs`, ready-flow tests.

Spec §2-§3 and §5 server list (including the backlog check).

- [ ] Tests first; implement; run new classes, the Tiss namespace, `*Authorization*`, `*Discard*`, `*TissGuidesMigrationTests*`.

### Task 2: Provider UI

**Files:** `packages/shared/src/api/billing.ts` (rules, warnings, ready acknowledgement), `packages/shared/src/lib/checkFormat.ts` (+ test), settings insurer "Regras" dialog (next to the price table), `$guideId.tsx` (warnings + "Ciente, marcar como pronta"), `convenios/index.tsx` (badges, batch summary), `pt.json`.

Spec §4.

- [ ] Vitest first; implement; build + lint provider; vitest shared.

### Task 3: Documentation

Chapter 52, cross-links in 50/51, index, status (F-20 row, dated entry with real test counts), gaps, spec "As built" where the build differs. Confluence by the controller.
