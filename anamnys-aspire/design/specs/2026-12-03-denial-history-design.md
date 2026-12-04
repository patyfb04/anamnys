# Denial History (Group F, delivery F-4: F-22)

**Date:** 2026-12-03
**Status:** Approved for implementation (user, 2026-12-03)
**Scope:** Fourth and last Group F delivery. Builds on F-1 (chapter 50: guides, batches), F-2 (51), F-3 (52). Backlog
"pronto quando": the practice's most frequent denial reasons are listed with counts.

## 1. Decisions (agreed with the user, 2026-12-03)

| Topic | Decision |
|---|---|
| Entry | Manual, on a submitted guide, from the insurer's statement: "Registrar retorno" → paid, or denied with one or more lines (reason, amount, optional note). |
| Reasons | Official TUSS Table 38 ("mensagens", denial reasons) from the ANS TUSS package already downloaded in F-1 (release recorded), seeded as a catalog; codes and descriptions exactly as the official file. |
| Total / partial | Sum of denial amounts = guide value → guide "glosada" (`denied`); less → "paga parcialmente" (`paid` with denials); no denial → `paid`. Amount per line > 0 and the sum ≤ guide value. |
| Appeal | Per denial: `none` → `sent` (recurso enviado, date) → `recovered` (amount ≤ denied amount, date) or `kept` (mantida). |
| Report | Convênios → Glosas: filters (period, insurer, TUSS code); top reasons with count, amount denied, amount recovered, recovery rate; totals per insurer (sent, denied, % denied); list of denials with pending appeal. |
| Out of scope | Importing the insurer's TISS return XML (demonstrativo de análise de conta) — next improvement. |

## 2. Data

Migration `design/migrations/2026-12-03-denial-history.sql` (idempotent, one transaction, mirrored in
`anamnys-db-script.sql`, appended to every migration-test chain after `2026-12-02-pre-submission-checks.sql`).

- `DenialReasons` (new catalog, not provider-scoped): `Code text PK` (as in Table 38), `Description text`,
  `CheckedAgainst text` (TUSS release), `Active bool`. Seeded with every row of the official Table 38 of the release used
  in F-1; the check tool (`tools/tuss-check`) gains a Table 38 extraction and the report
  `design/tuss/2026-12-03-table38.md` records release, URL, file hash and row count.
- `Denials` (existing, schema only): add `ProviderId` (composite provider check with the guide), `Amount numeric(10,2) >
  0`, `Note text NULL` (≤ 200), `AppealStatus text NOT NULL DEFAULT 'none'` (`none|sent|recovered|kept`), `AppealSentAt
  date NULL`, `RecoveredAmount numeric(10,2) NULL` (0 < x ≤ Amount, only when recovered), `CreatedAt`; `ReasonCode` FK
  DenialReasons; `ReasonText` stays null (descriptions come from the catalog); `ReceivedAt` = date of the insurer's
  statement (date part used); `ResolvedAt` = when recovered/kept. Guard: stop if `Denials` holds rows.
- `TissGuides`: add `ReturnedAt date NULL` (statement date) — set when the return is registered; status `paid` or
  `denied` per §1 (existing status check).
- Audit: `guide_return_registered`, `denial_appeal_changed` (ids and codes only; no notes or amounts).
- Discard (F-06): denials of the patient's guides deleted with the guides (count them in the term).

## 3. Server

- `POST /api/phi/tiss-guides/{id}/return` `{ returnedAt, outcome: "paid" | "denied", denials: [{ reasonCode, amount,
  note? }] }`: only for `submitted` guides (409 otherwise); replaces previous denials while none has an appeal (409
  `appeal_in_progress` otherwise); validates reason codes (active), amounts and sum ≤ guide value (UnitValue ×
  Quantity); sets status per §1 and ReturnedAt. `DELETE …/{id}/return` reverts to `submitted` while no appeal started.
- `PUT /api/phi/denials/{id}/appeal` `{ status: "sent" | "recovered" | "kept", sentAt?, recoveredAmount? }` with the
  allowed transitions none→sent→recovered|kept (and sent→none to undo).
- `GET /api/phi/denial-reasons?q=` (search by code or text, active only, limit).
- `GET /api/phi/denials/report?from=&to=&insurerId=&procedureCode=` → `{ topReasons: [{ code, description, count,
  amountDenied, amountRecovered, recoveryRate }], byInsurer: [{ insurerId, name, sentAmount, deniedAmount,
  deniedPercent }], pendingAppeals: [...] }` (period by ReturnedAt; sentAmount = submitted+paid+denied guides' values in
  the period).
- Guide detail/list include `returnedAt`, `denials[]` (with reason description and appeal) and `paidAmount`.
- Provider scoping, 401 first, 404 foreign, no-store; documented in the `.http` file; no PHI in logs.

## 4. Provider UI

- Guide (submitted): "Registrar retorno" dialog (statement date; Paga / Glosada; denial lines with reason search,
  amount, note; shows paid amount); after registering, the guide shows the outcome and the denial lines with appeal
  actions ("Recurso enviado", "Recuperada" + amount, "Mantida", undo).
- Convênios → new tab "Glosas": filters, top reasons table (the backlog check), totals per insurer, pending appeals.
- Lists: status labels "Paga", "Paga parcialmente", "Glosada".
- Pure helpers (`packages/shared/src/lib/denialFormat.ts` + Vitest): `guideOutcome`, `denialTotals`, `percentText`, `returnProblems` (see §7).
- Copy in `pt.json` (`billing.denials.*`).

## 5. Testing

- Server: migration (fresh, twice, guard, catalog row count equals the extracted Table 38, checks, composite keys);
  return endpoint (only submitted, sums, total vs partial status, replace, revert, appeal lock); appeal transitions;
  report (counts and sums by reason and insurer, period and filters, recovery rate, scoping); discard; backlog check:
  three denials with reason A and one with B → top reasons lists A (3) then B (1).
- Front: denialFormat Vitest; build and lint.

## 6. Documentation

New chapter `documentation/53-denial-history.md`; cross-links in 50; index; status (F-22, Group F complete); gaps (XML
return import); `design/tuss/2026-12-03-table38.md`; Confluence.

## 7. As built (2026-12-03)

A tab "Enviadas" was added to Convênios (not in the design): without it a submitted guide could not be reached from a list. The "Registrar retorno" dialog also edits an existing return (paid or denied guide, while no appeal has started). Recovered and kept record the server's date, not a typed date (only the appeal sent date is typed). The server accepts outcome "Glosada" with a partial sum and stores it as paid with denials; the dialog refuses that case and asks for "Paga" (it shows no label). The helpers in `denialFormat.ts` are `guideOutcome`, `denialTotals`, `percentText` and `returnProblems`; the recovery rate is computed by the server and the labels live in `pt.json` and `denialUi.ts`. "Recuperada" and "Mantida" go behind a confirmation, since they are final. The rest was built as written.
