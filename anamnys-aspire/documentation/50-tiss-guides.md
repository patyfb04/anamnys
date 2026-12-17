# Chapter 50: Insurance Guides in the TISS Standard (F-19)

How the provider turns signed notes of patients with a health plan into TISS SP/SADT guides, groups them in a batch per
insurer and period, and downloads the XML (validated against the official ANS schema) and a filled PDF per guide to upload
to the insurer's portal by hand. Last checked against the code on 2026-12-01 (delivery F-1 of group F, branch
`feature/insurance-billing-codes`, merged into `develop` as `a2bf8ba`; the user checked the UI in the browser on 2026-12-01; no operator portal upload yet). Design:
`design/specs/2026-11-28-tiss-guides-design.md`. TUSS check: `design/tuss/2026-11-28-tuss-check.md`. Authorizations (F-21) are in chapter 51; pre-submission checks (F-20) in chapter 52; denial history (F-22) in chapter 53. Depends on chapter 9
and 10 (the data model, the billing tables that were schema only), chapter 22 (document signing with the council), chapter
30 (discard) and chapter 38 (integrity chain; the council is part of what a sealed note carries).

What a future change has to respect:

- The migration `design/migrations/2026-11-28-tiss-guides.sql` **must be applied before the new server starts**. It renames
  `Providers.CrpNumber`/`CrpRegion`, and the server now selects the new columns on every provider load, so without it
  sign-in and every provider endpoint fail. It is idempotent. It was applied to the dev database in steps on 2026-11-29
  (council), 2026-11-30 (billing tables, `TissGuides.CardNumber`) and 2026-12-01 (`TissGuides.AuthorizationDate`,
  `Providers.CouncilUf`); every other persistent environment needs the whole file.
- Nothing is invented on a guide: a value the provider has not given (price, authorization date, council UF, CBO) makes the
  guide "not ready" or the batch refuses it (section 8). Fixed defaults exist only where the standard names them (section 11).
- No guide content (card, CID-10, authorization number, value, patient name) enters a log line or an audit value; validator
  messages carry the element path and a fixed text, never the offending value.
- The committed XSD files under `Tiss/Schemas/4.03.00/` are compared against a recorded SHA-256 and must stay `-text` in
  `.gitattributes` (they are CRLF). The validator never touches the network.
- The version constants live in one place, `TissStandard` (`4.03.00`), and in the catalog's `CheckedAgainst` (`202609`).

---

## 1. Purpose and decisions

Agreed with the user on 2026-11-28 (scope), 2026-11-29 and 2026-11-30 (follow-up decisions). Group F is built "with a
caveat" (2026-11-03): we check the TUSS codes ourselves against the ANS table and list the differences for the user (D-04);
whether an insurer's portal accepts the file can only be confirmed by the user.

| Topic | Decision |
|---|---|
| Output | A TISS XML batch (lote de guias), validated against the official 4.03.00 XSD, **and** a filled PDF per guide, for portals that only accept typing or printing. |
| Professions | Psychology and physiotherapy. The council is generalised: type (CRP or CREFITO), number and region, plus the UF for the guide (section 3). |
| Workflow | A draft guide is created when a note of a patient with a primary plan is signed; the provider reviews it and marks it ready; "Gerar lote" per insurer and period; sending is manual (portal upload) and the provider marks the batch as sent. |
| CID-10 | Optional, typed by the provider, and **not printed or sent**: the 4.03.00 SP/SADT guide has no CID element (section 8). |
| Guide type | SP/SADT only. Consulta, honorários and other guide types are out of F-1. |
| Registration | The Keycloak registration form stays CRP-shaped ("Número do CRP"); a physiotherapist fixes the council in the profile (a gap, section 15). |
| Consent term | Clause 6 for a CREFITO provider names COFFITO instead of the CFP (section 3). |
| TUSS catalog | D-04 check against Table 22 202609; 32 codes seeded (section 5). |
| Out of F-1 | Authorization balance (F-21), pre-submission checks (F-20), denials (F-22, chapter 53), sending through an insurer webservice, guide types other than SP/SADT, physiotherapy session packages. |

Next deliveries: F-2 = F-21 (authorizations), F-3 = F-20, F-4 = F-22.

