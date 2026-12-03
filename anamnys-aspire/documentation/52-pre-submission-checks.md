# Chapter 52: Pre-Submission Checks (F-20)

How the system warns the provider that a TISS guide may be denied before it is sent: the insurer's rules per TUSS code
(minimum duration, session limits, authorization, CID, a document), the warnings computed from them, and the dismissal
the provider records when marking a guide ready. Last checked against the code on 2026-12-02 (delivery F-3 of group F,
branch `feature/pre-submission-checks`, merged into `develop` on 2026-12-02). Design:
`design/specs/2026-12-02-pre-submission-checks-design.md`. Builds on chapter 50 (insurers, guides, batches) and chapter 51
(authorizations); the guide rules there still apply.

What a future change has to respect:

- The migration `design/migrations/2026-12-02-pre-submission-checks.sql` **must be applied before the new server starts**
  (the server reads `InsurerRules` and the new `DenialFlags` columns on every guide list and detail). It is idempotent, runs
  in one transaction and is mirrored in `anamnys-db-script.sql`. It stops with an error if `DenialFlags` already holds rows
  (the table was unused). Dev database: pending the user's OK at the time of writing; every persistent environment needs it.
- A warning never blocks anything. Warnings are **computed on every read**; only a dismissal is stored.
- `DenialFlags.Message` is never written: messages are rendered from the rule key and parameters.
- No PHI in flags or audit: a flag holds the guide id, the rule key and a hash.

---

## 1. Purpose and decisions

Agreed with the user on 2026-12-02. The backlog test: sending a 47-minute session with a code that requires 50 minutes gives
a warning before sending.

| Topic | Decision |
|---|---|
| Source of rules | Per insurer and TUSS code, typed by the provider from the contract (the ANS table gives no durations). They **start empty**: no defaults are seeded. |
| Effect | A warning the provider can dismiss. It never blocks marking ready or generating a batch. |
| Re-check | A dismissal is tied to the guide's checked inputs and to the rule; a change to either raises the warning again. |
| Out of scope | Denial recording and statistics (F-22); attaching documents to guides. |

## 2. Data

- `InsurerRules` (new): `Id`, `ProviderId`, `InsurerId` (composite provider check, cascade), `ProcedureCode` (FK to
  `TussProcedures`), `MinDurationMinutes` (1 to 600), `MaxSessionsPerMonth` and `MaxSessionsPerYear` (at least 1),
  `RequiresAuthorization`, `RequiresCid`, `CidPrefixes text[]` (each a letter followed by up to two digits), `RequiredDocument`
  (up to 80 characters), `CreatedAt`, `UpdatedAt`. Unique per (`InsurerId`, `ProcedureCode`). All limits are optional.
- `DenialFlags` (existing table, now used): adds `ProviderId` (composite key with the guide, cascade) and `Fingerprint` (not
  null, SHA-256 hex); `Message` becomes nullable and stays empty. A row exists **only for a dismissal**. Unique per
  (`GuideId`, `RuleKey`, `Fingerprint`).
- Audit actions `insurer_rules_changed` (written only when a rule was added, removed or edited) and `guide_warning_dismissed`
  (one entry per dismissed rule key; the detail is the guide id and the rule key).
- Discard (F-06): flags go with the guide; rules belong to the insurer and are not patient data.

## 3. Checks and parameters

`Tiss/GuideChecks.cs` is a pure function of the guide (its procedure, date, duration, quantity, CID and the plan and authorization ids it carries), the rule for (insurer, code) and the two counts below. It does not read the plan or authorization objects; a typed `authorizationNumber` without an F-21 link still warns `authorization_required`. Without a rule there are no warnings.

| Rule key | Raised when | Parameters |
|---|---|---|
| `min_duration` | duration under the minimum, or duration empty | `required`, `actual` (null when empty) |
| `max_month` | other guides in the month reach the limit | `limit`, `count` |
| `max_year` | other guides in the year reach the limit | `limit`, `count` |
| `authorization_required` | no authorization linked | none |
| `cid_required` | CID empty | none |
| `cid_prefix` | CID does not start with a listed prefix | `expected[]`, `actual` |
| `document_required` | the rule names a document | `label` |

**Count rule.** The count is the patient's **other** guides with the same insurer and the same code in the guide's calendar
month (or year), in any status. The warning is raised when that count is greater than or equal to the limit, because this
guide is then beyond it. With limit 4 and 4 others, the parameters are `{limit 4, count 4}` and the message counts others
plus one ("5 sessões"). Later dates count as well, so in an over-limit month every guide warns, the earliest included.

Submitted guides carry no warnings in the list and detail (nothing can be acted on).

## 4. Fingerprint and re-raise

The fingerprint is the SHA-256 of: procedure code, service date, duration, quantity, authorization id, CID, plan id and the
rule's `UpdatedAt` (microsecond ticks, matching the database), joined with `|`, a null written as `-`. Date, integers and
ticks are formatted with `InvariantCulture` (a test runs it under pt-BR, en-US, th-TH and ar-SA). A warning is dismissed
when a flag exists for its (rule key, current fingerprint); any change to those inputs gives a new fingerprint, so the warning
is pending again. Saving the rules keeps `UpdatedAt` of rules that did not change (their dismissals stay valid) and stamps new
or edited ones, so an edit raises that rule's warnings again.

