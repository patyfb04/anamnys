# Chapter 56: Safety Plan (F-65)

A safety plan the professional writes and signs, one per patient, versioned. Last checked against the code on 2026-12-12
(branch `feature/safety-plan`, not merged at the time of writing). Design: `design/specs/2026-12-12-safety-plan-design.md`.
Builds on chapter 55 (read logging) and chapter 30 (discard).

What a future change has to respect:

- The migration `design/migrations/2026-12-12-safety-plan.sql` (run after `2026-12-06-phi-read-logging.sql`) **must be applied
  before the new server starts**; it is mirrored in `anamnys-db-script.sql`. It also widens `AccessLogs_Resource_ck`
  with `safety_plan`.
- **Nothing but the `SafetyPlans/` module and the account export reads the table.** No AI path, dossier, sharing, search,
  analysis or quotes code may touch it (section 4). The account export carries every signed version (signed and superseded) as
  `plano-de-seguranca-v{version}.pdf` in the patient folder; drafts are not exported (user decision 2026-12-12, chapter 24).
- Risk never enters the record any other way: no inference, extraction or suggestion by a model (chapter 23 section 2).

---

## 1. What it is and why

The risk themes (`ideacao_suicida`, `autolesao`) were proposed and dropped (chapter 23 section 2): a model would be
emitting a risk inference. Risk enters the record only as a plan the professional writes and signs. The system never detects
risk, shows no risk level, colour or score.

## 2. Sections and lifecycle

Five sections, generic (not a copy of any copyrighted form): warning signs, coping strategies, people and services to
contact, means restriction, review date.

- **Create draft** (`POST`): refused if a draft exists (409 `draft_exists`). Version = last + 1. Copies the signed version
  (review date included) if there is one; otherwise empty sections and the suggested contacts.
- **Update draft** (`PUT`, whole replacement): text fields at most 4,000 characters; at most 20 contacts, each with a name
  and at most 200 characters per field (name, phone, note), all reported under the key `contacts`. `reviewOn` is
  `yyyy-MM-dd`; a past date is accepted while drafting.
- **Discard draft** (`DELETE`): deletes the draft only.
- **Sign** (`POST .../draft/sign`): needs at least one non-empty text section (contacts do not count: the suggested
  contacts would make the rule always true) and a review date today or later. Sets `signed`, `SignedAt`, name and CRP from the
  profile (no CRP: `signedByCrp` null, the PDF says "CRP não informado"). The previous signed version becomes `superseded`
  in the same transaction (two `SaveChanges`, superseded first, because the one-signed partial index is checked row by row).
- Signed and superseded versions are never updated, only superseded once. At most one draft and one signed per patient.
- Archived patient: create, update and sign answer 409 `archived`; discarding the draft is allowed.
- Past the review date the block shows "Revisão vencida". No notification.

**Suggested contacts** on a first plan: CVV 188, SAMU 192, "CAPS de referência" (no number), all editable.

**PDF** of a signed or superseded version, rendered on request with QuestPDF and not stored (patient, professional and CRP,
signing date, version, sections, review date). The professional hands it to the patient outside the system.

## 3. Data and endpoints

`SafetyPlans`: `Id`, `ProviderId`, `PatientId` (composite foreign key to `Patients`, cascade), `Version`, `Status`
(`draft`, `signed`, `superseded`), `WarningSigns`, `CopingStrategies`, `Contacts` (jsonb array of `{ name, phone, note }`),
`MeansRestriction`, `ReviewOn`, `CreatedAt`, `UpdatedAt`, `SignedAt`, `SignedByName`, `SignedByCrp`, `SupersededAt`. Unique
`(PatientId, Version)`; partial unique indexes for one draft and one signed per patient; check on `Status`. No trigger.

