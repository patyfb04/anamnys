# Chapter 55: Access Log and Appointment History (S-2)

How the system records who read which patient data and every change to an appointment, and how the provider sees both.
Last checked against the code on 2026-12-07 (delivery S-2, branch `feature/phi-read-logging`, not merged at the time of
writing). Design: `design/specs/2026-12-06-phi-read-logging-design.md` (section "As built" at the end). Builds on chapter 10
(`AccessLogs` table), chapter 30 (discard) and chapters 41 and 42 (appointment paths).

What a future change has to respect:

- The migration `design/migrations/2026-12-06-phi-read-logging.sql` (run after `2026-12-04-speech-markers.sql`) **must be
  applied before the new server starts**: every appointment write now inserts an `AppointmentHistory` row, and every
  logged read upserts an `AccessLogs` row. It is mirrored in `anamnys-db-script.sql`. Any test database that runs the appointment suites needs it too.
- **A new `/api/phi` GET (or a POST that returns patient content) must declare `.LogsRead(kind)` or `.NoReadLog(reason)`**,
  or `ReadLogCoverageTests` fails (section 4).
- **No content in the log:** ids, kinds, counts, times, actor and statuses only. Never a note title, a typed reason or any
  free text.
- A failure to write a read row never fails the read. A history row is written in the same transaction as the change.

---

## 1. Purpose and decisions

Agreed with the user on 2026-12-06. Proves access to a record (LGPD art. 37, CFP 001/2009 on confidentiality).

| Topic | Decision |
|---|---|
| Who sees it | Nobody on screen for now: the user removed the patient-record tab "Acessos" on 2026-12-10 (not useful day to day for a solo provider). The log keeps being written and the endpoint stays, for the dossier, incident response and a future audit view. The patient portal view waits for phase 2. |
| Granularity | One row per actor, patient, item and 15-minute window; repeated reads raise a counter. |
| Appointment changes | A "Histórico" section in the appointment panel. |
| Retention | As long as the patient's record exists; deleted by the discard (section 8). |

## 2. What is and is not logged

Logged: a read by a **signed-in provider** of one patient's data through any `/api/phi` route declared `LogsRead`, after a
2xx answer. A 4xx or 5xx is not logged. Opening an item from a list (a note from the notes list) is logged by the item
route.

Not logged:

- List and search screens that show many patients at once (patient list, calendar, notifications, guides list, the notes,
  documents and external-documents search), the provider's own settings, catalogs and own profile: declared
  `NoReadLog` (section 4).
- Multi-patient downloads: the account export download, the TISS batch XML and PDFs, the disposal-term PDF (`NoReadLog list`).
- **Reads by the patient's own cookie** (the portal): the filter acts only for a provider id. Phase 2.
- The hubs (live session, room), Keycloak login events (Keycloak keeps them), and the access-log routes themselves.
- A read of a patient that is discarded or belongs to another provider: the writer silently skips it.

## 3. Data

- `AccessLogs` (existing, was never written) gains `PatientId`, `Resource` (check on the 24 kinds, default `record`),
  `ResourceId` (the note, document, intake...; null for the record itself), `WindowStart`, `Count` (at least 1) and `LastAt`.
  Composite foreign key `(PatientId, ProviderId)` to `Patients`, `ON DELETE CASCADE`. Unique index `AccessLogs_Window_key`
  `(ProviderId, ActorType, Actor, PatientId, Resource, ResourceId, WindowStart)` `NULLS NOT DISTINCT`, which the upsert
  uses. Index `(ProviderId, PatientId, LastAt)`. For a provider read, `ActorType` is `provider`, `Actor` the provider id and
  `Scope` the resource. `staff` rows (break-glass) keep `Scope`, `TicketRef` and `AuthorizedAt`; no break-glass endpoint exists.
- `AppointmentHistory` (new): `ProviderId`, `PatientId` (composite foreign key to `Patients`, cascade), `AppointmentId` (**no
  foreign key**: the history outlives a deleted occurrence), `SeriesId`, `ActorType` (`provider`, `patient`, `system`),
  `Action` (section 6), `FromStartsAt`, `ToStartsAt`, `FromStatus`, `ToStatus`, `At`. Checks on every enum column; indexes on
  `(ProviderId, AppointmentId, At)` and `(ProviderId, PatientId, At)`.

### 15-minute grouping and upsert

