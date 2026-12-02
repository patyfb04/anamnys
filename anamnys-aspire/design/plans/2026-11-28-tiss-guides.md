# Insurance Guides in the TISS Standard (Group F, F-1: F-19) — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Insurers, prices, patient plans, a generic professional council (CRP/CREFITO), a TUSS catalog checked against the ANS table, SP/SADT draft guides from signed notes, and TISS 4.03.00 XML batches (validated against the official XSD) with PDFs.

**Architecture:** One migration extends the schema-only billing tables and renames the provider's CRP columns to a council; a `Tiss/` server module holds the catalog, guides, batches, the pure `TissXmlBuilder`, the `TissSchemaValidator` over committed XSD files, and the QuestPDF guide renderer; files go to the private bucket with 1-hour presigned URLs; provider UI adds settings, patient plans and a "Convênios" area.

**Tech Stack:** .NET 10, EF Core + Npgsql, System.Xml.Schema, QuestPDF, AWSSDK.S3 (SeaweedFS), React 19 + TanStack Query, i18next, Vitest.

**Spec:** `design/specs/2026-11-28-tiss-guides-design.md` (binding).

## Global Constraints

- Branch `feature/insurance-billing-codes` (already created from develop). **Subagents never commit, stage, stash or switch branches;** nothing is committed before the user has seen the changes.
- Server tests: `timeout 1500 dotnet run --project anamnys-aspire.Tests/anamnys-aspire.Tests.csproj -- -class "*X*"` from `anamnys-aspire/` (never `dotnet test`); one process at a time; output to a file in `C:/Users/patri/AppData/Local/Temp/claude/cddb4cc4d594bfe5/5c14b98d-81b1-4ae5-b440-b22a589e8105/scratchpad/` and grep it. Fixture tests need Docker and **no running AppHost** — if `anamnys-aspire.AppHost.exe` is running, build only and report the tests as not run (never start/stop Aspire yourself). If AppHost npm installers fail with "Cannot read properties of null (reading 'location')", run `npm install` once in `anamnys-aspire/` and retry. New-schema tests use scratch databases; never apply migrations to the dev DB.
- Front: `npx vitest run` in `packages/shared`; `npm run build` / `npm run lint` in `apps/provider`.
- Change files only with Edit/Write (keep UTF-8 accents). Downloads of official files (XSD, TUSS table, CBO) go to the scratchpad first; only the files the task names are committed.
- No PHI in logs, URLs or exception messages (ids, counts, codes only). Audit values ids and codes only. Provider scoping; 404 foreign; 401 first; `no-store`.
- TISS communication version `4.03.00` in one constant; TUSS release in force recorded with the catalog (`202609` unless the download shows a newer one — then use and record it).
- Copy in `pt.json` (`billing.*`). Code style per `anamnys-aspire/CLAUDE.md`.

## File map

| Area | Files | Task |
|---|---|---|
| Council generalisation | migration part 1, `Data/Entities/Provider.cs`, every CRP reader/writer (29 files), provider profile/registration UI | 1 |
| Official references | `tools/tuss-check/`, `design/tuss/2026-11-28-tuss-check.md`, `anamnys-aspire.Server/Tiss/Schemas/4.03.00/*` + `SOURCE.md` | 2 |
| Billing schema + catalog seed | migration part 2 (insurers, prices, catalog, plans, guides, batches, audit, discard), entities, DbContext | 3 |
| Insurers, prices, plans, guides API + drafts on signing | `Tiss/*Endpoints.cs`, `Tiss/GuideDrafts.cs`, `.http` | 4 |
| XML, XSD validation, PDF, batches | `Tiss/TissXmlBuilder.cs`, `Tiss/TissSchemaValidator.cs`, `Tiss/GuidePdf.cs`, `Tiss/BatchService.cs`, endpoints | 5 |
| Provider UI | settings (insurers, prices), patient plans, "Convênios" (guides, batches), `pt.json`, Vitest helpers | 6 |
| Docs | chapter 50, CRP chapters, index, status, gaps | 7 |

---

### Task 1: Generic professional council (CRP → council)

**Files:** `design/migrations/2026-11-28-tiss-guides.sql` (create; this task writes only the council part, section 1 of the file), `anamnys-db-script.sql`, migration-test chains (append after `2026-11-27-session-marks.sql`), `Data/Entities/Provider.cs` + mapping, every server/test/front file reading or writing `CrpNumber`/`CrpRegion` (find with grep; 29 files at planning time), provider profile and registration screens.

