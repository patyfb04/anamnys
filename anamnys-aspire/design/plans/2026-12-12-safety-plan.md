# Safety Plan F-65 (lean) — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Let the provider write, sign, revise and print a five-section safety plan per patient, with no AI path touching it.

**Architecture:** One table `SafetyPlans` (versions with status draft/signed/superseded) owned by a `SafetyPlans/` server module (service + endpoints under `/api/phi`), a PDF rendered on request with QuestPDF, and one block in the patient record's "Resumo" tab.

**Tech Stack:** .NET 10 minimal APIs, EF Core + Npgsql, QuestPDF, xUnit + FluentAssertions; React 19 + TanStack Query, i18next, Vitest.

**Spec:** `design/specs/2026-12-12-safety-plan-design.md` (binding). Patterns to copy: `Intake/` (draft lifecycle, archived patient, endpoints, tests with a scene helper), `Documents/DocumentPdf.cs` (QuestPDF layout), `AccessLog/` (`LogsRead`, `ReadLogKinds.Resources`, coverage test), `Retention/DiscardService.cs`.

## Global Constraints

- Repository `C:/git-repos/anamnys`, branch `feature/safety-plan`. **Subagents never commit, stage, stash or switch branches.**
- Server tests: `timeout 1500 dotnet run --project anamnys-aspire.Tests/anamnys-aspire.Tests.csproj -- -class "*X*"` from `anamnys-aspire/` (never `dotnet test`), output redirected to a file in the scratchpad `C:/Users/patri/AppData/Local/Temp/claude/cddb4cc4d594bfe5/5c14b98d-81b1-4ae5-b440-b22a589e8105/scratchpad/`. Aspire is stopped. The test AppHost uses the dev database volume: tests that need the new table pass only after the controller applies the migration to the dev DB — write them, make them compile, run the pure ones, and report the DB ones as "pending run". Never start/stop Aspire, never apply migrations yourself.
- Front: `npx vitest run` in `packages/shared`; `npm run build` and `npm run lint` in `apps/provider` (if `src/routeTree.gen.ts` is missing run a bare `npx vite build` there first).
- Status values exact: `draft`, `signed`, `superseded`. Read-log resource kind exact: `safety_plan`. Errors exact: `409 draft_exists`, `409 no_draft`, `422` with keys `reviewOn`, `sections`, `contacts`, `warningSigns`, `copingStrategies`, `meansRestriction`.
- Limits: each text section at most 4,000 characters; at most 20 contacts; each contact needs a non-empty `name`.
- Suggested contacts for a first plan, in order: `{ name: "CVV", phone: "188", note: "Centro de Valorização da Vida, 24 horas" }`, `{ name: "SAMU", phone: "192", note: null }`, `{ name: "CAPS de referência", phone: null, note: null }`.
- No AI, dossier, export, sharing, search, analysis or quotes code may read `SafetyPlans`. No PHI in logs. Provider scoping on every query; 404 for another provider's patient; 401 first; `no-store`.
- Copy in `pt.json`, psychology wording, no colours or words of risk level. Style per `anamnys-aspire/CLAUDE.md` (tests `<Method>_<Conditions>_<Outcome>`, Arrange/Act/Assert comments, primary constructors, CancellationToken everywhere). Edit/Write only; keep each file's encoding and line endings.

---

### Task 1: Server — table, module, endpoints, PDF, discard

**Files:**
- Create: `design/migrations/2026-12-12-safety-plan.sql`; `anamnys-aspire.Server/Data/Entities/SafetyPlan.cs` (+ mapping and `DbSet<SafetyPlan> SafetyPlans` in `AnamnysDbContext`); `anamnys-aspire.Server/SafetyPlans/SafetyPlanContracts.cs`, `SafetyPlanService.cs`, `SafetyPlanEndpoints.cs`, `SafetyPlanPdf.cs`.
- Modify: `anamnys-db-script.sql` (append the migration between banner comments like the previous ones); every migration test chain that lists `"2026-12-12-mom-licence.sql"` or, if that file is in no chain, `"2026-12-06-phi-read-logging.sql"` (append the new file after it); `PhiApi.cs` (`phi.MapSafetyPlanEndpoints();`); `AccessLog/ReadLogTargets.cs` or wherever `ReadLogKinds.Resources` lives (add `safety_plan`) and the `AccessLogs` resource check (in the migration: drop and re-create the check with the full current list plus `safety_plan`; read the current list from `2026-12-06-phi-read-logging.sql`); `packages/shared/src/lib/accessLogFormat.ts` only if it must name every resource (check its tests); `Retention/DiscardService.cs` (delete `SafetyPlans` for the patient with the other tables); `anamnys-aspire.Server.http`.
- Test: `anamnys-aspire.Tests/SafetyPlans/SafetyPlanServiceTests.cs`, `SafetyPlanEndpointTests.cs`, `SafetyPlanPdfTests.cs`; `Tests/Data/SafetyPlanMigrationTests.cs` (shape: old chain vs bootstrap agree; re-run no-op; constraints); addition to `DiscardServiceTests`.