`AccessLogWriter` (`AccessLog/AccessLogWriter.cs`): `WindowStart` is the read time truncated to 15 minutes in UTC. The write
is one statement, `INSERT ... SELECT FROM "Patients" WHERE` the patient belongs to the provider **and** `DiscardedAt IS NULL`
`ON CONFLICT (...) DO UPDATE SET Count = Count + 1, LastAt = GREATEST(LastAt, new)`. So the first read of a window inserts
`Count` 1 with `At = LastAt = the read`; later reads of the same actor, patient, item and window only raise `Count` and
`LastAt`, and concurrent reads merge. A foreign or discarded patient inserts nothing. The next window starts a new row.

## 4. Declaring routes: metadata, filter and coverage test

Files in `anamnys-aspire.Server/AccessLog/` (namespace `Anamnys.Server.AccessLogs`, plural, to avoid the entity name):

- `ReadLogMetadata.cs`: `.LogsRead(kind)` and `.NoReadLog(reason)` endpoint extensions; both **throw** on an unknown kind or
  reason (`ReadLogKinds.Resources` holds the 24 kinds, `ReadLogKinds.Reasons` the five: `list`, `settings`, `catalog`,
  `own_profile`, `access_log`).
- `ReadLogFilter.cs`: `AddReadLog()` is added once to the `/api/phi` group. After the handler, only for a `LogsRead` route, a
  2xx result and a signed-in provider (`PatientRecordEndpoints.ProviderIdAsync`), it writes through `IAccessLogWriter`.
  Failure: logged as `Access log write failed: {Resource} {ExceptionType}` (EventId 4701) and swallowed. A `LogsRead` route
  that succeeds with no known patient logs warning 4702 with the route pattern only.
- `ReadLogTargets.cs`: `ReadSubject` and the provider-scoped primary-key lookup used by the deferred form.
- `PhiApi.cs` (`MapPhiApi()`): the `/api/phi` group and every `Map*Endpoints` call, extracted from `Program.cs` so the
  coverage test maps exactly what the server maps.

### Where the patient comes from