---

## 2. Data

All in `design/migrations/2026-11-28-tiss-guides.sql` (idempotent, one transaction, mirrored in `anamnys-db-script.sql`,
appended to every migration-test chain after `2026-11-27-session-marks.sql`). Section 1 of the file is the council, section
2 the billing tables.

- **Providers:** `CrpNumber` → `CouncilNumber`, `CrpRegion` → `CouncilState` (renamed, values kept); `CouncilType`
  (`CRP`, `CREFITO`, backfilled `CRP` where a number existed); the old pair check becomes "type, number and state all null
  or all set"; `CboCode` (6 digits, backfilled from the specialty: 251510 for mental health, 223605 for physical therapy,
  sourced in the file from the official CBO csv); `CouncilUf` (27 UF acronyms, check, no backfill).
- **Insurers** (existing): `ProviderCode` (the provider's code at the insurer, at most 14 characters), `ArchivedAt`,
  `AnsRegistry` check (6 digits), unique (`Id`, `ProviderId`).
- **TussProcedures** (new catalog, not provider-scoped): `Code` (8 digits), `Description`, `Profession`, `TussTable`
  (`22`), `MinDurationMinutes` (all null today), `CheckedAgainst`, `Active`.
- **InsurerPrices:** (`InsurerId`, `ProcedureCode`, `ValidFrom`) unique; `UnitValue` above zero.
- **PatientPlans:** `InsurerId` (restrict), `CardNumber` (1 to 20), `PlanName`, `ValidUntil`, `IsPrimary` (partial unique
  index: one primary per patient), composite provider checks.
- **TissGuides** (existing): `ProviderId`, `PatientId`, `PatientPlanId`, `InsurerId`, `NoteId` (unique, one guide per note),
  `SessionId`, `ProcedureCode`, `ServiceDate`, `DurationMinutes`, `Cid10` (check `^[A-Z][0-9]{2}(\.[0-9]{1,2})?$`),
  `AuthorizationNumber` (at most 20), `AuthorizationDate`, `Quantity`, `UnitValue`, `CardNumber` (snapshot, section 9),
  `GuideNumber` (unique per provider), `BatchId` (set null), `ReadyAt`, `CreatedAt`. Status keeps `draft`, `ready`,
  `submitted`, `paid`, `denied`; F-1 uses the first three; `paid` and `denied` are F-22 (chapter 53).
- **TissBatches:** `BatchNumber` (per provider), `PeriodFrom`, `PeriodTo`, `TissVersion`, `XmlObjectKey`, `PdfObjectKey`
  (a zip), `Hash`, `SentAt`, `FilesRemovedAt`.
- **Audit actions:** `insurer_changed`, `patient_plan_changed`, `tiss_guide_changed`, `tiss_batch_generated`,
  `tiss_batch_downloaded`, `tiss_batch_sent` (ids, field names and codes only).
- `Patients_not_discarded` triggers guard `PatientPlans` and `TissGuides`. `BillingCodes`, `Denials`, `DenialFlags`,
  `InsurerAuthorizations` stay schema only.

---

## 3. The professional council

- The provider profile holds `CouncilType`, `CouncilNumber`, `CouncilState` (the council **region**, kept for printing such
  as "CRP 06/12345"), `CouncilUf` (the state acronym) and `CboCode`. Type, number and region are all set or all empty.
- The UF is separate because a region does not map to one state (a CRP region can span several), and the guide needs the
  IBGE state code (dm_UF). We did not guess it: **every provider fills the UF once** before a guide can be ready.
- CBO is a select limited to the council's list: CRP 251510 and 251545 (only these two psychology CBOs are in the TISS
  domain dm_CBOS of 4.03.00; the others of the CBO table would fail the XSD), CREFITO 223605, 223625, 223630, 223635,
  223655, 223660 (all in dm_CBOS and in the official CBO csv). Changing the council resets the CBO to the profession's
  default (251510 / 223605); a save without a CBO keeps the stored one.
- `ProfessionalCouncil` (server) and `packages/shared/src/lib/council.ts` (front) hold the lists, the labels and the
  validation; `registrationDisplay` prints "CRP 06/12345" or "CREFITO 3/54321".
