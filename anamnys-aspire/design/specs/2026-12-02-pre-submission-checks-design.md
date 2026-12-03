# Pre-Submission Checks (Group F, delivery F-3: F-20)

**Date:** 2026-12-02
**Status:** Approved for implementation (user, 2026-12-02)
**Scope:** Third Group F delivery. Builds on F-1 (chapter 50: insurers, guides, batches) and F-2 (chapter 51:
authorizations). Backlog "pronto quando": sending a 47-minute session with a code that requires 50+ minutes produces a
warning before sending.

## 1. Decisions (agreed with the user, 2026-12-02)

| Topic | Decision |
|---|---|
| Source of rules | Per insurer, entered by the provider from the contract (the ANS table gives no durations). Start empty. |
| Rule fields (per insurer and TUSS code, all optional) | minimum duration (minutes); maximum sessions per patient per calendar month and/or per calendar year; requires authorization (linked, F-21); requires CID; CID must start with one of a list of prefixes (e.g. "F"); requires a document (free label, e.g. "relatório") → a confirmation item. |
| Effect of a failed check | A warning the provider can dismiss, never a block. With pending warnings "Marcar como pronta" becomes "Ciente, marcar como pronta"; the dismissal is recorded. |
| Re-check | A dismissal is tied to the guide's checked inputs; if they change (procedure, date, duration, quantity, authorization, CID, plan) the check runs again and the warning comes back. |
| Where | Guide form (list of warnings), guide lists (badge with the count), batch dialog (summary of guides with dismissed warnings, not blocking). |
| Out of scope | Denial recording and statistics (F-22); attaching documents to guides (SP/SADT carries none). |

## 2. Data

Migration `design/migrations/2026-12-02-pre-submission-checks.sql` (idempotent, one transaction, mirrored in
`anamnys-db-script.sql`, appended to every migration-test chain after `2026-12-02-insurer-authorizations.sql`).

- `InsurerRules` (new): `Id`, `ProviderId`, `InsurerId` (FK Insurers, cascade; composite provider check),
  `ProcedureCode` (FK TussProcedures), `MinDurationMinutes int NULL` (1–600), `MaxSessionsPerMonth int NULL` (≥ 1),
  `MaxSessionsPerYear int NULL` (≥ 1), `RequiresAuthorization bool`, `RequiresCid bool`, `CidPrefixes text[] NULL`
  (each 1–3 chars, letter then digits), `RequiredDocument text NULL` (≤ 80), `CreatedAt`, `UpdatedAt`; unique
  (`InsurerId`, `ProcedureCode`).
- `DenialFlags` (existing, schema only): add `ProviderId` (composite provider check with the guide), `Fingerprint text
  NOT NULL` (hash of the guide's checked inputs), make `Message` nullable (messages are rendered from the rule key and
  parameters, never stored); keep `GuideId`, `RuleKey`, `RaisedAt`, `DismissedAt`; unique (`GuideId`, `RuleKey`,
  `Fingerprint`). A row exists only for a dismissal (warnings themselves are computed).
- Audit: `insurer_rules_changed`, `guide_warning_dismissed` (ids and rule keys only).
- Discard (F-06): flags go with the guides; rules belong to the insurer (not patient data).

## 3. Server

- **Pure checks** (`Tiss/GuideChecks.cs`): input = guide, plan, authorization (F-21 link), the rule for (insurer, code),
  counts of the patient's other guides with the same insurer and code in the guide's calendar month and year (any
  status except the guide itself). Output = list of `{ ruleKey, params }`: `min_duration` {required, actual},
  `max_month` {limit, count}, `max_year` {limit, count}, `authorization_required`, `cid_required`, `cid_prefix`
  {expected[], actual}, `document_required` {label}. No rule → no warnings. Duration null with a min rule →
  `min_duration` with actual null.
- **Fingerprint** = stable hash of the checked inputs (procedure, service date, duration, quantity, authorization id,
  CID, plan id, and the rule's UpdatedAt).
- **Endpoints** (`/api/phi`, provider-scoped, 401 first, 404 foreign, no-store; documented in the `.http` file):
  - `GET/PUT /api/phi/insurers/{id}/rules` (list / replace the insurer's rules; active catalog codes of the provider's
    profession only; validation per §2).
  - Guide detail and list gain `warnings: [{ ruleKey, params, dismissed }]` and `pendingWarnings: int`.
  - `POST /api/phi/tiss-guides/{id}/ready` accepts `{ acknowledgeWarnings: true }`: with pending warnings and no
    acknowledgement → `409 { code: "warnings_pending", warnings }`; with it → dismisses them (flags with the current
    fingerprint, audit) and proceeds with the existing missing-field rules.
  - Batch generation response and list include `guidesWithDismissedWarnings` (count).
- No PHI in logs or flags (no CID, values or names stored in flags).

## 4. Provider UI

- Settings → Convênios → insurer → "Regras": table per catalog code with the fields of §1 (CID prefixes as a short
  comma list; document label).
- Guide form: warnings section with Portuguese messages (e.g. "47 min; a Bradesco exige 50 min para 50000470",
  "5ª sessão no mês; limite 4", "Sem autorização vinculada", "Sem CID", "CID F32 fora do esperado (Z)", "Confirme que
  enviou: relatório"); "Marcar como pronta" → "Ciente, marcar como pronta" when warnings are pending.
- Guide lists: badge "⚠ n avisos". Batch dialog: "n guias com avisos dispensados".
- Pure helper `packages/shared/src/lib/checkFormat.ts` (+ Vitest): rule key + params → message.
- Copy in `pt.json` (`billing.checks.*`).

## 5. Testing

- Server: migration (fresh, twice, checks, composite keys, unique); rules endpoints (scoping, 401, 404, validation);
  pure checks (each rule, boundaries 49/50/51 min, month/year counts excluding the guide itself, prefixes, no rule);
  fingerprint changes on each input and on rule edit; ready flow (409 warnings_pending, acknowledge → flags + audit,
  re-check after change); batch count; backlog check: rule 50000470 ≥ 50 min, guide 47 min → warning `min_duration`
  {50, 47}.
- Front: checkFormat Vitest; build and lint.

## 6. Documentation

New chapter `documentation/52-pre-submission-checks.md`; chapters 50/51 cross-links; index; status (F-20); gaps;
Confluence.

## 7. As built (2026-12-02)

One point differs from section 3 (chapter 52): in `POST .../ready` the missing fields are checked **before** the dismissals are recorded, so a 422 `missing_fields` with `acknowledgeWarnings` leaves no dismissal (the transaction commits whatever the work saved, and a draft must not show dismissed warnings). The order is: 409 `warnings_pending`, then 422, then flags, audit and status in one transaction. The batch dialog summary (sections 1 and 4) was built as the creation toast plus the warning count in the batch list. The rules form uses the server limits (1 to 1000 sessions). An unchanged rule on a later deactivated code is kept on save. The rest was built as written.
