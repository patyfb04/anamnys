# Insurance Guides in the TISS Standard (Group F, delivery F-1: F-19)

**Date:** 2026-11-28
**Status:** Built 2026-12-01 on feature/insurance-billing-codes (not merged); section 8 lists where the build differs from this text
**Scope:** First of four Group F deliveries. F-1 = F-19 (insurers, patient plans, provider council generalisation, TUSS
catalog checked against the ANS table, SP/SADT guides from signed notes, TISS XML batch + PDFs). F-2 = F-21
(authorizations), F-3 = F-20 (pre-submission checks), F-4 = F-22 (denial history). Group F is built "with a caveat"
(user, 2026-11-03): TUSS codes are checked by us against the ANS table and the differences are listed for the user (D-04).

## 1. Decisions (agreed with the user, 2026-11-28)

| Topic | Decision |
|---|---|
| Output | TISS XML batch (lote de guias) validated against the official XSD **and** a filled PDF per guide (portals that only accept typing, or printing). |
| Professions | Psychology **and** physiotherapy. The provider's council is generalised (CRP → council type + number + state, so physiotherapists use CREFITO). |
| Workflow | A draft guide is created when a note of a patient with a health plan is signed; the provider reviews and marks it ready; "Gerar lote" per insurer and period produces XML + PDFs; sending is manual (portal upload); the provider marks the batch as sent. |
| CID-10 | Optional on the guide, typed by the provider; **not sent or printed** (the 4.03.00 SP/SADT guide has no CID element, see section 8). |
| TISS version | Communication component **4.03.00** (mandatory for XML from the July 2026 billing cycle); TUSS terminology from the ANS release in force (202609 at the time of writing). Version constants live in one place. |
| Out of F-1 | Authorization balance and alerts (F-21), pre-submission checks (F-20), denials (F-22), sending through an insurer webservice, guide types other than SP/SADT (Consulta, honorários), physiotherapy session packages. |

## 2. Data

Migration `design/migrations/2026-11-28-tiss-guides.sql` (idempotent, one transaction, mirrored in
`anamnys-db-script.sql`, appended to every migration-test chain after `2026-11-27-session-marks.sql`).

- **Providers — council.** Rename `CrpNumber` → `CouncilNumber`, `CrpRegion` → `CouncilState`; add `CouncilType text
  NULL` (`CRP`, `CREFITO`; check), backfilled `CRP` where a number exists; the existing pair check becomes "type, number
  and state all null or all set". Add `CboCode text NULL` (6 digits; check), backfilled from `Specialty`
  (`MentalHealth` → psicólogo clínico CBO, `PhysicalTherapy` → fisioterapeuta geral CBO; the exact CBO codes are
  confirmed against the CBO table in the catalog task and written in the migration with their source).
- **Insurers** (existing, schema only): add `AnsRegistry` check (6 digits), `ProviderCode text NULL` (the provider's
  code at that insurer, "código na operadora"), `ArchivedAt timestamptz NULL`. Provider-scoped as today.
- **InsurerPrices** (new): `ProviderId`, `InsurerId` (FK, cascade), `ProcedureCode` (FK to the catalog), `UnitValue
  numeric(10,2) > 0`, `ValidFrom date`; unique (InsurerId, ProcedureCode, ValidFrom).
- **TussProcedures** (new, catalog, not provider-scoped): `Code text PK` (8 digits), `Description`, `Profession`
  (`psychology`, `physiotherapy`), `TussTable text` (`22`), `MinDurationMinutes int NULL`, `CheckedAgainst text` (ANS
  release, e.g. `202609`), `Active bool`. Seeded by the migration only with codes confirmed in the D-04 check (§4).
- **PatientPlans** (new): `ProviderId`, `PatientId` (FK, cascade, composite provider check), `InsurerId` (FK, restrict),
  `CardNumber text` (≤ 20), `PlanName text NULL`, `ValidUntil date NULL`, `IsPrimary bool`, `CreatedAt`; at most one
  primary per patient (partial unique index).
- **TissGuides** (existing, schema only): add `ProviderId` (composite provider checks), `PatientId`, `PatientPlanId`
  (FK, restrict), `ProcedureCode` (FK catalog), `ServiceDate date`, `DurationMinutes int NULL`, `Cid10 text NULL`
  (format check), `AuthorizationNumber text NULL` (≤ 20; F-21 later links `AuthorizationId`), `Quantity int DEFAULT 1`,
  `UnitValue numeric(10,2)`, `BatchId uuid NULL` (FK TissBatches, set null), `ReadyAt`, `CreatedAt`. `GuideNumber` =
  the provider's sequential number ("número da guia no prestador"), unique per provider. Status values keep the existing
  check (`draft`, `ready`, `submitted`, `paid`, `denied`); F-1 uses `draft`, `ready`, `submitted`. One guide per note.
