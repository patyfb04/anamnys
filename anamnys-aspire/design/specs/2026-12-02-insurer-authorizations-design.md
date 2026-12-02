# Insurer Authorizations (Group F, delivery F-2: F-21)

**Date:** 2026-12-02
**Status:** Approved for implementation (user, 2026-12-02)
**Scope:** Second Group F delivery. Builds on F-1 (chapter 50: insurers, patient plans, TUSS catalog, guides, batches).
Backlog "pronto quando": a guide with 2 of 12 sessions left and 15 days to expire produces a warning.

## 1. Decisions (agreed with the user, 2026-12-02)

| Topic | Decision |
|---|---|
| What an authorization is | Belongs to a patient's health plan: authorization number (senha), authorization date, TUSS code, sessions authorized, valid from/until, optional note. Several per plan (e.g. a renewal after another). |
| Link to guides | A draft guide links automatically to the plan's authorization with the same code whose validity contains the service date and that still has balance; the guide's authorization number and date are filled from it. The provider can change or remove the link on a draft. |
| Counting | Sessions performed = guides linked to the authorization, any status (the session happened). Balance = authorized − performed. Computed, never stored. Linking a guide to an authorization with no balance or whose validity does not contain the service date is refused. |
| Alert thresholds | Fixed: "alerta" when balance ≤ 2 or ≤ 15 days to the end of validity (whichever first); "encerrada" when balance = 0 or validity ended. |
| Where alerts show | Notification bell (one notice when entering "alerta", one when "encerrada", never repeated); new tab Convênios → Autorizações; patient page plans card; calendar warning when scheduling. |
| Calendar | Warning only (never blocks): the appointment falls after the end of the patient's active authorization, or the sessions already scheduled within its validity exceed the balance. |
| Out of scope | Requesting the renewal (done in the insurer's portal); pre-submission checks (F-20); denials (F-22). |

## 2. Data

Migration `design/migrations/2026-12-02-insurer-authorizations.sql` (idempotent, one transaction, mirrored in
`anamnys-db-script.sql`, appended to every migration-test chain after `2026-11-28-tiss-guides.sql`).

- `InsurerAuthorizations` (existing, schema only, unused): add `ProviderId` (composite provider checks like
  `PatientPlans`), `PatientPlanId` (FK PatientPlans, restrict; plan's patient and insurer must match the row's),
  `ProcedureCode` (FK TussProcedures), `AuthorizationDate date NOT NULL`, `Note text NULL` (≤ 200), `CreatedAt`. The
  existing `Number` (≤ 20, same rule as guides), `SessionsAuthorized` (> 0), `ValidFrom`, `ValidUntil` (≥ ValidFrom) stay.
  Drop `SessionsPerformed` (derived). Unique (`ProviderId`, `PatientPlanId`, `Number`). Guard: stop with an error if the
  table holds rows (it is unused today).
- `TissGuides.AuthorizationId` (existing FK, set null) becomes provider-checked (composite) and is set by the link rules.
- Audit actions: `authorization_changed` (ids only).
- Notifications: `SubjectType = 'insurer_authorization'`, kinds `authorization_low` and `authorization_closed`, dedupe
  per authorization and kind (follow the retention-panel notices pattern).
- Discard (F-06): authorizations already deleted with the patient (existing statement); keep it and count them.

## 3. Server

- **Pure rules** (`Tiss/AuthorizationRules.cs`): `Balance(authorized, performed)`, `Status(balance, validUntil, today)` →
  `ativa | alerta | encerrada` (thresholds 2 sessions / 15 days as named constants), `Covers(auth, code, date)`.
- **Endpoints** (`/api/phi`, provider-scoped, 401 first, 404 foreign, no-store; documented in the `.http` file):
  - `GET /api/phi/patients/{id}/authorizations` and `GET /api/phi/authorizations?status=&insurerId=` (each with
    `performed`, `balance`, `status`, plan and insurer names, patient name for the list).
  - `POST /api/phi/patients/{id}/authorizations`, `PUT …/{authId}`, `DELETE …/{authId}` (409 `in_use` when guides are
    linked); validation: plan belongs to the patient, active catalog code of the provider's profession, dates, sessions
    ≥ performed on edit.
  - `GET /api/phi/patients/{id}/authorizations/forecast?from=&to=` → for the calendar: `{ warnings: [ { code:
    "after_validity" | "over_balance", authorizationId, … } ] }` given the patient's scheduled appointments.
- **Guide link:** the draft step (and the manual create) links per §1; guide PUT accepts `authorizationId` (null to
  unlink) with the same checks (400 `authorization_exhausted` / `authorization_out_of_validity` / `authorization_mismatch`);
  when linked, the guide's number/date come from the authorization (not editable on the guide).
- **Daily job:** computes statuses and inserts the bell notices with dedupe; runs with the existing scheduler pattern
  (retention panel / series extension jobs). Provider notifications list gets the new subject type (opens the patient
  page).
- No PHI in logs; audit ids only.

## 4. Provider UI

- Patient → Resumo → Planos de saúde: per plan, the active authorization with number, code, "x de y sessões", validity,
  status badge; "Autorizações" dialog to add/edit/delete.
- Convênios → new tab **Autorizações**: list with patient, insurer, code, number, used/authorized, valid until, status;
  filter by status (default: alerta + ativa).
- Guide form: authorization select (plan's authorizations covering the code and date, with balance); shows the balance;
  number/date read-only when linked.
- Calendar: when creating/moving an appointment for a patient with a plan, show the forecast warnings (non-blocking).
- Bell: the two new notice kinds with Portuguese copy.
- Copy in `pt.json` (`billing.authorizations.*`).

## 5. Testing

- Server: migration (fresh, twice, guard, checks, composite provider); rules (thresholds, boundaries 2/3 sessions,
  15/16 days, expired, exhausted); endpoints (scoping, 401, 404, 409, validation); guide link (auto-link picks the right
  authorization, none when exhausted/out of validity, PUT checks, number/date follow the link); job (one notice per
  kind, no repeats, discarded patients skipped); forecast warnings.
- Front: pure helpers (status badge, forecast messages) with Vitest; build and lint.
- Backlog check: an authorization of 12 sessions with 10 linked guides and validity ending in 15 days is "alerta" and
  produces one bell notice.

## 6. Documentation

Chapter 50 (new section "Autorizações") or a new chapter 51 if it grows; index; status (F-21); gaps; Confluence.

## 7. As built (2026-12-02)

Two points differ from the text above; the rest was built as written (chapter 51).

- **Guide PUT and `authorizationId`:** absent keeps the current link (re-validated), explicit `null` unlinks, a value links.
  The spec said only "null to unlink"; the guide PUT is full-state, so without the absent rule it would have unlinked
  clients that do not know the field.
- **Lock order:** guide first, then authorization, on every path (an authorization edit locks its linked draft guides before
  itself). A deadlock that still gets through returns 409 `conflict` on guide PUT and authorization PUT.
- Also: performed counts guides, not `Quantity`; the forecast pools covering authorizations.