- Every earlier reader of the CRP switched to the council: note signing (`Notes.SignedByCrp` and `ClinicalDocuments.SignedByCrp`
  keep their column names and now hold the council registration as printed), documents,
  the consent term, exports, the dossier, the integrity report, the disposal term and the patient portal (`PortalProvider`
  gets a trailing `CouncilType`). Behaviour for existing psychologists is unchanged.
- **Consent term (chapter 44):** the provider line reads "psicólogo(a), CRP n/UF" for a CRP and "fisioterapeuta, CREFITO n/UF"
  for a CREFITO. Clause 6 ends with "o Conselho Federal de Psicologia)." for a CRP (byte-identical to before) and with "as
  normas do Conselho Federal de Fisioterapia e Terapia Ocupacional (COFFITO))." for a CREFITO, without a resolution number.
  Terms already sent or signed keep their stored text, so their hashes do not change.
- **Registration:** the Keycloak realm still asks for "Número do CRP" and the first-login provisioner writes
  `CouncilType = CRP` from the IdP claims `crpNumber` and `crpRegion` (their names are Keycloak attribute names and did not
  change). Since 2026-12-04 the form also asks the UF (`crpUf`, a select), written to `CouncilUf` (chapter 15). A
  physiotherapist sets CREFITO, number, region, UF and CBO in the profile.

---

## 4. The catalog and the check tool

`tools/tuss-check/` (net10.0, no packages, not in the solution) reads the official TUSS release, compares the candidate codes
with Table 22 and writes `design/tuss/2026-11-28-tuss-check.md` (generated; do not edit by hand). Release used: **202609**
(Padrão TISS – Setembro/2026, the newest on the ANS page on 2026-11-29), Table 22 with 5969 code rows; the report lists the
zip and workbook SHA-256. The zip is about 400 MB and the ANS server stalls, so the tool takes the downloaded zip path
(`curl -L -C -` until complete, then `dotnet run -c Release --project tools/tuss-check -- check tuss.zip <report> <date>`).

Seeded: **32 codes, 8 psychology and 24 physiotherapy**, exactly the rows in the report's `VALUES` list, with the ANS
description copied exactly and `CheckedAgainst = 202609`. After the user's validation (2026-11-29):

- Psychology: 50001221 (consulta ambulatorial em psicologia, which replaces the operators' 50000462 that does not exist in
  Table 22 202609), 50000470, 50000489, 50000497, 50000500, 50001183 and 50001191 (sessão em psicologia, individual and
  group), 50001248 (home visit).
- Physiotherapy: 50000144, 50000160, 50000195, 50000209, 50000217, 50000233, 50000713, 50000730, 50000748, 50000756,
  50000764, 50000772, 50000780, 50001078 (ambulatory) and the home-visit codes 50000241 to 50000330.
- **Left out by user decision:** RPG (50000446), Pilates, quiropraxia, hidroterapia, every hospital code, 50000519
  (reabilitação profissional) and the physicians' psychotherapy codes (group 2010). They are listed in the report, not seeded.
- A test (`TissGuidesMigrationTests`) compares the seed with the committed report. Four seeded descriptions are longer than
  150 characters; the XML cuts them to 150 (the schema type).
- Minimum durations are null for all rows (Table 22 states none), so the "most specific code by duration" rule of the spec
  never discriminates; see section 7.
- To add a code later: rerun the tool, validate the differences with the user, add a `VALUES` row to the migration (and the
  linked report), bump `CheckedAgainst` only for codes actually re-checked.

---

## 5. Insurers, prices and plans

All under `/api/phi`, provider cookie only (401 first), provider-scoped 404, `Cache-Control: no-store`. Every shape and error
code is documented at the end of `anamnys-aspire.Server.http`.

- `GET/POST insurers`, `PUT insurers/{id}`, `DELETE insurers/{id}` (204 when nothing points at it, otherwise it **archives**
  and answers 200 with `archivedAt`), `POST insurers/{id}/restore`. 400 `invalid_name`, `invalid_ans_registry` (6 digits),
  `invalid_provider_code` (at most 14), `invalid_portal_url`; 409 `duplicate_name`.