1. The route value `patientId`, when the route has one (no code in the handler).
2. **`http.ReadOf(patientId, resourceId)`** (direct): the handler states the patient of a row it already loaded.
3. **`http.ReadOf(ReadSubject.X, id[, resourceId])`** (deferred): for handlers whose shared service hides the loaded row. The
   filter resolves the patient with **one extra provider-scoped primary-key lookup after the 2xx** (the spec said "no extra
   query"; accepted, one indexed read). Subjects: `Note`, `Document`, `ExternalDocument`, `Intake`, `RecordingConsent`,
   `Dossier`, `Guide`, `Disclosure`. Used on integrity, quotes by note, marks, speech markers of a note, themes, guide,
   dossier receipt, token and download, external document open, facts and medication draft, intake detail and transfers, consent document,
   shares and the term open.

### Coverage test

`anamnys-aspire.Tests/AccessLog/ReadLogCoverageTests.cs` (4 tests, pure: no server, no database) maps the group through
`MapPhiApi()` on a bare `WebApplication` and reads the `EndpointDataSource`. It fails when:

- a GET, or a POST in the content-POST allowlist, has neither `LogsRead` nor `NoReadLog` or has both;
- the allowlist names a POST that does not exist;
- a route that is neither a GET nor an allowlisted POST carries a declaration;
- an access-log route is itself logged.

The allowlist (`ContentPosts`, 12 entries) holds the POSTs that return patient content: the four searches, `record-search`,
the note and document exports, external-document open, account-export download, dossier download, disclosure-term open and
`themes/suggest`. The theme locate POST is not listed: it answers 202 and reveals no content.

### How to declare a new route (recipe)

1. Add the route to a `Map*Endpoints` that `PhiApi.MapPhiApi()` already calls (or add the call there).
2. If it reads one patient's data, end it with `.LogsRead("<kind>")`. Pick the kind from the table below; adding a kind
   means the migration check, `ReadLogKinds.Resources`, `accessLogFormat.ts` and its test.
3. If the route has no `{patientId}` value, call `http.ReadOf(patientId, resourceId)` from the row you loaded; if a service
   hides the row, use `http.ReadOf(ReadSubject.X, id)` (add a subject and its lookup in `ReadLogTargets` if none fits).
4. If it is out of scope, end it with `.NoReadLog("list" | "settings" | "catalog" | "own_profile" | "access_log")`.
5. If it is a POST that returns patient content, also add it to `ContentPosts` in `ReadLogCoverageTests`.
6. Run `*ReadLogCoverage*` and `*ReadLogFilter*` (pure, seconds).

### Route to kind (96 declared routes when S-2 shipped; F-65 added the safety-plan routes)

| Kind | Routes (under `/api/phi`) |
|---|---|
| `record` | `providers/me/patients/{patientId}`, `.../appointment-series` (patient and `providers/me/appointment-series/{id}`), `.../record-search` |
| `note` | `providers/me/notes/{noteId}`, `.../themes/`, `POST .../themes/suggest`, `patients/{id}/note-candidates` |
| `quotes` | `providers/me/notes/{noteId}/quotes`, `patients/{id}/quotes` |
| `marks` | `notes/{noteId}/marks/` |
| `speech_markers` | `notes/{noteId}/speech-markers` (deferred `ReadOf(ReadSubject.Note, noteId)`), `patients/{patientId}/speech-markers` (F-47a) |
| `integrity` | `notes/{noteId}/integrity`, `documents/{documentId}/integrity` |
| `document` | `providers/me/documents/{documentId}`, `patients/{id}/documents` |
| `export` | `POST` note export, `POST` document export |
| `share` | `documents/{id}/shares`, `POST disclosure-authorizations/{id}/term/open` |
| `external_document` | `patients/{id}/external-documents`, `POST external-documents/{id}/open` |
| `facts` | `patients/{id}/declared-facts`, `external-documents/{id}/facts` and `.../medication-draft` |
| `intake` | `patients/{id}/intakes`, `intakes/{id}`, `intakes/{id}/transfers` |
| `scales` | `patients/{id}/scales` |
| `analysis` | `patients/{id}/analysis`, `plan-adherence` |
| `timeline`, `attendance` | `patients/{id}/timeline`, `patients/{id}/attendance` |
| `consent` | `patients/{id}/recording-consent` (and `/preview`), `recording-consents/{id}/document` |
| `excerpt` | `providers/me/excerpts/{id}` |
| `plans`, `authorizations` | `patients/{patientId}/plans/`, `patients/{patientId}/authorizations/` and `/forecast` |
| `guide` | `tiss-guides/{id}` |
| `safety_plan` | `patients/{id}/safety-plan`, `.../versions/{id}`, `.../versions/{id}/pdf` (F-65, chapter 56) |
| `dossier` | `patients/{id}/dossiers`, `dossiers/{id}/receipt.pdf`, `.../timestamp.tsr`, `POST dossiers/{id}/download` |

`transcript` is a valid kind that no route uses yet (the transcript is read inside the note). The F-47a case-analysis
speech section is part of the `analysis` read. Everything else is `NoReadLog`: `list` (patient, note, document and external
search, calendar and appointment lists, notifications, authorizations list, denials report, TISS batches and list, exports,
shares, disposal terms, integrity report), `settings` (availability, blocks, booking policy, room, speech pause threshold `settings/speech`, retention, insurers,
intake templates, pseudonymization), `catalog` (TUSS, denial reasons, instruments, document kinds), `own_profile`
(provider profile and the patient portal reads, probe) and `access_log` (the two routes of section 7).

## 5. What the log looks like

A row says who (`actorType`), what (`resource`, `resourceId`), which patient and when (`firstAt`, `lastAt`, `count`). For
example, a provider who opens the same note at 14:02, 14:05 and 14:10 leaves one row in the 14:00 window with `count` 3,
`firstAt` 14:02 and `lastAt` 14:10; a read at 14:16 starts a row in the 14:15 window. The tab shows one sentence per row
(section 9).

## 6. Appointment history: actions per path

`Appointments/AppointmentHistoryLog.cs` only **stages** a row (`Add`, `AddStatus`, and a series overload with
`AppointmentId` null); the existing `SaveChanges` commits or rolls it back with the change. `At` is the operation's clock
(`TimeProvider`). `ToStartsAt` is the start after the change (null when the occurrence was removed); `FromStartsAt` only
when the start moved; `FromStatus` is null on creation, `ToStatus` null on removal.

| Path | Actor / action |
|---|---|
| `Appointments.CreateWithReasonsAsync` | provider / `created` |
| `UpdateWithReasonsAsync`, start moved | provider / `rescheduled` (from and to start and status) |
| `UpdateWithReasonsAsync`, same start but confirmed reset to scheduled | provider / `status_changed` |
| `UpdateWithReasonsAsync`, duration or modality only on a scheduled appointment | **no row** (limit) |
| `SetStatusAsync` to `confirmed`, `no_show` | provider / `confirmed`, `no_show` |
| `SetStatusAsync` back to `scheduled` from confirmed, attended or no-show | provider / `status_changed` |
| `CancelByProviderAsync` (also from `SetStatusAsync` and series end) | provider / `cancelled` |
| `ApplyAttendedAsync` (status, typed note or live finalize from an appointment) | provider / `attended` |
| `AppointmentConfirmations.ConfirmAsync` (token link and portal) | patient / `confirmed` |
| `NotificationWorkerSteps` auto-cancel of an overdue unconfirmed appointment | system / `cancelled` |
| `SeriesGenerator.ExtendAsync` (series create, split, daily `SeriesExtensionJob`) | system / `created` per occurrence |
| `SeriesService.CreateAsync` | provider / `series_created` (series row) |
| `SeriesService.SplitAsync` | provider / `series_split`: one series row; one row per relinked occurrence; one per removed occurrence (To null); regenerated occurrences get system / `created`. One transaction |
| `SeriesService.EndAsync` | provider / `cancelled` per occurrence + `series_ended` (series row) |
| `Blocks.CreateAsync` cancellations | provider / `block_cancelled` per appointment |

`status_changed` is the action for any status change no other action names (decided 2026-12-06: the first version recorded
the undo to `scheduled` as `rescheduled` with no `FromStartsAt`). `rescheduled` therefore always has a `FromStartsAt`.
A series row has `AppointmentId` null, `SeriesId` set, and is not shown on screen since the "Acessos" tab was removed (2026-12-10); it stays in the log.

## 7. Endpoints

Under `/api/phi`, signed-in provider only, 401 first, 404 for a foreign or unknown target, `no-store`, `.NoReadLog("access_log")`.
Documented in `anamnys-aspire.Server.http`.

- `GET /patients/{patientId}/access-log?from=&to=&page=` returns `{ items, page, hasMore }`: reads and appointment history
  merged (`UNION ALL`), `ORDER BY LastAt DESC, Id DESC`, 50 per page (fetches 51 to compute `hasMore`). `from` and `to` are
  `yyyy-MM-dd` dates in `America/Sao_Paulo`, both inclusive; default the last 90 days. 400 `invalid_range` when unparsable or
  `from` is after `to`; 404 for a foreign, unknown or discarded patient. Item fields: `kind` (`read` or `appointment`),
  `resource`, `resourceId`, `actorType`, `count`, `firstAt`, `lastAt`, `action`, `fromStartsAt`, `toStartsAt`, `fromStatus`,
  `toStatus`, `appointmentId`.
- `GET /appointments/{appointmentId}/history` returns `{ items }` oldest first (actor, action, from and to start and
  status, `at`). 404 for an appointment with neither history nor ownership by the provider.

## 8. Retention and discard

Rows live as long as the patient and the account. Both tables cascade from `Patients` and `Providers`, but **a discard keeps
the `Patients` row** (it only blanks it), so the cascade does not fire: `DiscardService` (`Retention/DiscardService.cs`)
**deletes the patient's `AccessLogs` and `AppointmentHistory` rows explicitly**, in the discard transaction. There are no
database triggers on the new tables (the retention panel test pins the existing 24 triggers). The deletes are not counted in
the disposal term (audit, not record content). `DiscardServiceTests` seeds and checks both tables. Because a discarded
patient is skipped by the writer and answers 404 on the log, a read in flight during a discard can in principle leave one
row (section 11).

## 9. Provider UI

- **Tab "Acessos" (removed from the patient record on 2026-12-10; the component is kept, unwired, for a future audit view)** (was the last tab of `apps/provider/src/routes/_app/patients/$patientId/index.tsx`,
  `?tab=acessos`): `components/accessLog/AccessLogCard.tsx`. Period filter "De" and "Até" (default the last 90 days), an
  inline message and no request when the start is after the end, 50 per page through `useInfiniteQuery` with "Carregar mais".
  Appointment entries also show a muted "dd/MM HH:mm" for when the change happened. A single note or document read links to
  `/notes/$noteId` or `/documents/$documentId`.
- **Section "Histórico"** at the bottom of the appointment panel (`components/calendar/AppointmentDetailsModal.tsx`):
  `components/accessLog/AppointmentHistorySection.tsx`, oldest first.
- Wording: pure functions in `packages/shared/src/lib/accessLogFormat.ts` (`accessLogLine`, `appointmentHistoryLine`,
  Vitest in `accessLogFormat.test.ts`, 52 cases). Dates and times in `America/Sao_Paulo`; the year only outside the current
  year. Labels around the list in `pt.json` (`patients.detail.tabs.acessos`, `accessLog.*`). Unknown actor, kind or action
  falls back to neutral wording and never throws.
- API client `packages/shared/src/api/accessLog.ts` (`accessLogApi.forPatient`, `.forAppointment`); query keys
  `["access-log", ...]` and `["appointment-history", id]`. The shared mutation hooks (`useAppointmentMutations`,
  `useSeriesMutations`, `useBlockMutations`) invalidate both roots.

Example sentences:

| Entry | Sentence |
|---|---|
| Several reads | "Você abriu a nota em 12/11 — 3 vezes, 14:02–14:10" |
| One read | "Você abriu a nota em 12/11 às 14:02" |
| List kinds | "Você abriu as notas ...", "os documentos recebidos" |
| Export | "Você exportou um PDF ..." |
| Patient confirmation | "Paciente confirmou a sessão de 20/11 15:00" (token link or portal: the history does not record which) |
| Same-day reschedule | "Sessão de 18/11 remarcada de 14:00 para 16:00 por você" |
| Other-day reschedule | "Sessão de 18/11 14:00 remarcada para 19/11 16:00 pelo paciente" |
| Back to scheduled | "Sessão de 18/11 voltou para agendada por você (era realizada)" |
| Other status change | "Sessão de 18/11 passou de confirmada para falta por você" |
| Series | "Você criou uma série de sessões a partir de 20/11 15:00", "Você encerrou uma série de sessões" |
| Block | "Você cancelou a sessão de ... ao bloquear a agenda" |

Actors: Você, Paciente, Sistema, Suporte. The read sentence says "em 12/11" (the day it was read), not "de 12/11", because
the server does not return the note's own date. Passive sentences end with the actor ("por você", "pelo paciente",
"pelo sistema", "pelo suporte").