**Interfaces (produced):** `Provider.CouncilType` (`"CRP" | "CREFITO" | null`), `Provider.CouncilNumber`, `Provider.CouncilState` (UF), `Provider.CboCode`; API/JSON fields `councilType`, `councilNumber`, `councilState`, `cboCode` replacing `crpNumber`/`crpRegion` everywhere; a small helper `CouncilLabel(type)` → "CRP"/"CREFITO" for documents and signatures; front helper `councilLabel(type)`.

Spec §2 "Providers — council" and §3 "Council generalisation". CBO backfill: confirm the codes in the official CBO table (Ministério do Trabalho) for "psicólogo clínico" and "fisioterapeuta geral" (download to scratchpad, cite the source and the codes in a comment in the migration); `Specialty` values in use decide the backfill (grep the seed and the code for the values).

- [ ] Tests first: migration fresh/twice/backfill (CRP rows become CRP + number + state; NULL stays NULL; check rejects partial triples and unknown types; CBO 6 digits); existing flows that print the CRP (note signing, documents, consent term, account export, dossier) still show "CRP 06/12345"-style text for a psychologist, and "CREFITO …" for a physiotherapist fixture.
- [ ] Implement; run the touched test classes (signing, documents, consent, exports, dossier, provider profile/registration, `*MigrationTests*`). Build and lint provider.

### Task 2: Official references — XSD 4.03.00, TUSS check, report

**Files:** `anamnys-aspire.Server/Tiss/Schemas/4.03.00/*.xsd` (the official ANS TISS communication schema files for 4.03.00, as published, unmodified) + `SOURCE.md` (URL, download date, SHA-256 of each file), the server `.csproj` (copy schemas to output), `tools/tuss-check/` (a small .NET console or Node script — pick the one with no new heavy dependency; reading the ANS spreadsheet/CSV), `design/tuss/2026-11-28-tuss-check.md` (the report).

Spec §3 "XSD files" and §4. The report lists, per candidate code: ANS code, ANS description, vigência/status, profession, whether it is seeded, and a **Diferenças** section (codes not found, description mismatches, inactive codes, operator-table codes that are not in Table 22). It also records the TUSS release and the download URL. Candidates: spec §4 list plus every Table 22 row whose description refers to psicologia/psicoterapia/avaliação psicológica or fisioterapia (outpatient), so nothing is missed.

**Interfaces (produced):** a seed list (code, description exactly as ANS, profession, min duration or null, release) written into the report in a form Task 3 copies into the migration.

- [ ] Download (scratchpad), verify hashes recorded, write the script and run it, write the report. A test (`Tiss/SchemaFilesTests.cs`) asserts every committed XSD file's SHA-256 matches `SOURCE.md` and the schema set compiles (`XmlSchemaSet.Compile()` without errors).

### Task 3: Billing schema and catalog seed

**Files:** `design/migrations/2026-11-28-tiss-guides.sql` (section 2), `anamnys-db-script.sql`, entities `Insurer`, `InsurerPrice`, `TussProcedure`, `PatientPlan`, `TissGuide`, `TissBatch` + DbContext mapping, `Retention/DiscardService.cs` (+ its tests), `Data/TissGuidesMigrationTests.cs`.

Spec §2 (every bullet except Providers). Catalog seed = exactly Task 2's confirmed list. Discard per spec §2 (plans, guides, single-patient batches deleted; shared batches lose their files and get a marker; stored objects deleted from the bucket).

- [ ] Tests first: migration fresh/twice; checks (ANS registry 6 digits, card ≤ 20, CID-10 format, value > 0, one primary plan, one guide per note, guide number unique per provider, status values); composite provider checks; catalog rows equal the report's seed list; discard removes plans/guides/batches and counts them in the term; shared batch keeps row, loses files.
- [ ] Implement; run the new class, `*MigrationTests*`, `*Discard*`.

### Task 4: Insurers, prices, plans, guides API; drafts on signing