- `GET/PUT insurers/{id}/prices`: PUT replaces the whole table (400 `invalid_price`, `duplicate_price`, `unknown_procedure`,
  `inactive_code`). The price used on a guide is the latest `ValidFrom` not after the service date.
- `GET/POST patients/{id}/plans`, `PUT/DELETE .../{planId}`: a discarded or foreign patient is 404; 409
  `insurer_archived`; 409 `plan_in_use` (deleting a plan with guides, or changing its insurer); moving the primary unmarks
  the other one in the same transaction under a per-patient advisory lock, and a lost race answers 409 `primary_conflict`.
- `GET tuss-procedures?profession=` lists active codes only (400 `invalid_profession`).

---

## 6. Draft guide on signing

`GuideDrafts.CreateForNoteAsync` runs right after `NoteEditing.SignAsync` commits, in its own transaction, and **never blocks
or undoes the signing**: the whole step is wrapped, logs only the note id, the exception type and the SqlState, and returns
null. It skips when a guide already exists for the note (also a second signature of a new version), when the patient is
discarded or has no primary plan, or when the insurer is archived.

- Service date: the session's actual start (else scheduled start) on the São Paulo calendar, else the note's creation date.
- Duration: the actual minutes rounded (else scheduled).
- Procedure: psychology gets 50000470 by default; **physiotherapy gets none** (the provider chooses: 50000160 applies only
  to musculoskeletal cases and a wrong code causes a denial). `GuideRules.SuggestProcedure` only prefers a code with a
  matching `MinDurationMinutes`, which no seeded row has yet.
- Value: the price on the service date, or null (the guide cannot be marked ready).
- Number: the provider's next sequential guide number, under a per-provider advisory lock.
- Manual create: `POST /api/phi/notes/{noteId}/tiss-guide` (201 detail; 404; 409 `not_signed`, `no_plan`, `exists` with the
  guide id) for a note signed before the plan existed. Unlike the signing hook it does not swallow a database failure.

---

## 7. Guides and the ready rules

- `GET tiss-guides?status=&insurerId=&from=&to=`, `GET/PUT tiss-guides/{id}` (only `draft`; 409 `not_draft`),
  `POST .../ready`, `POST .../draft` (only `ready` and not in a batch; 409 `not_ready`, `in_batch`).
- PUT, ready and back-to-draft each run in one transaction with `SELECT ... FOR UPDATE` on the guide row, the same lock the
  batch takes, so a race gives 409.
- Coherence on every write: the plan must belong to the same provider and patient as the guide, and the insurer is taken from
  the plan. The authorization date is stored only with an authorization number (400 `invalid_authorization_date` when in the
  future).
- **Missing-field codes** (`GuideRules.MissingFields`, answered as `422 { code: "missing_fields", missingFields }` by
  `ready`, in this order): `card`, `insurer_code`, `insurer_ans` (registry not 6 digits), `procedure`, `procedure_profession` (the code
  belongs to the other profession than the council type, also refused on PUT as 400 `invalid_procedure` and in the batch),
  `value`, `council`, `council_uf`, `cbo` (outside the TISS domain counts as missing), `service_date`, `authorization_date`
  (a number without a date), `plan_expired` (plan `ValidUntil` before the service date), `insurer_archived`. The UI lists each in Portuguese with a link to where it is fixed (profile,
  settings, patient, the guide).
- The batch also refuses an insurer without the ANS registry (header path), as a second line of defence.

---

## 8. XML mapping

`TissXmlBuilder` is pure: `Prepare` turns rows into batch data or a list of errors, `Build` turns the data into the XML.
The file is written without indentation, in ISO-8859-1. Version 4.03.00, SP/SADT guide (`ctm_sp-sadtGuia`), one procedure per
guide.

