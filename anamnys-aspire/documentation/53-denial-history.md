# Chapter 53: Denial History (F-22)

How the system records what an insurer paid or denied on a submitted TISS guide, tracks the appeal of each denial, and
reports the practice's most frequent denial reasons. Last checked against the code on 2026-12-03 (delivery F-4 of group F,
branch `feature/denial-history`, merged into `develop` on 2026-12-04 at the time of writing). Design:
`design/specs/2026-12-03-denial-history-design.md`. Builds on chapter 50 (insurers, guides, batches); chapters 51 and 52
are unchanged. This is the last delivery of group F.

What a future change has to respect:

- The migration `design/migrations/2026-12-03-denial-history.sql` **must be applied before the new server starts** (the
  server reads the new `Denials` columns and `TissGuides.ReturnedAt` on every guide list and detail). It is idempotent, runs
  in one transaction and is mirrored in `anamnys-db-script.sql`. It stops with an error if `Denials` already holds rows (the
  table was unused). It was applied to the dev database on 2026-12-03; every other persistent environment needs it.
- The guide status is **derived from the amounts**, never chosen freely (section 3).
- No PHI in the audit: entries hold ids and reason codes only, never notes or amounts.
- Percentages in the API are 0 to 100 with two decimals; the front end must not multiply them again.

---

## 1. Purpose and decisions

Agreed with the user on 2026-12-03. The backlog test: the practice's most frequent denial reasons are listed with counts.

| Topic | Decision |
|---|---|
| Entry | Manual, on a submitted guide, typed from the insurer's statement. Importing the insurer's TISS return XML is not built. |
| Reasons | The official TUSS Table 38 (denial reasons), seeded as a catalog exactly as published: release 202609, 470 rows. |
| Appeal | Tracked per denial: `none`, `sent`, `recovered` or `kept`. |
| Report | Convênios, tab "Glosas": top reasons, totals per insurer, pending appeals. |

## 2. Data

- `DenialReasons` (new, not provider-scoped): `Code` (primary key, as in Table 38), `Description`, `CheckedAgainst` (the TUSS
  release), `Active`. Seeded with all 470 rows of "Tab 38" from the 202609 package, extracted by `tools/tuss-check` (modes
  `table38` and `sheets`). `design/tuss/2026-12-03-table38.md` records the release, URLs, SHA-256 of the zip and of the
  spreadsheet, and the row count. A migration test compares the catalog with that report row by row.
- `Denials` (existing table, now used): adds `ProviderId` (composite key with the guide), `Amount` (above 0), `Note` (up to
  200), `AppealStatus` (`none`, `sent`, `recovered`, `kept`), `AppealSentAt`, `RecoveredAmount` (above 0, at most `Amount`,
  only when recovered), `CreatedAt`; `ReasonCode` is a foreign key to the catalog. `ReceivedAt` holds the statement date
  and `ResolvedAt` the moment of recovered or kept. `ReasonText` stays empty: descriptions come from the catalog. A check
  ties each appeal status to its columns.
- `TissGuides.ReturnedAt` (date): the statement date, set only on `paid` or `denied` guides.
- Audit actions `guide_return_registered` and `denial_appeal_changed`.
- Discard (F-06): the denials of the patient's guides are deleted with the guides and counted in the disposal term
  ("Glosas de convênio").

## 3. Status rules

The status comes from the sum of the denial amounts compared with the guide value (unit value times quantity):

| Denial amounts | Guide status | Label |
|---|---|---|
| none | `paid` | Paga |
| less than the guide value | `paid`, with denials | Paga parcialmente |
| equal to the guide value | `denied` | Glosada |

Each amount must be above 0 and the sum cannot pass the guide value. If the request says outcome "paid" but the lines add up
to the whole value, the server answers 400 `outcome_mismatch`. The reverse is tolerated by the server only: outcome "denied" with a partial sum
is stored as paid with denials. The dialog does not allow it: with "Glosada" and a partial sum it blocks saving
(`outcome_mismatch`) and asks for "Paga"; it shows no resulting label, only the guide value, the denied total and the paid
amount. `returnedAt` cannot be in the future
or before the service date.

## 4. Endpoints

All under `/api/phi`, provider-scoped, 401 first, 404 for another provider's data, `no-store`; documented in
`anamnys-aspire.Server.http`. Return, revert and appeal lock the guide row (`FOR UPDATE`).

- `POST /tiss-guides/{id}/return` with `{ returnedAt, outcome, denials: [{ reasonCode, amount, note? }] }`: only for
  `submitted` guides, or for a `paid` or `denied` one while no appeal has started (this edits the return and replaces the
  lines). 409 `not_submitted`, 409 `appeal_in_progress`, 409 `no_value`; 400 for invalid or inactive reasons, bad amounts, a
  sum above the value, and `outcome_mismatch`.