**Files:** `Tiss/InsurerEndpoints.cs`, `Tiss/PatientPlanEndpoints.cs`, `Tiss/CatalogEndpoints.cs`, `Tiss/GuideEndpoints.cs`, `Tiss/GuideDrafts.cs` (hooked after the note-signing commit), `Tiss/GuideRules.cs` (pure: procedure suggestion, missing-fields check, price lookup by date), `anamnys-aspire.Server.http`, tests `anamnys-aspire.Tests/Tiss/*`.

Spec §3 endpoints for insurers, prices, plans, catalog, drafts and guides (not batches). Audit `insurer_changed`, `patient_plan_changed`, `tiss_guide_changed`.

**Interfaces (produced):** `GuideRules.MissingFields(guide, plan, insurer, provider)` → list of codes (`card`, `insurer_code`, `procedure`, `value`, `council`, `cbo`, `service_date`); JSON shapes for guide list/detail used by Task 6 (document them in the `.http` file).

- [ ] Tests first: endpoints (scoping, 401, 404, 409 plan in use / insurer archived with guides), draft on signing (plan → draft with date, duration, suggested procedure, price by date; no plan → none; re-sign → no duplicate; signing never fails because of the draft step), PUT only in draft, ready validation returns missing fields, back to draft only without batch.
- [ ] Implement; run `*Tiss*` and the note-signing classes.

### Task 5: TISS XML, XSD validation, PDFs, batches

**Files:** `Tiss/TissXmlBuilder.cs` (pure), `Tiss/TissHash.cs` (the epilogue hash exactly as the 4.03.00 standard defines it — read the Componente de Comunicação manual and the XSD; document the rule in a comment with the section reference), `Tiss/TissSchemaValidator.cs`, `Tiss/GuidePdf.cs` (QuestPDF, SP/SADT fields; license already set at startup), `Tiss/BatchService.cs`, `Tiss/BatchEndpoints.cs`, storage via the existing S3 client and presigned-URL helper, tests `anamnys-aspire.Tests/Tiss/*` with golden files under `anamnys-aspire.Tests/Tiss/Golden/`.

Spec §3 batches. The batch message is the "envio de lote de guias" of the 4.03.00 schema containing SP/SADT guides; every element the XSD requires is filled from provider, insurer, plan, guide and catalog; nothing invented (if a required value is missing the guide could not be `ready`).

**Interfaces (produced):** `POST /api/phi/tiss-batches` → `201 { id, batchNumber, guideCount }` or `422 { errors: [{ path, message }] }` (schema messages, no values); `GET /api/phi/tiss-batches`; `GET …/{id}/xml`, `…/{id}/pdfs` → `{ url }` (presigned 1 h, audited `tiss_batch_downloaded`); `POST …/{id}/sent` (guides → `submitted`, audited); `DELETE …/{id}` (only before sent; frees guides).

- [ ] Tests first: golden XML for one psychology and one physiotherapy guide (stable ordering, decimal format, dates as the schema requires); hash test against a value computed by the documented rule; **every builder output validates against the committed XSD** (also a property-style test over varied guides); a guide missing a required value is rejected before XML; batch lifecycle; PDF renders (non-empty, contains the guide number); presigned URL and audit; no values in error messages.
- [ ] Implement; run `*Tiss*`.

### Task 6: Provider UI

**Files:** `apps/provider/src/components/settings/InsurersSection.tsx` (+ prices), patient page plans section, new route(s) under `apps/provider/src/routes/_app/convenios/` (guides tabs Rascunhos/Prontas/Lotes, guide form, batch dialog and result), sidebar item "Convênios", `packages/shared/src/api/billing.ts`, `packages/shared/src/lib/billingFormat.ts` (+ `.test.ts`: CID-10 format, BRL money parse/format, missing-field code → message), `pt.json` (`billing.*`), profile/registration council fields if Task 1 left only the minimum.

Spec §5. XSD errors shown with the field path in plain Portuguese and a hint to fix the guide; downloads open the presigned URL.

- [ ] Vitest first for `billingFormat`; implement; build + lint provider; vitest shared.

### Task 7: Documentation

Chapter `documentation/50-tiss-guides.md`; chapters that mention the CRP (note signing, consent term, documents, export, dossier, provider profile) updated for the council; index; status (F-19 row, Group F section, dated entry with real test counts); gaps (portal acceptance unverified by us; other guide types; webservice sending; physiotherapy packages); spec updated where the build differs. Confluence by the controller after the user's review.