| Element | Source |
|---|---|
| tipoTransacao, sequencialTransacao, numeroLote | `ENVIO_LOTE_GUIAS`, the batch number |
| origem / destino | the insurer's provider code; the insurer's ANS registry |
| numeroGuiaPrestador | `GuideNumber` |
| dadosAutorizacao (only with an authorization number) | senha = the number; dataAutorizacao = the stored authorization date, never the service date |
| numeroCarteira | the **card snapshot** on the guide, never the live plan |
| profissionalSolicitante and equipeSadt | provider name; conselhoProfissional domain 26 (CRP `09`, CREFITO `05`), number, UF as the dm_UF IBGE code from `CouncilUf` (SP = 35), CBOS from `CboCode` |
| caraterAtendimento | `1` eletiva |
| CNES | `9999999`: the ANS rule for a provider without CNES (Componente de Conteúdo e Estrutura 202511, legend of SP/SADT field 31); providers have no CNES field |
| tipoAtendimento | `03` outras terapias for every code, except the four consultation codes (50001221, 50000144, 50001248, 50000241): `04` consulta, and then |
| tipoConsulta | `1` primeira when the patient has no earlier guide with this provider and insurer (earlier service date, or the same date created earlier; any status), else `2` seguimento |
| indicacaoAcidente, atendimentoRN | `9` não acidente, `N` |
| regimeAtendimento | `02` home visit when the catalog text says "domicil...", else `05` telessaúde when the session was online, else `01` ambulatorial |
| procedimento | table `22`, the code, the description cut to 150 |
| quantidadeExecutada, reducaoAcrescimo | the quantity, `1.00` |
| valorUnitario, valorTotal | the unit value, unit times quantity, with a dot and two decimals |
| epilogo/hash | the hash below |

Not in the XML: the patient name (removed from the schema in 4.00.00; it is printed on the PDF) and the CID-10 (the SP/SADT
execution guide of 4.03.00 has no CID element). The guide keeps the CID-10 and the form says it is not sent.

- **Hash rule** (`TissHash`): ANS, *Padrão TISS – Componente Organizacional*, September 2026, chapter IX
  "Componente de Comunicação", section "HASH MD-5" (item 148, pp. 48-49): the contents of the tags concatenated literally, tag
  and attribute names ignored, ISO-8859-1, MD5 in hexadecimal, in the epilogue. Implemented as every text node of
  `mensagemTISS` in document order, excluding the epilogue and any signature, entities resolved, lowercase hex. Whether a
  real operator's validator accepts it is verified only by a portal upload.
- **Latin-1 sanitising:** `TissXmlBuilder.Latin1` maps typographic quotes, dashes, bullets, ellipsis and exotic spaces to
  ASCII, drops zero-width characters, strips accents from other letters when that yields Latin-1, else writes `?`, so the
  file has no character references and the hash agrees with the bytes. It can lengthen a value after the length check (a
  rare schema error instead of a missing-field message).
- **Pre-XML checks** (`Prepare`, 422 `missing_values`, paths such as `guiaSP-SADT[2]/dadosBeneficiario/numeroCarteira`, fixed
  Portuguese messages): ANS registry, provider code, provider name up to 70, council type and number, UF, CBO, and per guide
  the ready rules again, the card snapshot, the catalog row, value, quantity, authorization length.

---

## 9. Card snapshot and authorization date

- The card number is copied onto the guide when it is marked ready (`TissGuides.CardNumber`) and cleared on back-to-draft.
  A guide that was sent must keep what was sent, and a card renewal must not rewrite history; plan edits never touch ready,
  batched or submitted guides. The detail shows the snapshot once the guide is not a draft.
- The authorization date is a field of the guide, required when a number is given (the schema requires `dataAutorizacao` with
  a senha). F-21 will replace the typed number and date with a link to a real authorization.

---

## 10. XSD validation

The official 4.03.00 files are committed in `anamnys-aspire.Server/Tiss/Schemas/4.03.00/` (seven `.xsd`, `SOURCE.md` with
the URL, download date, zip hash and each file's SHA-256; the communication component zip is 202511, still the one linked
from Setembro/2026). `TissSchemaValidator` compiles an `XmlSchemaSet` once from that folder only. `xmldsig-core-schema.xsd`
has a DOCTYPE, so the validator uses `DtdProcessing.Parse` with `LocalSchemaResolver`, which opens only files of that folder
(`File.OpenRead`) and answers anything else, such as the W3C DTD, with an empty stream. A test asserts every opened URI is
in the folder and the W3C one was refused. Errors carry the element path (guide index included) and the .NET message with
the offending value and the element's own text redacted. The `.wsdl` files and the 01.06.00 monitoring schemas were not
copied.

