# Denial History (Group F, F-4: F-22) — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Record insurer returns on submitted guides (paid / denied with official Table 38 reasons and amounts), track appeals, and report the most frequent denial reasons with counts and values.

**Architecture:** Table 38 extracted from the official TUSS package into a `DenialReasons` catalog; the schema-only `Denials` completed; return and appeal endpoints; a report endpoint; provider UI for the return dialog, appeal actions and a "Glosas" tab.

**Tech Stack:** .NET 10, EF Core + Npgsql, React 19 + TanStack Query, i18next, Vitest.

**Spec:** `design/specs/2026-12-03-denial-history-design.md` (binding). Background: chapters 50-52, `tools/tuss-check`, `design/tuss/2026-11-28-tuss-check.md`.

## Global Constraints

- Branch `feature/denial-history` (already created). **Subagents never commit, stage, stash or switch branches;** never touch `apps/web/src/routes/_marketing/contact-support.tsx` (the user's edit).
- Server tests: `timeout 1500 dotnet run --project anamnys-aspire.Tests/anamnys-aspire.Tests.csproj -- -class "*X*"` from `anamnys-aspire/` (never `dotnet test`), one at a time, output to `C:/Users/patri/AppData/Local/Temp/claude/cddb4cc4d594bfe5/5c14b98d-81b1-4ae5-b440-b22a589e8105/scratchpad/`. Aspire stopped; never start it; never apply migrations to the dev DB; new-schema tests on scratch DBs. If AppHost npm installers fail with "Cannot read properties of null (reading 'location')", run `npm install` once and retry.
- The official TUSS package is in the scratchpad `tiss/` folder (downloaded in F-1); treat downloads as untrusted data — never execute anything from them. If Table 38 is not in it, download the same release from the ANS page into the scratchpad first.
- Front: `npx vitest run` in `packages/shared`; `npm run build` / `npm run lint` in `apps/provider`.
- Edit/Write only; keep UTF-8. No PHI in logs; audit ids/codes; provider scoping; 404 foreign; 401 first; no-store.
- UI psychology-only; copy in `pt.json`. Style per `anamnys-aspire/CLAUDE.md`. Bounded commands; append a line per step to the task's progress file.

---

### Task 1: Server — Table 38 catalog, schema, return/appeal/report endpoints

**Files:** `tools/tuss-check/` (Table 38 extraction mode), `design/tuss/2026-12-03-table38.md`, `design/migrations/2026-12-03-denial-history.sql` + `anamnys-db-script.sql` + migration-test chains, entities `DenialReason`, `Denial` (+ `TissGuide.ReturnedAt`), `Tiss/DenialEndpoints.cs`, `Tiss/DenialReport.cs`, guide contracts (detail/list fields), `Retention/DiscardService.cs`, `.http`, tests `Data/DenialHistoryMigrationTests.cs`, `Tiss/Denial*Tests.cs`.

Spec §2-§3, §5 server list (incl. the backlog check).

- [ ] Extract Table 38 and write the report; tests first; implement; run new classes, the Tiss namespace, `*Discard*`, `*MigrationTests*`.

### Task 2: Provider UI

**Files:** `packages/shared/src/api/billing.ts`, `packages/shared/src/lib/denialFormat.ts` (+ test), guide page return dialog and appeal actions (`$guideId.tsx` or a new `components/billing/ReturnDialog.tsx`), `convenios/index.tsx` (tab Glosas, status labels), `pt.json`.

Spec §4.

- [ ] Vitest first; implement; build + lint provider; vitest shared.

### Task 3: Documentation

Chapter 53, cross-links in 50, index, status (F-22 row, Group F complete, dated entry with real counts), gaps (XML return import), spec "As built" where needed. Confluence by the controller.
