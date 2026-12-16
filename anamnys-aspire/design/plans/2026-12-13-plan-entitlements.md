# Plans and Entitlements F-50 + F-51 — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Plans and their feature keys as data, one server-side resolver of what a provider may use, and every gated route enforcing it, with `Billing:Enabled` off by default so nothing changes until billing launches.

**Architecture:** Seed `Plans`/`PlanFeatures` (tables already in the schema) and add `TrialClaims`; a `Billing/` server module with `FeatureKeys`, `BillingOptions`, `Entitlements` (resolver), `TrialClaims` service, a `RequiresFeature`/`NoFeatureGate` endpoint convention + filter (modelled on `AccessLog/ReadLogMetadata.cs` + `ReadLogFilter.cs`) and `GET /api/phi/me/entitlements`; a shared `useEntitlements()` hook and "Disponível no plano X" notices in the provider app.

**Tech Stack:** .NET 10 minimal APIs, EF Core + Npgsql, xUnit + FluentAssertions; React 19 + TanStack Query, i18next, Vitest.

**Spec:** `design/specs/2026-12-13-plan-entitlements-design.md` (binding). Patterns to copy: `AccessLog/ReadLogMetadata.cs`, `ReadLogFilter.cs`, `Tests/AccessLog/ReadLogCoverageTests.cs` (convention + coverage test), `Backup/BackupOptions.cs` (options binding), `Data/` migration tests (shape tests), `packages/shared/src/api/*.ts` (client + query keys).

## Global Constraints

- Repository `C:/git-repos/anamnys`, branch `feature/plan-entitlements`. **Subagents never commit, stage, stash or switch branches.**
- Server tests: `timeout 1500 dotnet run --project anamnys-aspire.Tests/anamnys-aspire.Tests.csproj -- -class "*X*"` from `anamnys-aspire/` (never `dotnet test`). Aspire is stopped; never start/stop it, never apply migrations to the dev DB yourself. DB tests that need the new migration on the dev DB: write them, make them compile, report them as "pending run".
- Front: `npx vitest run` in `packages/shared`; `npm run build` and `npm run lint` in `apps/provider` and `apps/web` (if `src/routeTree.gen.ts` is missing run a bare `npx vite build` there first).
- Plan codes exact: `essencial`, `profissional`, `completo` (names Essencial, Profissional, Completo), version 1. Feature keys exact: `external_documents`, `scales`, `longitudinal`, `sharing` (profissional + completo), `own_room`, `tiss` (completo only).
- Config: `Billing:Enabled` (bool, default false), `Billing:EnabledAt` (DateTimeOffset, required when enabled). Trial length 14 days.
- Denied response exact: `403 { "error": "plan_required", "feature": "<key>" }`. `NoFeatureGate` reasons exact: `read_existing`, `export`, `revoke`, `delete`.
- Never gate reads of existing records, the account export, revoking a share, deleting own records. Never gate anything with no key (safety plan, pseudonymization, notes, agenda, documents of the core).
- Provider scoping everywhere; 401 first; no PHI in logs. Style per `anamnys-aspire/CLAUDE.md`. Keep each file's encoding and line endings. Never touch `apps/web/src/routes/_marketing/contact-support.tsx` or `packages/shared/src/assets/*.png`.

---

### Task 1: Server — data, resolver, trial claims, entitlements endpoint

**Files:**
- Create: `design/migrations/2026-12-13-plan-entitlements.sql`; `anamnys-aspire.Server/Data/Entities/Plan.cs`, `PlanFeature.cs`, `Subscription.cs`, `TrialClaim.cs` (+ mappings and `DbSet`s in `AnamnysDbContext`; map the existing tables exactly as in `anamnys-db-script.sql`); `anamnys-aspire.Server/Billing/FeatureKeys.cs`, `BillingOptions.cs`, `Entitlements.cs`, `TrialClaims.cs`, `EntitlementEndpoints.cs`.
- Modify: `anamnys-db-script.sql` (append between banners, CRLF); migration test chains (append the new file after the last entry); `Program.cs` or the setup that binds options (`Billing` section); `PhiApi.cs` (`MapEntitlementEndpoints`); `anamnys-aspire.Server.http`.
- Test: `anamnys-aspire.Tests/Billing/EntitlementsTests.cs`, `TrialClaimsTests.cs`, `EntitlementEndpointTests.cs`; `Tests/Data/PlanEntitlementsMigrationTests.cs`.