- **TissBatches** (new): `Id`, `ProviderId`, `InsurerId`, `BatchNumber` (sequential per provider), `PeriodFrom`,
  `PeriodTo`, `TissVersion` (`4.03.00`), `XmlObjectKey`, `PdfObjectKey` (zip of the guide PDFs), `Hash` (the TISS
  epilogue hash), `CreatedAt`, `SentAt NULL`.
- **Audit actions** (`AuditEntries_subject_ck`): `insurer_changed`, `patient_plan_changed`, `tiss_guide_changed`,
  `tiss_batch_generated`, `tiss_batch_downloaded`, `tiss_batch_sent` (ids and codes only).
- **Discard (F-06):** patient discard deletes the patient's plans, guides, and batches that contain only that patient's
  guides; a batch that also holds other patients keeps its row but its stored XML and PDF files are deleted (they
  contain the discarded patient) and the batch shows "arquivos removidos pelo descarte de um paciente". `BillingCodes`, `Denials`, `DenialFlags` stay schema only.

## 3. Server

- **Council generalisation:** every reader/writer of the CRP fields switches to the council fields (signing a note with
  the council, documents, consent term, exports, provider profile/registration endpoints). The UI says "CRP" for
  psychologists and "CREFITO" for physiotherapists. Behaviour for existing psychologists is unchanged.
- **Insurers and prices:** `GET/POST/PUT /api/phi/insurers`, archive instead of delete when guides exist;
  `GET/PUT /api/phi/insurers/{id}/prices`.
- **Patient plans:** `GET/POST/PUT/DELETE /api/phi/patients/{id}/plans` (delete refused with `409` when guides use it).
- **Catalog:** `GET /api/phi/tuss-procedures?profession=` (active codes only).
- **Draft guides:** right after a note signing commits (idempotent, never blocks or rolls back the signing): if the patient has a
  primary plan, create a `draft` guide with service date and duration from the session, the procedure suggested from
  the provider's profession and duration (the most specific active catalog code; the provider may change it), the
  price valid on the service date (null if none — guide cannot be marked ready). A note signed again (new version) does
  not create a second guide.
- **Guides:** `GET /api/phi/tiss-guides?status=&insurerId=&from=&to=`, `GET/PUT /api/phi/tiss-guides/{id}` (only
  `draft`), `POST …/{id}/ready` (validates required fields: plan card, insurer provider code, procedure, value, council,
  CBO; returns the list of missing fields), `POST …/{id}/draft` (back to draft while not in a batch).
- **Batches:** `POST /api/phi/tiss-batches` `{ insurerId, from, to }` → takes all `ready` guides of that insurer and
  period, builds the XML (`TissXmlBuilder`, pure: guides + provider + insurer → XML string), computes the epilogue hash as
  the standard prescribes, **validates against the official 4.03.00 XSD** (`TissSchemaValidator`; a validation error
  stops the batch and returns the messages), renders the PDFs (QuestPDF, SP/SADT layout), stores both in the private
  bucket; the guides stay `ready` with `BatchId` set until the provider marks the batch sent, then become `submitted`. `GET /api/phi/tiss-batches`, `GET …/{id}/xml` and `…/{id}/pdfs` → 1-hour presigned URLs
  (audited), `POST …/{id}/sent`, `DELETE …/{id}` (only before sent; frees the guides).
- **XSD files:** the official ANS 4.03.00 schema files are committed under `anamnys-aspire.Server/Tiss/Schemas/4.03.00/`
  with a `SOURCE.md` (URL, download date, SHA-256 of each file). No network access at runtime.
- No PHI in logs (ids, counts, codes only); exceptions from validation carry schema messages, never values.

## 4. TUSS check (D-04)

- `tools/tuss-check/` (script, not part of the server; it takes the path of the downloaded zip, see section 8): reads the official ANS TUSS release (Tabela 22, version in
  force), parses it, and compares with `TussProcedures` seed rows: code exists, description matches, active/vigência.
  Output `design/tuss/2026-11-28-tuss-check.md` committed: each catalog code with the ANS description and status, and a
  **differences** section for the user to validate.
- Candidate codes to check (from operator tables, not trusted): psychology 50000462 (consulta em psicologia), 50000470
  (sessão de psicoterapia individual por psicólogo), 50000489 (psicoterapia em grupo), plus couple/family and
  assessment codes if present in Tabela 22; physiotherapy 50000144 (consulta ambulatorial em fisioterapia) and the
  session/attendance codes of the 500001xx–500003xx range that Tabela 22 lists for outpatient physiotherapy. Only codes
  confirmed by the script are seeded; anything doubtful is listed, not seeded.
- Minimum durations come from the ANS guidelines (DUT) only when the table states them; otherwise null.

## 5. Provider UI

- **Configurações → Convênios:** insurers list/form (name, ANS registry, provider code, portal URL), price table per
  insurer (catalog code → value, valid from), archive.
- **Perfil / cadastro:** council type (CRP/CREFITO), number, state; CBO shown (editable from a short list for the
  profession).
