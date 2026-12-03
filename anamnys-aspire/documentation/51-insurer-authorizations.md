# Chapter 51: Insurer Authorizations (F-21)

How the provider records the authorizations (senhas) an insurer gives for a patient's plan, how guides draw down their
sessions, and how the system warns when one is about to run out or end. Last checked against the code on 2026-12-02
(delivery F-2 of group F, branch `feature/insurer-authorizations`, merged into `develop` on 2026-12-02). Design:
`design/specs/2026-12-02-insurer-authorizations-design.md`. Builds on chapter 50 (insurers, patient plans, TUSS catalog,
guides, batches); the guide rules there (section 8) still apply.

What a future change has to respect:

- The migration `design/migrations/2026-12-02-insurer-authorizations.sql` **must be applied before the new server starts**
  (the server joins `InsurerAuthorizations.ProviderId` in the notification list, so without it the bell fails). It is
  idempotent, runs in one transaction and is mirrored in `anamnys-db-script.sql`. It stops with an error if
  `InsurerAuthorizations` already holds rows (the table was unused). Applied to the dev database on 2026-12-02; every other
  persistent environment needs it.
- Sessions performed and the balance are **computed, never stored** (`SessionsPerformed` was dropped).
- Lock order is always guide, then authorization (section 6).
- The thresholds (2 sessions, 15 days) are constants in `AuthorizationRules`, not settings.

---

## 1. Purpose and decisions