**Interfaces (produced):**
- `FeatureKeys` constants + `FeatureKeys.All` (six keys).
- `Entitlements.ResolveAsync(AnamnysDbContext db, BillingOptions options, Guid providerId, DateTimeOffset now, CancellationToken ct)` → `EntitlementSet(IReadOnlySet<string> Keys, string Status, string? PlanCode, DateTimeOffset? TrialEndsAt)`; `Status` ∈ `billing_disabled`, `trialing`, `active`, `past_due`, `none`.
- `TrialClaims.ClaimAsync(db, Provider provider, DateTimeOffset now, ct)` → `TrialClaimOutcome` ∈ `Claimed`, `AlreadyUsed`, `NoCouncil`.
- `GET /api/phi/me/entitlements` → `{ keys, status, planCode, trialEndsAt }`, `.NoReadLog("settings")` (or the reason the coverage test accepts for non-PHI), `no-store`.

- [ ] **Step 1:** Migration per spec §3 (seed with `ON CONFLICT DO NOTHING`, `PlanFeatures_FeatureKey_ck` with the six keys — drop-if-exists then add, `TrialClaims` table + unique index on (`CouncilType`,`CouncilNumber`,`CouncilState`), FK restrict to `Providers`). Entities + mappings + script + chains + `PlanEntitlementsMigrationTests` (old chain vs bootstrap agree, re-run no-op, seed rows and keys present). Run `*PlanEntitlementsMigrationTests*` and `*MigrationTests*`.
- [ ] **Step 2:** `EntitlementsTests` first (spec §7 resolver list, rule order of spec §4, the pre-launch trial using `Provider.CreatedAt` < `EnabledAt` and `now` < `EnabledAt + 14 days`, version 1 vs version 2 of `essencial` with different keys). Implement `Entitlements` until green. The resolver reads plan keys from `PlanFeatures` for the subscription's `PlanId`; for trialing it uses the active `completo` row.
- [ ] **Step 3:** `TrialClaimsTests` first (claim, second claim same registration `AlreadyUsed`, number with spaces/lower case collides with the trimmed upper-case form, provider without complete council `NoCouncil`). Implement.
- [ ] **Step 4:** Endpoint + `.http` + `EntitlementEndpointTests` (401 without cookie, disabled → all six keys and `billing_disabled`, body shape, `no-store`). Run `*Billing*`, `*Entitlement*`, `*ReadLog*`.

### Task 2: Server — enforcement on gated routes (F-51)

**Files:**
- Create: `anamnys-aspire.Server/Billing/FeatureGate.cs` (convention `RequiresFeature(key)` / `NoFeatureGate(reason)` + endpoint filter returning the exact 403 body; resolve once per request via `HttpContext.Items`).
- Modify: the endpoint files of the gated modules (spec §5): `ExternalDocuments/ExternalDocumentEndpoints.cs`, `DocumentFacts/FactEndpoints.cs`, `Scales/ScaleEndpoints.cs`, `Analysis/*Endpoints.cs`, `Themes/ThemeEndpoints.cs` (timeline/absence reads only — never note theme tagging that is part of the core note flow), `Medications/MedicationEndpoints.cs`, `SpeechMarkers/SpeechMarkerEndpoints.cs`, `Sharing/ShareEndpoints.cs`, `Dossiers/DossierEndpoints.cs`, `OwnRoom/RoomEndpoints.cs`, `LiveSession/MarkEndpoints.cs`, `Tiss/*Endpoints.cs`; `LiveSession/TranscriptionHub.cs` (a recording with source `room` is refused with a hub error `plan_required` when `own_room` is missing; `in_person`, `online_speaker`, `online_capture` and dictation are never gated — their quota is F-58).
- Test: `anamnys-aspire.Tests/Billing/FeatureGateCoverageTests.cs`, `FeatureGateTests.cs`.

**Interfaces:** consumes `Entitlements.ResolveAsync`, `FeatureKeys`, `BillingOptions` from Task 1.