**Interfaces (produced for Task 2):**
- `GET /api/phi/patients/{patientId}/safety-plan` → `{ current: Plan | null, draft: Plan | null, history: [{ id, version, signedAt, supersededAt }] }` (`history` = superseded versions, newest first).
- `GET /api/phi/patients/{patientId}/safety-plan/versions/{id}` → `Plan`.
- `POST .../safety-plan/draft` → 201 `Plan`; `PUT .../safety-plan/draft` body `{ warningSigns, copingStrategies, contacts: [{ name, phone, note }], meansRestriction, reviewOn }` → `Plan`; `DELETE .../safety-plan/draft` → 204; `POST .../safety-plan/draft/sign` → `Plan`.
- `GET .../safety-plan/versions/{id}/pdf` → `application/pdf` (filename `plano-de-seguranca-v{version}.pdf`).
- `Plan` = `{ id, version, status, warningSigns, copingStrategies, contacts, meansRestriction, reviewOn (yyyy-MM-dd | null), signedAt, signedByName, signedByCrp, supersededAt, reviewOverdue }` where `reviewOverdue` = signed and `reviewOn` before today in America/Sao_Paulo.
- The three GET routes `.LogsRead("safety_plan")` with the patient from the route; the mutations follow whatever the coverage test requires for POST/PUT/DELETE (read `ReadLogCoverageTests`).

- [ ] **Step 1:** Migration (spec §2): table, composite FK to `Patients` with cascade (copy the pattern of `AppointmentHistory` in `2026-12-06-phi-read-logging.sql`), unique (`PatientId`,`Version`), partial unique indexes on `PatientId` where `Status = 'draft'` and where `Status = 'signed'`, check on `Status`, the `AccessLogs` resource check update. Entity + mapping + script + chains + `SafetyPlanMigrationTests`. Run `*SafetyPlanMigrationTests*` (pure scratch databases: these run without the dev DB migration).
- [ ] **Step 2:** Service tests first (`SafetyPlanServiceTests`): create on a patient without plans gives version 1, `draft`, empty sections and the three suggested contacts; create when a draft exists → `draft_exists`; create after a signed version copies its sections and contacts, version + 1; update validates limits (4,000 chars, 20 contacts, name required) with the exact keys; update/sign/discard with no draft → `no_draft`; sign without any non-empty section → `sections`; sign without review date or with a past one → `reviewOn`; sign sets `signed`, `SignedAt`, name and CRP from the provider profile and turns the previous signed into `superseded` with `SupersededAt`; signed and superseded versions are never changed by update/discard; archived patient refused for create/update/sign; another provider's patient → not found. Implement `SafetyPlanService` until green.
- [ ] **Step 3:** Endpoints + contracts + `.http`; endpoint tests: 401 without cookie, 404 foreign patient and foreign version, `no-store`, status codes and error bodies per Interfaces, the GET routes write an `AccessLogs` row with resource `safety_plan` (copy an existing read-logging endpoint test). Run `*ReadLogCoverageTests*` and `*ReadLogFilterTests*` too.
- [ ] **Step 4:** `SafetyPlanPdf` (QuestPDF, same fonts/margins as `DocumentPdf`): title "Plano de segurança", patient name, professional name and CRP, version, signing date, the four sections (contacts as a list "Nome — telefone — observação"), review date. Test: renders a non-empty PDF for a signed version; the endpoint refuses a draft (404). 
- [ ] **Step 5:** Discard: `DiscardService` deletes the patient's `SafetyPlans`; test in `DiscardServiceTests`. Run `*SafetyPlan*`, `*Discard*`, `*ReadLog*`, `*AccessLog*`, `*MigrationTests*`; list DB-dependent ones as pending if the dev DB lacks the table.

### Task 2: Provider UI

**Files:** `packages/shared/src/lib/types.ts` (`SafetyPlan`, `SafetyPlanContact`, `SafetyPlanOverview`, `SafetyPlanDraftInput`), `packages/shared/src/api/safetyPlan.ts` (client + query key `["safety-plan", patientId]`), `packages/shared/src/lib/safetyPlan.ts` (+ `safetyPlan.test.ts`: `validateDraft(input)` returning field errors with the exact keys and limits; `contactLine(contact)` → "CVV — 188 — Centro de Valorização da Vida, 24 horas" skipping empty parts; `isReviewOverdue(reviewOn, today)`), `apps/provider/src/components/safetyPlan/SafetyPlanCard.tsx` (+ small subcomponents if the file grows past ~250 lines), placement in the "Resumo" tab of `apps/provider/src/routes/_app/patients/$patientId/index.tsx`, `pt.json` (`safetyPlan.*`).

**Interfaces:** consumes the endpoints of Task 1 exactly.

- [ ] **Step 1:** Vitest first for `safetyPlan.ts`; implement; `npx vitest run` green.
- [ ] **Step 2:** Card per spec §5: empty state with one explanatory line and "Criar plano"; draft form (three textareas, contacts rows with add/remove up to 20, date input for the review date) with "Salvar", "Assinar" (confirmation dialog: "Depois de assinado o plano não pode ser alterado; para mudar, use Revisar."), "Descartar rascunho"; signed view read-only with "Revisão vencida" badge (neutral styling), "Revisar", "Baixar PDF" (opens the PDF route), "Versões anteriores" (list; each opens read-only with its PDF link). Server errors shown next to fields. Provider build and lint green.

### Task 3: Documentation

Chapter `documentation/56-safety-plan.md` (what it is and why it replaced the risk theme; sections; lifecycle; suggested contacts; PDF; barriers by construction; read logging; discard; endpoints; UI; tests; limits: no seal, no notification, no portal), index entry, chapter 23 §2 cross-link (risk enters only as the signed plan), chapter 55 resource list (`safety_plan`), status file entry with test counts, gaps file (no integrity seal on the plan; no review reminder). Notion by the controller.