Agreed with the user on 2026-12-02. An authorization belongs to a patient's plan: number (senha, up to 20 characters),
authorization date, TUSS code, sessions authorized, valid from and until, optional note (up to 200). A plan may have several
(a renewal after another). A draft guide links to one, the balance counts the linked guides, and four places warn the
provider. Out of scope: the renewal request itself (done in the insurer's portal), pre-submission checks (F-20, chapter 52), denials
(F-22).

## 2. Data

- `InsurerAuthorizations` gained `ProviderId`, `PatientPlanId`, `ProcedureCode`, `AuthorizationDate`, `Note`, `CreatedAt` and
  lost `SessionsPerformed`. Composite provider keys tie it to the patient, the insurer and the plan (the plan's patient and
  insurer must match the row's). Unique (`ProviderId`, `PatientPlanId`, `Number`). Checks: sessions above 0, number 1 to 20
  characters, note up to 200. A trigger refuses rows for a discarded patient.
- `TissGuides.AuthorizationId` now uses the composite key (`AuthorizationId`, `ProviderId`, `PatientPlanId`); deleting an
  authorization sets `AuthorizationId` to null. Audit action `authorization_changed` (ids only).
- The migration guard (error when the table has rows) protects against a half-defined legacy table.

## 3. Performed, balance and status

`Tiss/AuthorizationRules.cs`, pure functions:

- Performed is the number of guides linked to the authorization, in any status (the session happened). It counts guides,
  not the guide's `Quantity`.
- Balance is authorized minus performed.
- Status: **encerrada** when balance is 0 or the validity ended; **alerta** when balance is at most 2 or at most 15 days
  remain; otherwise **ativa**. `AlertBalanceSessions = 2`, `AlertDaysToEnd = 15`.
- `Covers(authorization, code, date)`: same TUSS code and the date inside the validity.

Backlog check: 12 sessions, 10 guides and 15 days left is "alerta" and yields one bell notice.

## 4. Endpoints

All under `/api/phi`, provider-scoped, 401 first, 404 for a foreign id, no-store; examples in the `.http` file.

| Endpoint | Use |
|---|---|
| `GET /patients/{id}/authorizations` | list for a patient, with `performed`, `balance`, `status`, plan and insurer |
| `GET /authorizations?status=&insurerId=` | list for the provider (Convênios tab), with the patient name |
| `POST /patients/{id}/authorizations` | create; the plan must belong to the patient, the code must be active in the provider's profession catalog |
| `PUT /patients/{id}/authorizations/{authId}` | edit; sessions may not drop below performed |
| `DELETE /patients/{id}/authorizations/{authId}` | 409 `in_use` while guides are linked |
| `GET /patients/{id}/authorizations/forecast?from=&to=` | `{ warnings: [ { code: "after_validity" or "over_balance", authorizationId, ... } ] }` for the calendar |

A patient plan cannot be deleted or change insurer while it has authorizations.

The forecast looks at the patient's saved appointments. When several authorizations cover the date it pools them and warns
only if all are exhausted. Appointments carry no procedure code, so it cannot match by code.

## 5. Linking guides

- **Draft:** after the draft guide commits, a separate step (never throws) links it to the plan's authorization with the
  same code whose validity holds the service date and that still has balance; the guide's number and date are filled from it.
- **Guide PUT `authorizationId`** (three states): absent keeps the current link (re-validated against plan, code and date),
  explicit `null` unlinks, a value links. A guide PUT is otherwise full-state, so this rule protects clients that do not
  know the field. Errors, 400: `authorization_exhausted`, `authorization_out_of_validity`, `authorization_mismatch`.
- When linked, number and date on the guide follow the authorization and are read-only. Editing an authorization's number
  reaches linked **draft** guides only; ready and batched guides keep what they carry.
- The guide detail returns `authorizationId` and `authorizationBalance`.

## 6. Concurrency

Every path locks the guide row first and the authorization row second (`FOR UPDATE`): guide PUT locks the authorization
before reading it and counting performed; the auto-link locks and re-reads it; an authorization PUT first locks its linked
draft guides in id order. A deadlock that still gets through (the retrying execution strategy gives up with
`RetryLimitExceeded` wrapping 40P01) maps to 409 `{ code: "conflict" }` on both PUTs. Twelve concurrent edits all returned
200 in the tests.

## 7. Daily job and bell

`Tiss/AuthorizationAlertJob.cs` is a `BackgroundService` with a daily `PeriodicTimer` (like the series extension job),
registered in `Program.cs`; `RunOnceAsync(db, now, ct, providerId?)` returns the counts of low and closed notices
inserted. Notices use `SubjectType` `insurer_authorization`, kinds `authorization_low` and `authorization_closed`, and
`DedupeKey` `{kind}:{authorizationId}` (the existing unique index per provider), so each kind appears once per
authorization. Discarded patients are skipped; the log carries counts only. `ProviderNotifications.ListAsync` joins the
authorizations (provider-scoped, non-discarded patient) and sets `PatientId` so the bell item opens the patient page.
Discard deletes the authorizations before the plans, deletes their notices (the count is kept) and lists them in the
disposal term.

## 8. Provider UI

- **Plans card** (`PatientPlansCard.tsx`): per plan, the active authorization (senha, code, "x de y sessões", valid until,
  badge) and an "Autorizações" dialog to list, add, edit and delete (409 shows the in-use message).
- **Convênios, tab Autorizações:** patient, insurer, code, senha, used and authorized, valid until, badge; filter default
  alerta plus ativa (client side), also todas, ativa, alerta, encerrada (`?status=`). A row opens the patient page.
- **Guide form:** select of the plan's authorizations covering code and date (plus the linked one) with balance; number and
  date read-only when linked; "Desvincular". `authorizationId` is sent only after the user changes the link. On the 400
  link errors the message appears with a "Desvincular" button. Unlinking keeps the typed senha and date on the draft (the
  provider can clear them). A ready guide's disabled select shows the authorization (senha, code, validity).
- **Calendar** (`AppointmentFormModal.tsx`, `SeriesSplitModal.tsx`): after a single create, a single edit, a new series
  (forecast over the series range: end date, count, or 182 days when open-ended) and a series split ("esta e as
  seguintes", from the occurrence's date for 182 days), the forecast is called and non-blocking warning toasts appear;
  failures are ignored. There is no drag-move in the calendar; patient self-booking does not warn.
- Deleting an authorization also deletes its bell notices (same transaction).
- **Bell:** the two kinds, Portuguese copy, link to the patient page.
- Pure helpers in `packages/shared/src/lib/authorizationFormat.ts`; API in `api/billing.ts`; copy in `pt.json`
  (`billing.authorizations.*`).

## 9. Testing

Run on 2026-12-02 with scratch databases and Aspire stopped:

- `*Authorization*` 64 passed (migration 6, rules, endpoints including 401 through the running app, guide link, concurrency
  with a 40P01 trigger and 12 concurrent edits).
- Namespace `Anamnys.Tests.Tiss` 156 passed; namespace `Anamnys.Tests.Data` 207 passed; the new discard test is in
  `DiscardServiceTests`.
- `AuthorizationAlertJobTests` 4 passed (backlog check, one notice per kind with no repeat, expired, scoping).
- `ProviderNotificationsTests` 14 (they use the shared dev database and need the migration applied).
- `packages/shared` Vitest 96 passed (13 new); provider `npm run build` and `npm run lint` clean; patient build clean.
- Not done: a whole-suite run, any browser check of the UI.

## 10. Deployment

1. Apply `design/migrations/2026-12-02-insurer-authorizations.sql` before the new server starts (applied to the dev
   database on 2026-12-02).
2. No new configuration. The job starts with the server.

## 11. Limits and known gaps

Full list in `design/gaps/2026-10-03-patient-flows-gaps.md`, block "F-2 insurer authorizations". Highlights: the calendar
warns after a single create or edit, a new series and a series split, but not for patient self-booking (no drag-move exists); the first job run emits closed notices for long-expired authorizations; the
forecast can over-warn when two authorizations cover a date; going back to draft keeps a stale authorization number until
the next save.

| What | Where |
|---|---|
| Migration | `design/migrations/2026-12-02-insurer-authorizations.sql` |
| Server | `anamnys-aspire.Server/Tiss/` (`AuthorizationRules`, `AuthorizationEndpoints`, `AuthorizationAlertJob`, `GuideDrafts`, `GuideEndpoints`), `Notifications/ProviderNotifications.cs` |
| Front | `apps/provider/src/components/billing/` (`PatientPlansCard`, `AuthorizationsDialog`), `routes/_app/convenios/`, `AppointmentFormModal.tsx`, `NotificationBell.tsx`, `packages/shared/src/lib/authorizationFormat.ts` |
| Tests | `anamnys-aspire.Tests/Tiss/` (`Authorization*Tests`) |