Under `/api/phi/patients/{patientId}/safety-plan` (provider realm; 401 first, 404 for another provider's patient, `no-store`):

| Route | Answer |
|---|---|
| `GET` | `{ current, draft, history: [{ id, version, signedAt, supersededAt }] }` |
| `GET versions/{id}` | plan |
| `POST draft` (201), `PUT draft`, `DELETE draft` (204), `POST draft/sign` | plan; 409 `draft_exists`, `no_draft`, `archived`; 422 with the field keys (`warningSigns`, `copingStrategies`, `meansRestriction`, `contacts`, `reviewOn`, `sections`) |
| `GET versions/{id}/pdf` | `application/pdf` attachment |

A plan is `{ id, version, status, warningSigns, copingStrategies, contacts, meansRestriction, reviewOn, signedAt,
signedByName, signedByCrp, supersededAt, reviewOverdue }`. Documented in `anamnys-aspire.Server.http`.

## 4. Barriers, read logging and discard

- **By construction:** the plan lives in its own table and only its module reads it, plus the account export, which loads
  signed and superseded versions only (`ExportData`) and renders them with `SafetyPlanService.PdfModel`. There is no test per
  feature; the rule is a convention checked in review.
- **Read logging:** the three GETs are `.LogsRead("safety_plan")` (the version and PDF routes add `http.ReadOf(patientId, id)`).
  The mutations carry no declaration, as `ReadLogCoverageTests` requires. The access-log label is "o plano de segurança".
- **Discard:** `DiscardService` deletes the patient's `SafetyPlans` with the other patient tables (counted as `safetyPlans` in
  the disposal term counts; not printed as its own line). Retention follows the record.

## 5. Provider UI

Patient record, tab "Avaliação", block "Plano de segurança" (`SafetyPlanCard.tsx`, `SafetyPlanForm.tsx`):

- No plan: one line saying it is a professional act and the system never detects risk, and "Criar plano".
- Draft: form (three text sections, contact rows with add and remove, review date), "Salvar", "Assinar" with a confirmation
  (saves, then signs), "Descartar rascunho". Server messages show next to the fields.
- Signed: read-only view, "Revisão vencida" when past, "Revisar", "Baixar PDF" (a plain link, the cookie authenticates),
  "Versões anteriores". An archived patient gets no create, review or edit actions.
- Shared code: `packages/shared/src/lib/safetyPlan.ts` (`validateDraft`, `contactLine`, `isReviewOverdue`), `api/safetyPlan.ts`
  (key `["safety-plan", patientId]`), copy in `pt.json` `safetyPlan.*`.

## 6. Tests

- Server (scratch databases, Aspire stopped): `*SafetyPlan*`, `*Discard*`, `*ReadLog*`, `*AccessLog*` 114/114 (migration 5,
  service, endpoints including the seven 401 routes, PDF, discard with plan rows, read-log coverage); `*MigrationTests*` 232/232
  with the new file at the end of 31 chains.
- Shared Vitest 222 (11 new in `safetyPlan.test.ts`, one row added to `accessLogFormat.test.ts`); provider build and lint clean.
- Browser-tested by the user on 2026-12-13; the migration is applied to the dev database.

## 7. Limits and known gaps

- No integrity seal on the plan (no hash chain, no trigger).
- No review reminder or notification; only the "Revisão vencida" badge.
- No patient portal access: the patient gets the PDF from the professional.
- A draft over a signed plan does not show the signed text beside it.
- The PDF link has no download error handling.
- Re-running `2026-12-06-phi-read-logging.sql` after this migration would narrow `AccessLogs_Resource_ck` again; run migrations in date order.

## 8. Where things are

| What | Where |
|---|---|
| Migration | `design/migrations/2026-12-12-safety-plan.sql` (mirrored in `anamnys-db-script.sql`) |
| Server | `anamnys-aspire.Server/SafetyPlans/` (`Contracts`, `Service`, `Endpoints`, `Pdf`), `Data/Entities/SafetyPlan.cs` |
| UI | `apps/provider/src/components/safetyPlan/`, `packages/shared/src/lib/safetyPlan.ts`, `packages/shared/src/api/safetyPlan.ts` |
| Tests | `anamnys-aspire.Tests/SafetyPlans/`, `Data/SafetyPlanMigrationTests.cs`, `packages/shared/src/lib/safetyPlan.test.ts` |
