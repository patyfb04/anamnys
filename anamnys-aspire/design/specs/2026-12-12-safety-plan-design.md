# Safety Plan (F-65) — lean version

**Status:** design approved by the user in chat 2026-12-12 (lean version chosen over a heavier first draft: no
integrity seal, no database trigger, no per-feature barrier tests).
**Scope:** Backlog F-65, "Plano de segurança como ato profissional assinado". It replaces the risk theme that was
proposed and dropped (chapter 23 §2): risk enters the record only as a plan the professional writes and signs, never
inferred, extracted or suggested by a model.

## 1. Decisions

| Topic | Decision |
|---|---|
| What it is | A form with five sections, one plan per patient, versioned: a draft is edited; signing locks it; "Revisar" starts a new draft copied from the signed version; signing that draft supersedes the previous version, which stays readable. |
| Sections | Warning signs; coping strategies; people and services to contact; means restriction; review date. Generic, not a copy of any copyrighted form (user rule 2026-12-12: only free commercial use). |
| Suggested contacts | A first plan starts with editable rows: CVV 188, SAMU 192, "CAPS de referência" (no number). |
| Patient copy | PDF of a signed version, generated on request, handed to the patient by the professional outside the system. |
| Barriers | By construction: the plan lives in its own table and only its module reads it. No AI path, dossier, sharing, search, analysis or quotes code touches it. The account export includes every signed version (signed and superseded) as a PDF in the patient folder; drafts are not exported (user decision 2026-12-12). |
| Review date | Required to sign; past it, the block shows "Revisão vencida". No notification. |
| Retention | Deleted with the patient on discard (record retention). |

## 2. Data

Migration `design/migrations/2026-12-12-safety-plan.sql` (idempotent, appended to `anamnys-db-script.sql` and to the
migration-test chains):

- `SafetyPlans`: `Id` uuid PK, `ProviderId`, `PatientId` (composite FK to `Patients`, cascade), `Version` int,
  `Status` text (`draft`, `signed`, `superseded`), `WarningSigns` text, `CopingStrategies` text, `Contacts` jsonb
  (array of `{ name, phone, note }`), `MeansRestriction` text, `ReviewOn` date null, `CreatedAt`, `UpdatedAt`,
  `SignedAt` null, `SignedByName` null, `SignedByCrp` null, `SupersededAt` null.
- Unique (`PatientId`, `Version`); partial unique indexes: at most one `draft` and one `signed` per patient; check on
  `Status`.
- `AccessLogs` resource check and `ReadLogKinds.Resources` gain `safety_plan` (S-2 coverage test requires every
  `/api/phi` read route to declare its kind).

## 3. Rules (`SafetyPlans/` module)

- **Create draft:** refused if a draft exists. Version = last + 1. Copies the signed version if there is one;
  otherwise empty sections and the suggested contacts.
- **Update draft:** text fields at most 4,000 characters; at most 20 contacts, each with a name. Archived patient:
  refused.
- **Discard draft:** deletes the draft only.
- **Sign:** needs at least one non-empty section and a review date today or later. Sets `signed`, `SignedAt`, name
  and CRP from the provider profile; the previous signed version becomes `superseded`. One `SaveChanges`.
- Signed and superseded versions are never updated by the module (enforced in code and tests).
- **PDF:** signed or superseded versions only; QuestPDF, not stored; patient name, professional, CRP, signing date,
  version, the sections, review date.
- Provider scoping on every query; 404 for another provider's patient; 401 first; `no-store`.

## 4. API (`/api/phi`, provider realm)

- `GET patients/{patientId}/safety-plan` → `{ current, draft, history: [{ id, version, signedAt, supersededAt }] }`
- `GET patients/{patientId}/safety-plan/versions/{id}` → plan
- `POST patients/{patientId}/safety-plan/draft` (201) · `PUT .../draft` · `DELETE .../draft` (204) ·
  `POST .../draft/sign`
- `GET patients/{patientId}/safety-plan/versions/{id}/pdf`
- Plan = `{ id, version, status, warningSigns, copingStrategies, contacts, meansRestriction, reviewOn, signedAt,
  signedByName, signedByCrp, supersededAt, reviewOverdue }`. Errors: `409 draft_exists`, `409 no_draft`, `422` field
  errors. GET routes `.LogsRead("safety_plan")`. Documented in `anamnys-aspire.Server.http`.

## 5. Provider UI

Patient record, "Resumo" tab, block "Plano de segurança":

- No plan: one line on what it is (a professional act; the system never detects risk) and "Criar plano".
- Draft: form (four text sections, contact rows with add/remove, review date), save, "Assinar" with a confirmation,
  "Descartar rascunho".
- Signed: read-only view, "Revisão vencida" when past, "Revisar", "Baixar PDF", "Versões anteriores".
- Copy in `pt.json`; no colours or words of risk level.

## 6. Discard

`DiscardService` deletes the patient's `SafetyPlans` with the other patient tables.

## 7. Testing

- Migration: idempotent, constraints.
- Rules: draft lifecycle, revision copies the signed version, sign requirements, one draft / one signed, supersede,
  signed never changes, archived patient, provider scoping, 401/404/no-store, read logging of the GET routes.
- PDF renders for signed only. Discard removes the plans.
- Provider build and lint; Vitest for the pure helpers (review overdue, contact validation).

## 8. Out of scope

Integrity seal, notifications, patient portal access, any detection or suggestion of risk.