- **Paciente → Planos de saúde:** add/edit plans, primary flag.
- **Guias** (new menu item "Convênios"): tabs Rascunhos / Prontas / Lotes; guide form (procedure from the catalog,
  date, duration, quantity, value, authorization number, CID-10 optional, plan); "Marcar como pronta" shows missing
  fields; "Gerar lote" (insurer + period) → result with download XML / PDFs, or the XSD errors in plain Portuguese with
  the field path; "Marcar como enviado".
- Copy in `pt.json` (`billing.*`).

## 6. Testing

- **Server:** migration (fresh, twice, backfill CRP → council, CBO backfill, checks, discard); council switch (existing
  CRP flows unchanged — note signing, documents, consent term, export); insurers/prices/plans endpoints (scoping, 401,
  404, 409); draft guide on signing (with/without plan, re-sign no duplicate, price by date); ready validation;
  `TissXmlBuilder` (golden XML for one psychology and one physiotherapy guide, hash); **every generated XML validates
  against the committed 4.03.00 XSD**; batch lifecycle (generate, download audited with presigned URL, sent, delete
  frees guides); PDF renders.
- **Front:** pure helpers (CID-10 format, money input, missing-field messages) with Vitest; build and lint.
- **Manual:** generate a batch and upload it to an insurer's test portal if the user has one (the backlog's "pronto
  quando" — the portal accepts the guide — can only be confirmed by the user).

## 7. Documentation

New chapter `documentation/50-tiss-guides.md`; chapters touching the CRP (note signing, consent, documents, export)
updated for the council; index; status (F-19; Group F section); gaps (portal acceptance unverified; other guide types;
webservice sending); `design/tuss/…` check report; Confluence.

## 8. As built (2026-12-01): where the build differs from sections 1 to 7

- **Council:** besides `CouncilType`, `CouncilNumber` and `CouncilState` (the region, kept for printing), a separate `Providers.CouncilUf` (UF acronym, no backfill) holds the state for the guide, because a CRP/CREFITO region does not map to one state; the guide cannot be ready without it. CBO options are limited to the TISS domain: CRP 251510 and 251545, CREFITO 223605, 223625, 223630, 223635, 223655, 223660. The Keycloak registration stays CRP-shaped; a physiotherapist fixes the council in the profile. Consent clause 6 for a CREFITO names COFFITO (no resolution number).
- **Catalog (D-04):** 32 codes (8 psychology, 24 physiotherapy) from Table 22 202609, including the psychology session codes 50001183 and 50001191 and the home-visit codes by user decision (2026-11-29); the operators' candidate 50000462 does not exist in 202609, 50001221 is seeded instead. Left out: RPG, Pilates, quiropraxia, hidroterapia, hospital codes, 50000519, physicians' codes. All `MinDurationMinutes` are null. The tool takes the path of the downloaded zip (about 400 MB; the ANS server stalls) instead of downloading it.
- **Guide columns added to section 2:** `TissGuides.CardNumber` (snapshot taken on ready, cleared on back to draft; the XML never reads the live plan), `AuthorizationDate` (required with an authorization number, so no date is invented), `TissBatches.FilesRemovedAt`. `Cid10` is kept but not sent or printed. A guide stores its `InsurerId` from the plan.
- **Draft rules:** psychology gets 50000470 by default; physiotherapy gets no default procedure. `plan_expired`, `council_uf`, `authorization_date` and `insurer_archived` join the missing-field codes. Extra routes: `POST /api/phi/insurers/{id}/restore` (archive is reversible; DELETE archives whenever anything references the insurer), `POST /api/phi/notes/{noteId}/tiss-guide` (create a missed draft). Guide edits, ready and back-to-draft lock the row with `FOR UPDATE`; batch generation takes the same row locks and the retention provider lock.
- **XML:** `tipoAtendimento` 03 for every code except the four consultation codes (50001221, 50000144, 50001248, 50000241), which use 04 with `tipoConsulta` 1 or 2 from the patient's earlier guides with that provider and insurer. Fixed defaults: `caraterAtendimento` 1, `indicacaoAcidente` 9, `atendimentoRN` N, CNES 9999999 (ANS rule for providers without CNES), `reducaoAcrescimo` 1.00; `regimeAtendimento` 02 (domiciliar by catalog text), 05 (online session) or 01. Hash: ANS Componente Organizacional (September 2026), "HASH MD-5": text of all tags concatenated, tags ignored, ISO-8859-1, MD5, lowercase hex. Text is sanitised to Latin-1. At most 100 guides per batch. The XSD validator uses a local-only schema resolver.
- **Discard:** the disposal term counts `tissBatchFilesRemoved`, `tissBatches`, `tissGuides`, `patientPlans`; the term PDF lists the last three.
- **Not exercised:** the UI in a browser, and portal acceptance of the XML (user test). See chapter 50 and the gaps file.