- `DELETE /tiss-guides/{id}/return`: back to `submitted` while no appeal has started (409 `appeal_in_progress` otherwise).
- `PUT /denials/{id}/appeal` with `{ status, sentAt?, recoveredAmount? }`. Transitions: `none` to `sent`, `sent` to
  `recovered` or `kept`, and `sent` back to `none` (undo, clears the sent date). `recovered` and `kept` are final.
  `sentAt` defaults to today; `recovered` needs an amount between 0 and the denied amount. It returns the guide detail.
- `GET /denial-reasons?q=`: active reasons, searched by code or text without regard to case or accents.
- `GET /denials/report?from=&to=&insurerId=&procedureCode=`: `topReasons`, `byInsurer`, `pendingAppeals`.
- Guide list and detail carry `returnedAt`, `denials[]` (reason description and appeal) and `paidAmount` (guide value minus
  the denied sum, empty until a return is registered). The list filter accepts `paid` and `denied`.

## 5. The report

- **Period.** A guide is dated by its `ReturnedAt`; a submitted guide without a return is dated by the local date of its
  submission, so it still counts as sent. The filters are the period, the insurer and the TUSS code.
- **Sent amount** (per insurer): the value of the submitted, paid and denied guides in the period.
- **Denied %** = denied amount divided by sent amount.
- **Top reasons**: per reason code, the count, amount denied, amount recovered and **recovery rate** (recovered divided by
  denied), ordered by count, then amount, then code.
- **Pending appeals**: denials whose appeal is `none` or `sent`, that is, without a final outcome (a denial never appealed
  counts as pending). At most 500 rows.

Because of the period rule, a guide submitted in one month and returned in another moves its sent amount to the return month
when the return is registered.

## 6. Provider UI

- **Registrar retorno** dialog on a submitted guide: statement date, Paga or Glosada, denial lines (reason search, amount,
  optional note), with the guide value, the denied total and the paid amount. The same dialog edits an existing return.
- After a return, the guide shows the outcome and the denial lines with the appeal actions: "Recurso enviado", "Recuperada"
  (with the amount), "Mantida" and undo. "Recuperada" and "Mantida" ask for confirmation first, because the decision is
  final: the return can no longer be corrected or reverted. The date shown comes from `returnedAt`, not from the denial's `receivedAt`.
- Convênios gets two tabs. **Enviadas** lists submitted, paid and denied guides (without it a submitted guide could not be
  reached from a list). **Glosas** has the filters, the top reasons table, the totals per insurer and the pending appeals.
- Status labels: Enviada, Paga, Paga parcialmente, Glosada.
- Shared helpers in `packages/shared/src/lib/denialFormat.ts` (`guideOutcome`, `denialTotals`, `percentText`, `returnProblems`; the recovery rate is computed by the server and the labels live in `pt.json` and `denialUi.ts`); API calls in
  `packages/shared/src/api/billing.ts`; copy in `pt.json` under `billing.denials.*`; components in
  `apps/provider/src/components/billing/` (`ReturnDialog`, `ReturnSection`, `ReasonPicker`, `DenialReportTab`).

## 7. Testing

Run with aspire stopped, on scratch databases:

| Set | Result |
|---|---|
| `DenialRulesTests` | 22 |
| `DenialHistoryMigrationTests` | 7 |
| `DenialReturnEndpointTests` | 35 |
| `DenialAppealEndpointTests` | 24 |
| `DenialReportTests` (includes the backlog check: three denials of reason A and one of B list A (3) then B (1)) | 6 |
| Namespace `Anamnys.Tests.Tiss` | 300 |
| `*Discard*` | 24 |
| `*MigrationTests*` | 216 |
| Shared Vitest | 118 (11 in `denialFormat`) |

Provider build and lint are clean. Not run: the whole suite, a browser check.

## 8. Deployment

1. Apply `design/migrations/2026-12-03-denial-history.sql` before the new server starts (applied to the dev database on
   2026-12-03).
2. No new configuration.

## 9. Limits and known gaps

Full list in `design/gaps/2026-10-03-patient-flows-gaps.md`, block "F-4 denial history". Highlights: no import of the
insurer's return XML; recovered and kept record the server date; a guide's sent amount moves to its return month; Table 38
descriptions are trimmed of edge spaces.

| What | Where |
|---|---|
| Migration | `design/migrations/2026-12-03-denial-history.sql` |
| Table 38 report | `design/tuss/2026-12-03-table38.md`; tool `tools/tuss-check` |
| Server | `anamnys-aspire.Server/Tiss/` (`DenialRules`, `DenialEndpoints`, `GuideEndpoints`), `Retention/DiscardService.cs` |
| Front | `apps/provider/src/components/billing/`, `routes/_app/convenios/`, guide page `$guideId.tsx`, `packages/shared/src/lib/denialFormat.ts` |
| Tests | `anamnys-aspire.Tests/Tiss/` (`DenialRulesTests`, `DenialReturnEndpointTests`, `DenialAppealEndpointTests`, `DenialReportTests`), `Data/DenialHistoryMigrationTests` |