## 10. Tests

- Pure: `ReadLogFilterTests` 22, `ReadLogCoverageTests` 4, `AccessLogPeriodTests` 1; shared Vitest 210 after the F-47a rebase (52 in
  `accessLogFormat.test.ts`); provider build and lint clean.
- Database-backed (scratch or test database): `PhiReadLoggingMigrationTests`, `AccessLogWriterTests`,
  `AccessLogQueriesTests`, `AccessLogEndpointsTests`, `AppointmentHistoryTests` (18, one per mutation path, including
  failing saves that leave no row), `DiscardServiceTests`.

## 11. Limits and known gaps

- No export of the access log, and no patient-portal view of it (phase 2).
- Break-glass endpoints still do not exist: no `staff` row is ever written.
- Patient-cookie reads (the portal) are not logged.
- A read in flight while the patient is discarded can leave one `AccessLogs` row (the writer checks `DiscardedAt` and the
  discard deletes without a lock); there are no triggers.
- Duration-only or modality-only edits on a scheduled appointment are not in the history.
- A split's regenerated occurrences get new ids, so the panel of a new occurrence starts a fresh history; the patient tab
  shows both. Removed occurrences keep theirs under the old ids.
- The patient-record history card, note creation that marks a session attended, and live finalize write history rows but do
  not invalidate the panel query; the panel refetches the next time it opens.
- `transcript` is a reserved kind with no route.
- `page` is clamped to 1..10000 (a larger page would overflow the offset).
- A deleted note or document is still linked from its read entry; its page shows its own not-found state.

## 12. Where things are

| What | Where |
|---|---|
| Migration | `design/migrations/2026-12-06-phi-read-logging.sql` (mirrored in `anamnys-db-script.sql`) |
| Read logging | `anamnys-aspire.Server/AccessLog/` (`ReadLogMetadata`, `ReadLogFilter`, `ReadLogTargets`, `AccessLogWriter`, `AccessLogQueries`, `AccessLogEndpoints`, `AccessLogContracts`), `PhiApi.cs` |
| History | `Appointments/AppointmentHistoryLog.cs`, `Data/Entities/AppointmentHistoryEntry.cs` |
| Discard | `Retention/DiscardService.cs` |
| UI | `apps/provider/src/components/accessLog/`, `packages/shared/src/lib/accessLogFormat.ts`, `packages/shared/src/api/accessLog.ts` |
| Tests | `anamnys-aspire.Tests/AccessLog/`, `Appointments/AppointmentHistoryTests.cs`, `Data/PhiReadLoggingMigrationTests.cs` |