---

## 11. PDFs

`GuidePdf` (QuestPDF, A4 landscape, one page per guide) prints the numbered fields of the ANS paper SP/SADT guide from the
same batch data as the XML (1, 2, 3 to 7, 8, 10, 12, 13 to 19, 21 to 23, 29 to 31, 32, 33, 91, 36 and 39 to 42, 45 to 47, 50
to 55, 59, 65, and the signature lines 66 to 68). The ZIP holds `guia-<number>.pdf`. A mismatch between the paper form and a
specific insurer's own form is possible; the PDF follows the ANS form.

---

## 12. Batches

`BatchService.GenerateAsync` runs in one transaction:

1. `RetentionClock.LockAsync(provider)`, the advisory lock the discard also takes first.
2. The `ready` guides of the insurer and period with no batch, `SELECT ... FOR UPDATE`: a concurrent edit either lands first
   (a guide moved back to draft is left out) or waits and then gets 409.
3. `Prepare` (422 `missing_values`), `Build`, validate (422 `invalid_xml`, with the path/message list), PDFs and ZIP.
4. Upload `tiss/{provider}/{batch}.xml` and `.zip` to the private bucket, insert the batch, set `BatchId`, audit
   `tiss_batch_generated`, commit. If anything fails after an upload, the objects are deleted (unless a batch row with that id
   exists, in which case they are kept).

Limits and answers: at most 100 guides per batch (`ctm_guiaLote`; 422 `too_many_guides`), none ready is 422
`no_ready_guides`, the batch number is the provider's next. Routes:

- `POST tiss-batches {insurerId, from, to}` (201 `{id, batchNumber, guideCount}`), `GET tiss-batches` (newest first, with
  `hash`, `guideCount`, `sentAt`, `filesRemovedAt`).
- `GET tiss-batches/{id}/xml` and `/pdfs`: `{url}`, a 1-hour presigned URL, audited `tiss_batch_downloaded`; 409
  `files_removed` after a discard.
- `POST tiss-batches/{id}/sent`: the guides become `submitted`, audited; 409 `already_sent`.
- `DELETE tiss-batches/{id}`: only before it was sent; the guides stay `ready` with no batch; the files are deleted after the
  commit, best effort.

The download names are `<number>_<hash>.xml` (common operator practice, not in the ANS manual) and `lote-<number>-guias.zip`.

---

## 13. Discard (F-06)

A patient discard deletes that patient's plans and guides. A batch holding only that patient's guides is deleted; a batch that
also holds other patients keeps its row, but its XML and ZIP are removed from the store (they contain the discarded patient)
and the row gets `FilesRemovedAt`, shown as "arquivos removidos pelo descarte de um paciente". The disposal term counts
`tissBatchFilesRemoved`, `tissBatches`, `tissGuides` and `patientPlans`; the PDF lists the last three (the file count is not
printed yet).

---

## 14. Provider UI

- **Configurações > Geral:** insurers (list, create and edit, archive and restore, portal link) and a price table per
  insurer (catalog code, value, valid from — new rows default to January 1st of the current year so past sessions find a
  price; saved as a whole). The code list is filtered by the provider's profession; with
  no council set it shows a hint instead.
- **Perfil:** CRP number, CRP region (e.g. "03"), UF (27 options), CBO (the CRP list). The product covers psychology only for
  now (user, 2026-12-01): the UI has no council-type choice (always CRP) and no copy mentions CREFITO; the server, the data
  model and the catalog stay generic (CRP/CREFITO, physiotherapy codes) for a future physiotherapy group, and a stored
  CREFITO value is kept.
- **Paciente > Financeiro:** "Planos de saúde" (add, edit, delete, primary, expired badge, guide count).
- **Convênios** (sidebar): tabs Rascunhos, Prontas, Lotes. The guide form (`/convenios/$guideId`): plan, procedure, date,
  duration, quantity, value (filled from the insurer's price valid on the service date when the procedure or date changes,
  unless typed by hand; "Usar valor da tabela" button; a hint with a link when the table has no value for that code and
  date), authorization number and date, optional CID-10 with the
  note that SP/SADT does not carry it, "Salvar rascunho", "Marcar como pronta" (saves first, then lists the missing fields),
  "Voltar para rascunho". "Gerar lote" asks for insurer and period; a refusal shows the reason and each path with a readable
  label. Lotes: download XML and PDFs, "Marcar como enviado", delete.