- [ ] **Step 1:** `FeatureGateCoverageTests` first: every `/api/phi` route whose handler lives in the gated modules carries exactly one of `RequiresFeature`/`NoFeatureGate` with an allowed reason; routes outside them carry neither. Watch it fail.
- [ ] **Step 2:** `FeatureGate` + mark every gated-module route. Rule: producing or analysing → `RequiresFeature`; reading an existing record → `NoFeatureGate("read_existing")`; export → `export`; revoking a share → `revoke`; deleting → `delete`. When unsure whether a GET is "the feature itself" (spec §5: analysis views are), follow the spec list and note it in the report.
- [ ] **Step 3:** `FeatureGateTests` with `Billing:Enabled` true via test configuration: per key, a provider on `essencial` (active subscription) gets the exact 403 on one producing route and 200 on one `read_existing` route of the same module; a `completo` subscriber passes; billing disabled passes everything. Hub test: a `room` recording refused for `essencial`; `in_person` and `online_capture` allowed for `essencial`; `completo` allowed. Run `*FeatureGate*`, `*Billing*`, `*ReadLog*` and the suites of every touched module (`*ExternalDocument*`, `*Scale*`, `*Analysis*`, `*Theme*`, `*Medication*`, `*SpeechMarker*`, `*Share*`, `*Dossier*`, `*Room*`, `*Mark*`, `*Tiss*`, `*Guide*`, `*Denial*`, `*Authorization*`, `*Transcription*`).

### Task 3: UI, pricing page and documentation

**Files:**
- Create: `packages/shared/src/api/entitlements.ts` (client + `useEntitlements()`, key `["entitlements"]`); `packages/shared/src/lib/entitlements.ts` + `entitlements.test.ts` (`hasFeature(keys, key)`, `requiredPlanLabel(key)` → "Profissional" or "Completo", `isPlanRequired(error)` recognising the 403 body); `apps/provider/src/components/billing/PlanRequired.tsx` (notice "Disponível no plano {{plan}}" + link to the public pricing page).
- Modify: the provider screens that start a gated action (document upload, apply scale, analysis tab/cards, share link, dossier, own room, TISS screens): render `PlanRequired` instead of the action when the key is missing, keep existing data visible; the shared client's error handling shows the plan-required toast for a `403 plan_required`; `pt.json` (`billing.planRequired.*`, pricing matrix changes); `apps/web/src/routes/_marketing/pricing.tsx` only if the matrix is not fully driven by `pt.json`.
- Pricing text: the feature "Escalas (PHQ-9, GAD-7, BDI-II)" becomes "Escalas de uso livre (PHQ-9, GAD-7 e outras)"; apply spec §9: prices R$ 79 / R$ 149 / R$ 219 (annual −20%: R$ 63 / R$ 119 / R$ 175 where the page shows annual), rename "Captura de sessão com consentimento" to "Gravação da sessão inteira, presencial ou online, com consentimento" in all three plans, and rewrite the capture-limit text as a per-plan quota (Essencial 20, Profissional 60, Completo 120 sessões gravadas por mês; ditado ilimitado; sala de atendimento própria só no Completo); update the audience text of each plan if it mentions capture as Completo-only; search Terms, FAQ and other customer copy for old prices (89/179/239) and the 40-per-month claim and align them; add rows "Plano de segurança assinado" (all three plans), "Marcadores descritivos de fala" (profissional, completo, group "Ler o caso inteiro"), "Marcar momentos durante o atendimento" (completo, group "Atender e cobrar", key own_room). Search the whole repo (web app, Terms, FAQ, docs) for "BDI-II" in customer-facing copy and replace it the same way.
- Docs: `documentation/57-plan-entitlements.md` (what, keys table, resolver rules, `Billing:Enabled`/`EnabledAt`, gate rules and reasons, endpoint, UI, tests, limits: no checkout yet), index entry, chapter 10 billing paragraph (now used), status file entry, gaps file section (Billing off until F-52/F-53; trial claims not yet called; no subscription UI).

- [ ] **Step 1:** Vitest first for `entitlements.ts`; implement; green.
- [ ] **Step 2:** Hook, `PlanRequired`, screen wiring, toast, copy. Provider and web build + lint green.
- [ ] **Step 3:** Docs (English, like the other chapters; keep CRLF where present).