## 5. Ready flow

`POST /api/phi/tiss-guides/{id}/ready` with an optional `{ acknowledgeWarnings: true }`. Inside the guide lock:

1. Compute the warnings. With pending ones and no acknowledgement: `409 { code: "warnings_pending", warnings }`, nothing
   written.
2. Check the missing fields (the existing rules of chapter 50). A failure is `422 missing_fields`.
3. Only then write the dismissals (one flag and one audit entry per pending rule) and set the status, in one transaction.

Missing fields are checked **before** recording dismissals, so a 422 leaves none. This differs from the order in the first
draft of the spec and is recorded in its "As built" section: the transaction commits whatever the work saved, and a draft
must not show dismissed warnings it was never marked ready with.

## 6. Batches

Batch generation, list and "sent" responses carry `guidesWithDismissedWarnings`, the number of the batch's guides (any status)
with at least one dismissed warning. It is informational and never blocks. The list recomputes the warnings of every batched
guide on each call.

## 7. Endpoints

All under `/api/phi`, provider-scoped, 401 first, 404 for another provider's data, `no-store`; documented in
`anamnys-aspire.Server.http`.

- `GET` and `PUT /api/phi/insurers/{id}/rules`: list and replace the insurer's rules. Active catalog codes of the provider's
  profession only (when the profession is known). Limits: minutes 1 to 600, sessions per month and per year 1 to 1000 (the form uses the same bounds), at most 20 prefixes matching
  `^[A-Z][0-9]{0,2}$`, document up to 80 characters, at most 500 rows. Errors: `invalid_rule`, `duplicate_rule`,
  `unknown_procedure` (code outside the catalog), `inactive_code` (a deactivated code, refused only for a new or changed rule: an unchanged existing rule on a code that was later deactivated is kept so the other rules can still be saved), `invalid_procedure`, and 409 `conflict` (concurrent change).
- Guide detail and list: `warnings: [{ ruleKey, params, dismissed }]` and `pendingWarnings`.
- `POST .../ready` as in section 5.
- Batch responses as in section 6.

## 8. Provider UI

- Settings, Convênios, insurer, "Regras": `RulesModal`, one block per catalog code of the profession; empty rows are not sent;
  prefixes are typed as a comma or space list and upper-cased.
- Guide form: a warnings section (dismissed ones marked "dispensado"); the button reads "Ciente, marcar como pronta" while
  warnings are pending. The acknowledgement is sent only if the pending set after saving equals what the provider saw;
  otherwise the 409 is handled by refreshing the guide and showing a notice.
- Guide lists: badge "n avisos". Batch list and creation toast: "n guias com avisos dispensados".
- `packages/shared/src/lib/checkFormat.ts` turns rule key and parameters into the Portuguese message; copy in `pt.json`
  under `billing.checks.*`.

## 9. Testing

Run with aspire stopped, on scratch databases:

| Set | Result |
|---|---|
| `GuideChecksTests` (each rule, boundaries 49/50/51, counts, prefixes, fingerprint per input and per culture) | 26 |
| `PreSubmissionChecksMigrationTests` | 7 |
| Rules and warnings endpoints (`InsurerRuleEndpointTests`, `GuideWarningsTests`, including the no-op audit test) | 24 |
| Namespace `Anamnys.Tests.Tiss` | 210 |
| Namespace `Anamnys.Tests.Data` | 214 |
| `*Discard*` | 23 |
| Shared Vitest | 107 |

Provider build and lint are clean. Not run: the whole suite, a browser check.

## 10. Deployment

1. Apply `design/migrations/2026-12-02-pre-submission-checks.sql` before the new server starts (dev database: pending the
   user's OK at the time of writing).
2. No new configuration.

## 11. Limits and known gaps

Full list in `design/gaps/2026-10-03-patient-flows-gaps.md`, block "F-3 pre-submission checks". Highlights: rules start empty;
a count-based dismissal still holds when the month or year count grows; after a rule edit, ready and batched guides show
pending warnings again and the batch count leaves them out; the batch list recomputes warnings on each call.

| What | Where |
|---|---|
| Migration | `design/migrations/2026-12-02-pre-submission-checks.sql` |
| Server | `anamnys-aspire.Server/Tiss/` (`GuideChecks`, `GuideWarnings`, `InsurerRuleEndpoints`, `GuideEndpoints`, `BatchService`) |
| Front | `apps/provider/src/components/billing/RulesModal.tsx`, `routes/_app/convenios/`, guide form `$guideId.tsx`, `packages/shared/src/lib/checkFormat.ts` |
| Tests | `anamnys-aspire.Tests/Tiss/` (`GuideChecksTests`, `InsurerRuleEndpointTests`, `GuideWarningsTests`), `Data/PreSubmissionChecksMigrationTests` |