- **Signed note:** "Criar guia TISS" or "Abrir guia" in the sign card. It finds the guide by listing all guides (the API has
  no `noteId` filter yet).
- Copy in `pt.json` (`billing.*`, `nav.convenios`); helpers (`billingFormat`: money, CID-10, path labels) in
  `packages/shared`.

---

## 15. Testing

Real counts from the delivery reports (server runs with Aspire stopped; scratch databases for the TISS classes):

- Council (task 1): `*Council*`, `*ProfileValidation*`, `*Consent*`, `*Dossier*`, `*MigrationTests*` and the AppHost-backed
  classes all pass after the dev database was migrated (for example Signing 16/16, Document 490/490, Export 78/78, PatientPortal
  9/9, ProfileEndpoint 5/5, ConsentRules 13/13, ProfessionalCouncil 30/30).
- Schema files (task 2): 2 tests (recorded SHA-256 of each XSD; the schema set compiles and declares `mensagemTISS`).
- Billing schema and discard (task 3): `TissGuidesMigrationTests` 11/11, `*Discard*` 22/22, retention trigger parity.
- Insurers, plans, guides, draft on signing (task 4): `*Tiss*` 72 total, 0 failed; regression `*Note*`, `*Integrity*`,
  `*IntakeLifecycle*`, `*Dossier*` 319, 0 failed, 2 skipped.
- XML, hash, XSD, PDF, batches (task 5): `-class *Tiss*` 108 total, 0 failed after fix round 1 (two golden XML files compared
  byte for byte, both validated; a sweep of 40 generated batches of up to 100 guides, both councils, five states, three
  regimes, special characters, all valid; hash against an independent implementation; lock tests with a held row lock and a
  held retention lock).
- Front (task 6): `packages/shared` Vitest 78 passed (7 files); provider build and lint clean; patient build and lint clean.
- Not done: a full-suite run of the branch, any browser check of the UI, and any upload to an insurer's portal.

---

## 16. Deployment

1. Apply `design/migrations/2026-11-28-tiss-guides.sql` to the environment's database **before** the new server starts.
2. The XSD files are copied to the output by the project file (`Tiss\Schemas\**`); keep `.gitattributes` `-text` for them.
3. The private bucket must be reachable (batch files); no other new configuration.
4. After the first run each provider sets council type, number, region, UF and CBO in the profile, the insurers with ANS
   registry and provider code, prices, and each patient's primary plan.

---

## 17. Limits and known gaps

Full list in `design/gaps/2026-10-03-patient-flows-gaps.md`, section "Faturamento (convênios)". Highlights: portal acceptance
and the hash are unverified with a real operator; the registration still asks for the CRP; a provider without the council UF
cannot mark a guide ready; only SP/SADT; no webservice sending; authorization date typed unless the guide links to an authorization (F-21, chapter 51); physiotherapy
techniques outside the catalog (RPG, Pilates, quiropraxia, hidroterapia, hospital codes) cannot be billed yet.

| What | Where |
|---|---|
| Migration | `design/migrations/2026-11-28-tiss-guides.sql` |
| Server | `anamnys-aspire.Server/Tiss/` (`TissXmlBuilder`, `TissHash`, `TissSchemaValidator`, `GuidePdf`, `BatchService`, `GuideDrafts`, `GuideRules`, endpoints) and `Professional council` types in `Profile/` |
| Schemas | `anamnys-aspire.Server/Tiss/Schemas/4.03.00/` and `SOURCE.md` |
| Catalog check | `tools/tuss-check/` and `design/tuss/2026-11-28-tuss-check.md` |
| Front | `apps/provider/src/components/billing/`, `routes/_app/convenios/`, `packages/shared/src/api/billing.ts`, `lib/billingFormat.ts`, `lib/council.ts` |
| Tests | `anamnys-aspire.Tests/Tiss/` (golden XML in `Tiss/Golden/`) |
