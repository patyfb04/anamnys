# Known gaps

**Started:** 2026-10-03 · **Last updated:** 2026-10-26
**Status:** Open. The official backlog is the Notion page "Plano de Implementação"; move
these items there when the workspace has free blocks, then delete this file.

Covers what is still missing after `2026-09-27-patient-list`, `2026-10-01-patient-records`,
`2026-10-02-patient-accounts`, `2026-10-03-portal-invitation`,
`2026-10-04-patient-portal-sessions`, `2026-10-05-provider-calendar` and
`2026-10-07-appointment-notifications`. New gaps found during
feature work are appended to the matching section.

## Pacientes

- **Patients with appointments cannot be deleted.** Any appointment, even a cancelled one,
  makes a patient undeletable (`PatientRecords.HasClinicalRecordsAsync` counts appointments),
  so archiving is the only option left.
- **Archiving leaves future appointments live.** An archived patient keeps their future
  appointments in their slots, and the portal still shows them as the next session.
- **Mobile check** of the provider-side "Portal do paciente" block and the invitation page at
  390px (the portal session pages were checked).
- **Record actions from the reference mockups not built** (2026-10-12 redesign kept only working
  features): document upload, patient dossier, clinical theme progression chart. "Agendar
  consulta" only opens the calendar.

## Calendário

### Next deliveries (from `design/specs/2026-10-05-provider-calendar-design.md`)

- **Delivery 2 — availability:** weekly working hours (`AvailabilityRules`) and blocks,
  vacation and holidays (`AvailabilityExceptions`) shown on the grid (the mockup's "Lunch
  Break").
- **Delivery 3 — recurrence:** weekly and fortnightly series (`AppointmentSeries`).
- **Delivery 4 — patient self-booking:** free slots, holds (`BookingHolds`),
  `BookingPolicies` and `ServiceOfferings` (the mockup's "All Session Types" filter and
  prices).
- **Delivery 5 — Google Calendar sync** (`CalendarConnections`; the mockup's "Synced with
  Google Calendar").
- **Month view** was left out of delivery 1.

### Behaviour to revisit

- **Undoing "Realizada" may leave `LastVisit` stale.** When no other attended visit exists,
  `LastVisit` stays on the undone date (spec section 3 semantics).
- **"Realizada" creates no clinical `Sessions` row.** `Appointments.SessionId` stays empty;
  linking an appointment to its clinical session belongs to the notes work (see "Notas
  clínicas").
- **Appointments crossing midnight** are drawn only on their start day and cut at 24:00;
  one that started the day before the visible range is returned but not drawn.
- **Time zone:** every appointment is created in `America/Sao_Paulo` because `Providers` has
  no time zone column. `zonedToInstant` corrects the offset once, so it can be an hour off
  inside a DST transition, and `offsetLabel` prints half-hour zones as "GMT+5.5". Harmless
  while everything is São Paulo (no DST since 2019).
- **No drag and drop**: rescheduling is done in the details panel.

### F-29 delivery 2 (availability, blocks, month view)

- **Past-date shading under an older version may be off.** The overlay has no "version in force" flag, so a past date under an older version that had a weekday closed may not be shaded. Cosmetic.
- **No concurrency test for the block lock** (simultaneous block writes, or a block against a booking).
- **Recurrence (delivery 3) and the Google mirror (delivery 4) are still pending.**
- **Patient booking with free slots is F-62** (patient portal); until then availability only warns the provider.
- Not checked in a browser; the migration `2026-11-09-availability.sql` is not applied to the dev database yet.
- **UI minors kept from the Task 2 review:** `MonthView` re-declares the block-kind colour mapping instead of reusing `BAND_STYLE`; `outsideReasons` falls back silently to "fora dos horários" for an unknown reason kind (hides contract drift); `AvailabilitySection` fills the hours grid once from the first data and does not re-sync after "Cancelar mudança"; no unit tests for the pure helpers (`outsideSegments`, `monthGridDays`, `overlayFor`, `describeReason`); `ApiError.body` keeps the full 409 response (patient names in the `changed` list) in memory, so no global logger may ever serialise it.

### F-29 delivery 3 (recurring appointments)

- **Monthly and free-form recurrence** are not built; a series is weekly or every two weeks.
- **Moving a series to another patient** is not possible.
- **Split summary counts closed sessions:** after a split, "N sessões já estão marcadas" also counts re-linked cancelled (or attended/no-show) sessions (`SeriesService.GenerationFactsAsync` counts every index); it should count scheduled/confirmed only.
- **Ended before the summary is sent:** a series ended (or cancelled by a split from occurrence 1) before the worker sent its `series_scheduled` gives the patient both "Sessões marcadas" and "Sessões encerradas"; the summary could be treated as stale when the series is cancelled or already over.
- **Reschedule vs split race:** a single reschedule does not take the series lock; racing a split on the same occurrence can hit a deleted row and surface as a 500 (single-user practice, rare).
- **Split invalidates sent confirmation links:** moving occurrences are deleted and regenerated, so a confirmation request already e-mailed for one of them stops working; only the new summary is sent (documented in chapter 42).
- **The 520-occurrence cap is silent**, and some validation messages are duplicated from the single-appointment form.
- **Skipped occurrences are not retried**: a taken slot is reported (response, bell notice) and the provider books that week by hand.
- **Only the first occurrence goes through the outside-availability check.**
- **Series confirmation lead** is `max(48 h, AutoCancelHours + 24 h)`: patients of providers with long auto-cancel windows are asked earlier than 48 h.
- **Unused `pt.json` keys:** `series.patient.empty` and `series.createdFuture`.
- Not checked in a browser yet (the user tests it next). The migration `2026-11-10-appointment-series.sql` is applied to the dev database (2026-11-10) and the full suite passed (2073, 0 failed).
- **Confluence update pending.**

### UI polish

- **Accessibility:** the Dia/Semana toggle has no `aria-pressed`, today's header no
  `aria-current="date"`, the modality icon no `role="img"`; the patient search field and the
  cancellation reason have no label; creating by clicking the grid is mouse-only (the "Nova
  consulta" button is the keyboard path); cancelled cards have low contrast.
- **Grid layout:** with a visible scrollbar (Windows) the header columns drift from the body
  columns (`scrollbar-gutter: stable` on both); while a new week loads, the previous week's
  appointments can briefly stretch the hour range.
- **Form errors:** a 400 on a field with no visible error slot (time, modality) shows
  nothing; status changes show a generic toast for 400/422 instead of the server message;
  an empty duration field becomes 0.
- **Mobile tab bar:** with the new "Agenda" tab there are four tabs, so the raised "Nova nota"
  button is third of four instead of centred.

### Verification and tests

- **Manual browser check of delivery 1 is still pending:** create, reschedule and every status
  action; the "Horário já ocupado." toast; cancel then rebook the same slot (the new card must
  be clickable); "Realizada" updating "Último atendimento"; day view and the "Agenda" tab at
  390px; the appointment showing in the patient portal and the patient list.
- **Tests to add:** exact boundaries (42-day range, 500-character reason, empty patient id);
  success paths for Confirmar, Falta and Falta → Agendada; another provider's patient through
  the list join; the HTTP list filtering by repeated `status` keys.
- **Flaky test:** the first full suite run on the calendar branch had one failure whose name
  was not captured; five later runs passed. If it recurs, keep the full log and name it.
- **Hardening:** `AppointmentStatus.All` and `AppointmentRules.Modalities` are public mutable
  arrays; the `LastVisit` update has no concurrency guard.

## Notificações

Shipped in `2026-10-07-appointment-notifications`: e-mail confirmation with a one-time link
(public page and portal "Confirmar" button), configurable automatic cancellation, reminder 1h
before, cancellation e-mails, the provider's in-app bell and the "Confirmação de consultas"
setting. Pending: the manual browser check with Mailpit (create, confirm through the link,
automatic cancellation past the deadline, reminder, "Paciente sem e-mail" hint, portal button).

- **Dev worker acts on test leftovers.** `Notifications:WorkerEnabled` is `false` in tests, and
  the tests quiesce their appointment and outbox rows when they dispose. Leftovers only remain
  if a test process is killed before dispose; with the dev AppHost running, the worker would
  then process them (test providers only): it may cancel their appointments and try to send
  their e-mails.
- **Row lock held during the HTTP send.** The worker keeps the reminder row (and its
  transaction) locked while it calls the e-mail provider, so a provider edit of the same
  appointment waits for the send to finish.
- **Cancellation e-mail without a prior notice.** A cancellation e-mail is queued even when the
  patient was never e-mailed about the appointment (for example it was cancelled before the
  confirmation e-mail went out).
- **Undoing Confirmada to Agendada leaves the old link "invalid".** The portal's "Confirmar"
  button still works, but the e-mailed link no longer does until a new confirmation is issued.
- **Adding an e-mail to a patient later queues nothing.** Existing appointments of a patient who
  gets an e-mail address after being booked receive no confirmation or reminder.
- **Confirmation token in the API URL path.** The token travels in `/api/.../confirmations/{token}`
  and so lands in OpenTelemetry spans (and any access log). Redact it in the telemetry or move
  it to the request body.
- **Time zone and clock assumptions.** `NotificationBell` assumes America/Sao_Paulo, and the
  provider notification endpoints use `DateTimeOffset.UtcNow` instead of `TimeProvider`.
- **Rate limiter needs ForwardedHeaders.** The confirmation endpoints' limiter is keyed on
  `RemoteIpAddress`; behind a proxy it needs `ForwardedHeaders` configured before any
  production deploy, or every client shares one bucket.
- **Production must set `PatientPortal__BaseUrl`.** The server refuses to start when an e-mail
  sender is configured and no base URL is set.

Left for later:

- **WhatsApp channel.** Delivery 1 sends e-mail only, but reminders are modelled per channel
  (`Reminders.Channel`) so WhatsApp can be added without rework. Needs: a provider (Meta
  WhatsApp Business Cloud API or a BSP such as Twilio) and a processor agreement under the
  LGPD, since provider name, date and time leave the server; message templates approved by
  Meta; a way to enter the patient's phone (`Patients.Phone` exists but no screen fills it);
  the patient's opt-in consent; and a per-patient channel choice.
- **SMS** is also allowed by `Reminders_Channel_ck`; not planned.
- **E-mail to the provider.** The provider is notified only through the in-app bell; an
  optional e-mail digest was left out.
- **Patient self-booking** does not exist yet (calendar delivery 4). The notification flow is
  triggered on any appointment creation, so it will apply there too, but the self-booking
  screens themselves must still confirm by e-mail (decided 2026-10-06).
- **Production e-mail** is still blocked by the unverified Resend domain (see "Contas e
  e-mail").

## Videochamada

Basic call built in H2-1 (2026-11-23); see "Sala própria" below. The text in this section is the original plan.

- **What the schema already has:** `RoomSessions` with a unique `AppointmentId` (one room per
  appointment), `StartedAt`, `EndedAt`, `RejoinCount` and `RelayUsed`. No join link is stored;
  it would be derived from the appointment or room and only open to that appointment's
  provider and patient.
- **Scope to design:** a "Entrar na chamada" action for `online` appointments in the
  calendar's details panel and in the patient portal; when the room opens and closes; what
  happens on rejoin.
- **Constraint:** the call carries patient data, so it must be self-hosted (media server and
  TURN relay included). Google Meet, Zoom or another hosted service is not an option without
  a processor agreement under the LGPD.
- **Link with notes:** a call is where audio for transcription would come from, so this work
  meets "Notas clínicas" through the clinical `Sessions` row.

## Sala própria

Own room, basic call (H2-1: F-38, F-39, F-40; built 2026-11-23 on feature/own-room; spec `design/specs/2026-11-21-own-room-call-design.md`; chapter `documentation/48-own-room-call.md`). This supersedes the plan in "Videochamada" above. Open items:

- **Not built:** chat and screen share (not planned in H2). The instrumented room (F-42) was built in H2-3 (see "Sala instrumentada" below). H2-2 (F-41, F-43; built 2026-11-26 on feature/own-room-resilience, spec `design/specs/2026-11-26-own-room-resilience-design.md`, chapter 48 sections 14 to 18) is built but not exercised in a browser or on a device yet.
- **Production TURN over TLS 443 is untestable locally.** It is configuration and documentation only; check it on a real deployment with a real certificate and hostname.
- **Revocation is not pushed.** Cancelling the appointment or turning the room setting off does not reach a patient who is already connected; the check is point in time (negotiate, connect, each `Join`). Only a regenerated link throws the patient out. Push `Ended` to the room in both cases.
- **"Entrar na sala" shows only on the appointment's day** (calendar and Sessão ao vivo), although the room opens 15 minutes before.
- **Camera off mid-call sends black frames** (`track.enabled = false`), so the other side sees black instead of "sem vídeo". Only a patient who joined without a camera shows "Paciente sem câmera".
- **No speaker method while the room's call is open (ruling M2).** The call's microphone (echo cancellation on) and the speaker method's (off) cannot share the device, so "Pelo viva-voz" is not offered and the room offers no switch to it. Cost: a provider who wants the speaker method must leave the room's call first.
- **A speaker recording begun before the room opened** switches to `room` automatically once the patient's stream is live (chapter 48 §7); until then, or if the switch fails, the panel warns and offers "Trocar para a Sala Anamnys". Check it in a browser.
- **Speaker method with the room still open (H2-2, F-43).** While the provider has moved to an external tool, "Pelo viva-voz" can be chosen although the room's microphone (echo cancellation on) is still open; the browser may keep that processing and cancel the patient's loudspeaker voice from the recording. Manual test pending; if the patient's voice is missing, the advice is "Sair da sala" or tab capture.
- **A partly joined switch does not tell the patient (H2-2).** If the provider's switch to the external method only half-joins (the announce is pending until "Retomar" or "Compartilhar de novo"), the panel stays "in the room" and the patient is not told; the provider can choose it again after resuming.
- **The remembered-devices key can stay behind (H2-2).** `anamnys.room.<roomId>.devices` is removed when the call ends or the link is revoked, but stays in the patient's `localStorage` if the page closes at that moment (opaque ids only).
- **The iPhone lock-screen test of F-41 needs HTTPS** (same cause as the next item): the 10-second rejoin target and the Wake Lock on a real phone are unverified.
- **Phone testing needs HTTPS.** The dev patient app is plain HTTP on `localhost:5274`; from a LAN IP over plain HTTP the page is not a secure context, so `getUserMedia` is blocked and the `Secure` room cookie is not stored. Testing with a phone needs an HTTPS tunnel or `vite --host` with a dev certificate, plus a matching `PatientPortal__BaseUrl`. Until then the manual test is two browsers (or a normal and a private window) on the same machine, with `OwnRoom:ForceRelay=true` to force TURN.
- **The dev coturn refuses a relay-to-relay call over a LAN address.** It denies the private peer ranges (`10/8`, `172.16/12`, `192.168/16`) and allows loopback only. With `Parameters:turn-external-ip` set to a LAN address and `ForceRelay` on, each relay's peer is the other relay's LAN address, so coturn most likely refuses the permission (403) and "via TURN" never connects. If LAN TURN testing is needed, add `--allowed-peer-ip=$TURN_EXTERNAL_IP` to the dev script only.
- **Re-running the transient-audio migration after own-room** narrows `AudioDestructionLogs_Sources_ck` again (drops `room`) without a warning; old migrations are not edited, so own-room must be run again after it (documented in chapter 48 §10 and the own-room migration header).
- **Presence is in memory** (`RoomPresence`). More than one server instance needs a SignalR backplane and shared seats.
- **Not exercised in a browser or on real devices** (iOS Safari: the level meter's `AudioContext` and autoplay of the remote video with sound); the migration is not applied to the dev database; the Confluence page is pending.

## Sala instrumentada

Marked moments and the session panel (H2-3: F-42; built 2026-11-28 on feature/instrumented-room; spec `design/specs/2026-11-27-instrumented-room-design.md`; chapter `documentation/49-marked-moments-and-session-panel.md`).

- **Instrument on the patient's screen: dropped (decision 2026-11-27).** Showing items or collecting answers is "application" under the CFP rules and would break the F-01 rule (the product never renders items or collects answers). The score keeps being recorded through the F-01 flow.
- **Structuring during the session: deferred until a GPU.** Whisper and Qwen 7B run on the CPU after the recording; running them live would compete with the recording.
- **Mark to follow-up.** A marked moment cannot yet become a follow-up (possible extra later). Marks in dictation and an offline queue of marks are not built either.
- **A resolution failure leaves marks without a quote and with no retry.** If resolving the marks fails after the transcript is saved, they show "sem fala registrada neste momento"; a missing migration is hidden as a logged error by the same broad catch. Only a pseudonymisation retry resolves them again.
- **"Nota anterior" is by creation date**, not by signing or session date (it follows the notes search ordering).
- **Pending marks are lost with a failed finalize**, and the marks are not available through the API until finalize.
- **UI details:** the same row does not scroll again on a second click; M marks while a dialog is open; the marks list is fetched twice; a failed mark shows a toast and an inline alert; the panel shows a load failure without saying which section.
- **Not exercised in a browser;** the migration is not applied to the dev database. Apply it before the new server starts and before any manual test: without the `SessionMarks` table every patient discard fails, `GET /api/phi/notes/{id}/marks` returns 500 (the note page shows "Não foi possível carregar os momentos marcados"), every transcription logs a mark-resolution error, and finalizing a recording with marks fails and the audio is lost.
- **AtMs can lag the real moment** by the client's unsent chunk backlog (512 ms chunks plus network); after a reconnect with a replayed backlog it could exceed the +5 s quote window and the quote would miss the moment. A later fix: the client sends its captured sample count and the server clamps it.

## Notas clínicas

- **Live session ideas from the reference mockups not built:** timestamped bookmarks during
  recording ("Mark Clinical Moment"), session consent instrument and audio-destruction record
  (flow 04, blocked by D-03), billing procedure target (D-04), named-entity redaction (F-27),
  extra note formats (intake, custom evaluation).

- **Notes.** `/note-editor` lists all of the provider's notes; `PatientNotesView`
  (`/patients/$id/notes`) uses `POST providers/me/notes/search`.
- **Appointment → session → note chain.** Finalizing a live recording creates the `Sessions`
  row (`attended`, `ActualStart`/`ActualEnd`) and links it to the appointment
  (`Appointments.SessionId`) and the note (`Notes.SessionId`). Typed notes also link (optional
  appointment), and both paths move the appointment to attended. `Transcripts.SessionId` is
  not wired.
- **Note structuring (live session delivery 2) is done**: the transcript is organised into the
  sections of the chosen format (DAP, SOAP, Biopsychosocial) and can be regenerated. Still missing:
  - Transcripts longer than the model context (`too_long`) are not chunked; they fail.
  - Note review and signing (delivery 3) is done: section edit, sign, audit (`AuditEntries`),
    row lock and edit refusal while structuring is pending. Still missing: audit history view;
    correction of a signed note through a new linked version; `SignedByCrp` is format-only (no CRP registry check).
  - PDF export is done (QuestPDF, SeaweedFS, 1 h presigned URLs). Still missing:
    - ICP-Brasil digital signature in the PDF (future).
    - Production storage host: a public TLS hostname with a reverse proxy to SeaweedFS's S3 port only. The code side is done: publish mode requires the AppHost parameter `storage-public-url`, and the server refuses to start outside Development unless `Storage:PublicUrl` is an absolute https URL.
    - Backup of the SeaweedFS volume (`anamnys-storage-data`).
    - QuestPDF Community license holds only below US$ 1M annual revenue.
    - The exported PDF itself is not sealed, by design: F-45 seals the note's content into `IntegritySeals` (a PDF can be rendered again and differ byte by byte); the PDF's SHA-256 is stored in `Notes.PdfSha256`.
    - Test objects (`tests/{guid}.pdf`) accumulate in the dev bucket.
    - Manual browser check of export/download pending.    - The provider name on the PDF is the name at first export, not at signing.
    - `Storage` options are not validated at startup; empty settings fail only after the initializer's retries.
    - No endpoint-level test of the 409/503 export responses.
    - An unknown section key (e.g. `PtFunctional`) prints its raw key as the PDF section title.
    - The deployment image needs tzdata for `America/Sao_Paulo`.
    - Untested PDF cases: Biopsychosocial name, no birth date, unsigned note.
    - Objects written to the dev storage volume before `-s3.encryptVolumeData` stay unencrypted (recreate `anamnys-storage-data` to clear them).
    - SeaweedFS's S3 gRPC port (18333) still listens on all interfaces; only HTTP services are loopback-bound.
  - A replay after a lost commit acknowledgement can report Stale, AlreadyHasSections or
    Conflict even though the change was saved (rare; the startup sweep covers pending).
- **Hub progress sends are not best-effort**: a hub error while sending the "structuring"
  progress marks structuring as failed.
- **One structuring holds the single worker for minutes of CPU**: transcriptions of other
  notes (any provider) wait in the queue behind it. Consider a separate worker, or a priority
  for transcription.
- **The first structuring after each server start re-hashes the 4.7 GB model** (tens of
  seconds) before loading it, so that note waits longer.
- **Restructure format is written only on success** (fixed): the job carries the requested
  format and sets `Notes.Format` in the transaction that replaces the sections; a failed or
  discarded restructure keeps the old format. Signing also refuses (Locked) if section keys
  do not match the format.
- **Audit coverage boundary.** Audited: `ai_generated`, `section_edited`, `sections_created`,
  `signed`, `note_created` (typed notes and live finalize). Not audited: `RawTranscript` write, restructure
  request status change, pipeline status/failure changes.
- **Signed-note immutability and append-only `AuditEntries` are enforced by the application
  only** (no DB triggers).
- **Production memory sizing**: Whisper medium + Qwen2.5 7B Q4_K_M (~6 GB) + recording buffers
  must fit in the container; size it, or limit concurrency.
- ~~**No `AccessLogs` writes for notes yet**~~ Resolved 2026-12-07 (S-2): a note read is logged (`LogsRead note`, chapter 55).
- **Production model directory must be a persistent volume**, or each deploy re-downloads
  the Whisper model and the two Qwen GGUF files (~4.7 GB).
- **Production `LiveSession:ModelSha256` must be set before deploy.** The `medium` SHA-256
  in `appsettings.json` came from the Hugging Face LFS pointer and was not computed
  locally; verify it before production.
- **Live session has no automated frontend tests** (no runner); verified manually only.
- **No cap on concurrent live recordings per provider.** Each 90-minute job holds ~270 MB of
  buffer plus ~345 MB of samples in memory; size the container, or add a limit.
- **Hub connections are not closed when the session expires**
  (`CloseOnAuthenticationExpiration` is not set on the hubs).
- **`Sessions.ActualStart` resets to the reconnect time** if a recording begins again after
  its buffer expired or the server restarted.
- **`BeginRecording` does not check the appointment's status or date**; only the UI filters.
- **Pending: manual browser check of the note editor delivery** (as `dev.provider`):
  (1) sidebar "Editor de Notas" opens the list with "Pendentes" selected, each filter and the
  name search work, "Carregar mais" appears past 25; (2) "Nova nota" in AI mode with text lands
  on the note, shows "Organizando em seções…", then sections with the "Rascunho gerado por IA"
  badge and a collapsed "Texto original"; (3) manual mode gives empty sections, a non-AI badge,
  and editing and signing work; (4) "Nova nota" from a patient record preselects the patient;
  (5) from the calendar a past appointment shows "Escrever nota", preselects patient and
  appointment, and after creating it is "Realizada" and "Escrever nota" is gone; (6) a live
  session finalized on a started appointment moves it to "Realizada"; (7) at 390px the "Nova
  nota" tab opens the create page and the list and create page fit without horizontal scroll.
- **Typed-note creation and a lost commit acknowledgement**: after the retrying execution
  strategy re-runs, it can create a duplicate note (no appointment) or report a false 409 (with
  an appointment); same caveat as the other note writes.
- **The patient notes page (`/patients/$id/notes`) shows only the first 25 notes** (no
  "Carregar mais").
- **The archived-patient check at note creation does not lock the patient row**: a note created
  at the same moment as archiving can be written.
- **The mobile "Nova nota" tab no longer highlights on `/notes/$noteId`** (its prefix is
  `/note-editor`).
- **Clearing an invalid `appointmentId` from the create page URL skips the preselection** of
  today's appointment.
- **The `2026-10-10-live-session.sql` migration must run before the server starts**:
  `OrphanNoteSweep` fails startup otherwise.
- **Each test-suite AppHost run's `OrphanNoteSweep` fails in-progress live notes** in the
  shared dev database.
- **Lock order differs between typed-note creation and the confirmation paths**: creation locks the
  appointment, then closes its confirmations; the confirmation paths lock the confirmation, then the
  appointment. A deadlock is near impossible (confirming needs a not-yet-started appointment; the
  attended transition needs a started one); if it happened, PostgreSQL would abort one side (40P01)
  and the retrying strategy replays it.
- **`Appointments.SetStatusAsync` reads without a lock or concurrency token** (pre-existing): a
  calendar status change racing a typed-note creation can overwrite `attended`.
- **The live finalize does not check whether the appointment already has a note**, so a live
  recording on an appointment with a typed note adds a second note to the same session (extends the
  "`BeginRecording` does not check the appointment's status" gap).
- **Create page (`/note-editor/new`) polish**: a failed load of the preselected patient shows no
  message; the filter chip group's `aria-label` duplicates the h1; the mode cards have no arrow-key
  navigation; a disabled "Criar nota" gives no hint why.
- **The typed prompt's rules 3, 5 and 6 wording is not pinned by tests.**
- **Legacy `notesApi.get`/`update`/`export` and the old `Note` type still call routes that do not
  exist** (pre-existing, unused by this delivery).
- **The `.http` requests for the three new routes were not run against a live AppHost** (pending
  with the manual browser check).
- **Scales (F-01):**
  - No database trigger enforces the scale regimes (unavailable instruments, opt-in, archived
    patients); enforcement is in `ScaleRecording` only. Same family as signed-note immutability.
  - Opt-in cannot be revoked: `RevokedAt` is read but never written, and the unique key
    `(ProviderId, InstrumentId)` ignores `RevokedAt`, so it will block a new opt-in once
    revocation exists.
  - Multidimensional instruments (one application, several scores) do not fit
    `ScaleApplications."Score"`; F-67.
  - Scales recorded from the patient record are not linked to a session (only those recorded
    from the note page are).
  - The `InstrumentSeries` SQL view selects `RawAnswers` and ignores `RemovedAt`; nothing reads
    it. Drop or fix it before anything does.
  - A client clock ahead of the server is absorbed by a 5-minute tolerance (`AppliedAt <= now +
    5 minutes`, stored as `min(AppliedAt, now)`); a clock more than 5 minutes ahead still fails
    the check.
  - Removing a scale entry is allowed for an archived patient (same as the other clinical
    cards).
  - Manual browser check of the scales UI (card, modal, help, removal, archived patient) is
    pending, as are the new `.http` requests against a live AppHost.

## Documentos

Psychological documents and the CFP 006/2019 validator (F-05 deliveries 1 and 2, all six kinds;
chapter `documentation/22-psychological-documents.md`).

- **A parecer about an institution or a person who is not a patient is not supported.** The parecer
  is bound to a patient like every other document, and the subject named in it is that patient
  (art. 14 allows an institution or another person as the subject).
- **Co-authors of the relatório multiprofissional have no account and do not sign.** The team is
  typed text (name, category, registry, analysis) inside the provider's document; only the
  psychologist signs in Anamnys. Co-authors with an account or their own signature are not built.
- **Delivery protocol** signed by the requester (art. 16 §1) is not built; it belongs to F-07.
- **Retention**: `ClinicalDocuments."RetentionUntil"` is never written (F-06).
- **`ConformityChecks."ForbiddenFound"` is always empty by design.** Prohibitions are explicit
  confirmations (and one by construction), not text detection. Do not fill it with guesses.
- **No endpoint-level tests** for the sign, locked and archived response bodies (the service is
  covered; only the 401 and routing are tested at the endpoint).
- **Typing during an in-flight save can be overwritten**: the editor applies the server response
  of a save over the form, so characters typed while a save is in flight may be lost.
- **An archived patient does not block save or sign** of an existing draft (only create and
  correct answer `409 archived`), like notes.
- **An abandoned correction draft cannot be discarded**, and the original shows "Substituído"
  meanwhile.
- **The editor uses the latest ruleset**, and `LatestRulesetAsync` has no tie-break on equal
  `EffectiveFrom`.
- **The atestado prints a "Paciente:" identification line above the continuous text.** Decide with
  legal review whether identification may sit outside the continuous paragraph (art. 10 §5º).
- **No database trigger** enforces signed-document immutability; it is in
  `ClinicalDocumentService` only (same family as signed notes and scales).
- **Manual browser check pending** for the card "Documentos", the editor (conformity panel, "?"
  help, sign in both modes, correction, PDF export and download), the Ajustes section and the
  "Cidade de atendimento" profile field; so are the new `.http` requests against a live AppHost.

## Temas

Theme vocabulary (F-02; chapter `documentation/23-theme-vocabulary.md`).

- **No panels yet.** The tags are read only by the note search; the longitudinal panels
  (F-10 onwards) are not built.
- **Suggestion cuts long text.** A note that does not fit the model context is cut to a prefix;
  themes mentioned only in the cut part are not found.
- **One vocabulary for all providers.** Maintained by staff; providers cannot define their own
  terms, and only mental health is seeded.
- **Inference is only partly serialized.** Theme suggestions queue behind each other (one at a
  time), but suggesting while a note is structured runs the structuring context and the cached
  suggestion context (≈ 0.6 GB, held for the process) side by side.
- **Suggestion latency (improved 2026-10-23).** With the prefix cache and a 4096-token context a
  one-paragraph note takes ≈ 4–5 s on the dev CPU (was ≈ 40 s). The model and the prefix are now
  warmed in the background after server start and after every vocabulary change
  (`NoteStructuring:WarmSuggestionOnStart`), so the first suggestion normally takes the same ≈ 5 s;
  one requested before the warm-up ends waits for it (the dialog says so after 8 s). Long notes cost prefill time in proportion to their
  length (no measurement beyond one paragraph yet).
- **The tests create Keycloak users `test.ops` and `test.owner`** in the dev owners realm; they
  persist there.
- **Manual browser check pending** for the "Temas" block (chips, picker, suggest dialog, archived
  patient), the "Tema" filter and the admin `/vocabulary` page; so are the new `.http` requests
  against a live AppHost.

## Trechos de origem

Excerpt references for theme tags (F-03; chapter `documentation/25-excerpt-references.md`).

- **Locating is slow and runs in the background.** Measured warm on the dev CPU: suggest (codes only)
  4 to 4.5 s; background locate about 6 s for one tag and 8.5 to 9.6 s for 2 to 3 tags; structuring
  proposals with quotes 9.5 to 11.5 s. Output caps are per mode: 160 tokens for codes, 720 for quotes.
- **A locate holds the suggester's shared gate.** Suggestions and other locates wait behind it.
- **Queued locates are lost on restart.** The queue is in memory; the tags stay `section` until the
  provider uses "Localizar trechos".
- **Proposals whose quote is not found stay `section`** until "Localizar trechos" is used; nothing
  retries them by itself.
- **A section chosen by the provider restricts the locate to that section.** An explicit choice wins,
  so a passage the model finds elsewhere is not used (fewer exact upgrades).
- **Quotes must be literal.** A paraphrase by the model is not accepted; the reference stays `section`.
- **The migration deleted the old `ExcerptRefs` rows once** (they were unusable and nothing created them)
  and gave the 114 active tags of the dev database a `section` reference. Existing tags are not located
  by the model in bulk.
- **Note sections and document pages are the only sources.** Documents (F-08) are sources through
  `SourceType` `document` with a `PageNumber`; transcripts and patient quotes (F-15) have no `SourceType`
  yet.
- **The architecture test is file-level.** It checks that a class in `Analyses/` calls `RequireExcerpt`,
  not that every query in it does; `GetPassageAsync` shows an exact range only when the text at the offsets still equals the quote.
- **A restructure (draft) relocates the references and queues a note-wide locate.** `NoteStructuringJob` calls `RelocateNoteAsync` after replacing the sections: a quote not found again, or a section key that is gone, leaves a `section` reference on the first non-empty section (the quote is kept) until the locate finds it.
- **The F-60 export writes theme tags without section or quote** (to add later).
- **No frontend automated tests for highlight/selection.** The highlight, scroll, `?excerpt=`, the
  "Marcar tema neste trecho" selection and the polling are verified in the browser only; the manual
  check is pending.

## Documentos recebidos

External documents (F-07; chapter `documentation/26-external-documents.md`).

- **The F-60 export does not include external documents** (files and metadata).
- **The memory peak while ClamAV reloads signatures was not measured**; expect up to about 2x the idle 969 MiB.
- **Signature updates need outbound internet** from the ClamAV container (`database.clamav.net`, HTTPS).
- **Uploads are held in server memory** (up to about 21 MB each) so the file never reaches a temp file.
- **Not exercised in a browser:** the upload (multipart header handling) and the open-in-new-tab flow.

## Fatos declarados

Document reading and declared facts (F-08; chapter `documentation/27-document-facts.md`).

- **Recall is uneven.** In the probe on the six sample PDFs, issuer, registration and date were often
  missed when they sit at the end of a short document. Some kinds were wrong (a therapy filed as
  `medication`) and exam results came out as paraphrased `conclusion` values. Every kept quote was
  literal and located; the provider's review is the safeguard. Prompt and model tuning is open.
- **Extraction is slow on CPU:** 47 to 90 s per one- or two-page document, one at a time, so a batch queues
  for minutes. A suggestion meanwhile takes 5.8 to 7.0 s instead of 4.0 to 4.3 s (priority gate).
- **Linux is untested** for Tesseract.CrossPlatform (young, single-maintainer package; may need
  `libgomp1`). A Linux container OCR smoke test is required before deploy. The first OCR needs outbound
  access to raw.githubusercontent.com, or the verified data file placed beforehand.
- **One re-read case is not recovered by the restart sweep:** a "Ler de novo" extraction interrupted after
  an earlier successful one. Pressing the button again recovers it.
- **"Confirmar todos" is sequential:** one request per fact; a fact answering `not_pending` is skipped,
  any other error stops it; there is no bulk endpoint.
- **Extraction attempt guard:** each extraction counts an attempt (`ExtractAttempts`) before the model
  runs; the startup sweep skips a document with 2 or more since its read, leaving its pending facts as they
  are, so an extraction that crashes the process is not retried forever. A new read and "Ler de novo"
  reset the count.
- **Decompression cap:** a JPG/PNG whose header declares more than 50 MP is refused (read `failed`) before
  any decode; large JPEGs are decoded at a reduced scale.
- **Deferred: no hang watchdog on the read path.** An OCR, PDF render or extraction call that never
  returns (without crashing) holds its worker until the process restarts.
- **Facts of a deleted document are removed by design** (every status, confirmed included, and their
  references), audited as `facts_deleted`. A confirmed fact cannot outlive its document.
- **The extraction queue is in memory** and is rebuilt at startup by the sweep (documents never extracted
  or re-read after their extraction).
- **Pages beyond the 20th are not read;** the document is flagged `PagesTruncated`.
- **The F-60 export does not include external documents or declared facts.**
- **Not exercised in a browser:** the facts modal, passage modal and declared-facts card are type-checked
  and built only; tests use a fake extractor.

## Linha do tempo de medicação

Medication timeline (F-09; chapter `documentation/28-medication-timeline.md`).

- **A stop never shows "no prontuário".** A suspension closes the target record and creates none, so its
  fact has no link to show; the fact stays confirmed and can be applied again to another target.
- **The prefill is text rules only**, no model. Unusual wording leaves fields blank, and a quote naming
  two drugs is not split into two records.
- **The timeline is not in the Análises page yet.** It lives on the patient record only; F-10 adds the
  other layers (events, themes, notes) and may move it.
- **A record from a deleted document keeps only the label** "documento excluído"; the link to the
  document and the passage are gone.
- **One record per fact:** a second `new` or `dose_change` from the same fact answers 409
  `already_recorded`; fixing a wrong record goes through the existing edit flow on the medications card.
- **Not exercised in a browser:** the medication form, the timeline card and its details panel are
  type-checked and built only.
- **The F-60 export does not include external documents,** so the origin of a document-based medication
  is not exported either.

## Comparecimento

Attendance statistics (F-04; chapter `documentation/29-attendance-stats.md`).

- **No duration line.** The statistics use dates only; session length is not shown or computed.
- **Appointment invalidation is by prefix.** The appointment hooks do not know the patient id, so a change
  refreshes the attendance and timeline queries of every patient in the cache.
- **Sessions marked `scheduled` with no appointment are ignored.** They are treated as a plan; only
  `attended` sessions without an appointment count.
- **No practice-wide view until F-10.** The card is per patient; the Análises page will reuse the same
  computation.
- **Not exercised in a browser;** the real-database tests were compiled but not run (Aspire was running).

## Análise do caso

Case analysis (F-10 + F-11; chapter `documentation/31-case-analysis.md`).

- **No note passage modal.** The cell modal shows the quote stored in the excerpt reference and links to the
  note, where the passage is highlighted in place; there is no modal with the passage in its note context.
- **No practice-wide view.** The page is per patient; nothing aggregates across patients.
- **No export of the analysis.** The grid, pairs and timeline cannot be saved or printed from the page.
- **Not exercised in a browser;** the page is type-checked and built only (build and lint).

## Ausência de temas

Theme absence (F-12; chapter `documentation/32-theme-absence.md`).

- **The modal opened from the card has no "na mesma sessão" list.** The card carries only the absence and its
  last passage, not the other terms of that session; the modal also reads "Registrado em" with the date of the
  last record.
- **No notifications, by decision.** Absence only shows on the Análises page; nothing is sent or listed in the
  notification centre.
- **`daysSince` counts to today,** not to the latest signed session, so the number keeps growing while the
  patient has no new session.
- **Per term as recorded.** A renamed or split theme is not followed to its successor; the old term is excluded
  (superseded) and the successor is judged on its own records.
- **Not exercised in a browser;** the card, the lane mark and the settings section are type-checked and built
  only (build and lint).

## Trajetória de escala

Scale trajectory (F-13; chapter `documentation/33-scale-trajectory.md`).

- **No PDF export for operadoras yet.** The chart cannot be saved or printed from the page.
- **Notes need at least 6 signed sessions.** They come from the case analysis, so with fewer sessions the
  "Notas" toggle has nothing to show.
- **No frontend unit tests.** The provider app has no test runner; the model is kept pure for when one is added.
- **Not exercised in a browser;** the card is type-checked and built only (build and lint).

## Plano terapêutico

- The export carries follow-ups in `pontos-para-retomar.csv` and `paciente.json`, but the readable `paciente.html` shows neither them nor the objective's theme yet.
- "Retomada nesta nota" compares the origin day with the note's creation day in the browser; the server has the final word and refuses with `invalid_note`.
Plan adherence and follow-ups (F-14; chapter `documentation/34-plan-adherence.md`).

- **No reminder of the plan review.** By decision, "Plano revisado em …, há N dias" only reports the date: no
  deadline, no colour, no notification.
- **A follow-up without a selection has no passage.** "Marcar para retomar" with no selected text creates the
  item without an origin passage, because the note view has no section picker.
- **No dashboard summary.** Plan adherence appears only on the "Análises" card and the note view.
- **Review days are computed in the browser's time zone** from `reviewedAt`, not by the server.
- **Not exercised in a browser;** the card, the objective form and the note-view block are type-checked and built
  only (build and lint).
## Falas do paciente

- Document facts (`DocumentFacts/FactService`) probably have the same race with a discard that quotes, follow-ups and theme tags had: an ExcerptRef written while the discard commits could survive. Not changed in F-15.
- A rare three-way lock cycle between signing, a discard and a quote is possible; Postgres aborts one of them.
Patient quotes (F-15; chapter `documentation/35-patient-quotes.md`).

- **Duplicates are not prevented.** The same selection recorded twice creates two quotes; the server does not check. The button is disabled only while the request is in flight.
- **The theme filter lists the whole vocabulary,** including terms the patient has no quotes for; choosing one shows the empty state.
- **No quotes when the cell detail opens from the absence card.** `AbsenceCard` passes no patient id to `OccurrenceModal`, so the quotes appear only when it opens from the grid.
- **Audit actions have no labels.** `quote_recorded` and `quote_removed` (like the F-14 actions) have no frontend labels; no audit view exists yet.
- **Not exercised in a browser;** build and lint only.

## Busca no prontuário

- "Ver na nota" on a passage found by word opens the note, not the section: the note route has no section parameter.
Record search (F-16; chapter `documentation/36-record-search.md`).

- **No synonyms outside the vocabulary.** Only the stemmer and the theme labels and codes widen a word.
- **No practice-wide search.** The search works on one patient at a time.
- **No HTTP happy-path test.** The JSON shape relies on default camelCase serialisation; the query is tested on a scratch database and the HTTP test covers 400 and 404 only.
- **The -ães plural is not covered.** The stemmer does not join pão and pães, and the -ão/-ões workaround does not include it.
- **Not exercised in a browser;** build and lint only.

## Compartilhamento protegido

Protected sharing (F-17 + F-18; chapter `documentation/37-protected-sharing.md`).

- **No geolocation, by decision.** The access log keeps time, outcome and user agent; no IP is stored. Sending an IP to a third party would be a new disclosure, and a local database needs a licence and updates. `ShareAccesses.CoarseGeo` stays unused.
- **Download off does not prevent copying.** The PDF bytes reach the browser either way; the watermark is the real deterrent, and `#toolbar=0` is cosmetic.
- **The SPA deep-link fallback is not exercised in a published build.** `Program.cs` now falls back to each app's `index.html` (provider, patient, admin); no automated test serves a published wwwroot. Confirm once at publish.
- **Forwarded headers were not tested with a real proxy.** `ForwardedHeaders:KnownProxies` and the startup checks are unit-tested only.
- **Wrong passwords accumulate with no reset, by decision.** Five over the life of the link block it, even if a right password came in between.
- **Not exercised in a browser;** build and lint only, and no `.http` run against a live AppHost.

## Plano de segurança

Safety plan (F-65; chapter `documentation/56-safety-plan.md`).

- **No integrity seal on the plan.** Signed versions are protected only by the module code and tests, not by a hash chain or trigger.
- **No review reminder or notification.** Past the review date only the "Revisão vencida" badge shows.
- **A draft over a signed plan does not show the signed text beside it.** The form replaces the signed view while a draft exists.
- **The PDF link is a plain link.** No blob download, so a failure shows the browser's error, not an in-app message.

## Integridade dos registros

Integrity chain (F-45; chapter `documentation/38-integrity-chain.md`).

- **External documents (F-07) are not sealed.** Only signed notes and signed issued documents enter the chain.
- **Disclosure authorizations (F-17) are not sealed.**
- **Timestamp tokens are not embedded in the F-45 provider report PDF.** The report lists the head hash of each anchor; the tokens stay in `IntegrityAnchors`, so an outside party needs them from the provider. The F-44 dossier ZIP does ship the covering anchor tokens (`integridade/carimbos/`); only the F-45 provider report still lacks them.
- **A rotation of the TSA root invalidates earlier anchors (review M1).** Tokens are verified against the one configured root; keep old roots or support several. **Must be solved before the first production deploy.**
- **Only the first chain problem is notified per run.** Later problems in the same chain appear after the first is fixed.
- **No sanity check of the token `genTime` against the clock.**
- **The startup backfill runs in `StartAsync` (review M5)** and delays startup on a large first run. **Must move off server startup (e.g. into a `BackgroundService`) before the first production deploy.** Providers are already isolated: one failing provider is logged by exception type and the others are still sealed.
- **`DiscardedAt` is not covered by any hash.** Database write access can mark a seal discarded and hide a later content change; cross-check with `DisposalTerms`.
- **The unanchored tail and the tokens live only in the database.** Truncating the tail after the last anchor, or a superuser rewriting the chain with triggers disabled, cannot be detected from inside; the tokens do not leave the database yet.
- **The report file name uses the UTC date**, and the job audit entries are attributed to the provider.
- **Not exercised in a browser;** build and lint only.

## Backup e restauração


- **Monthly drill is manual (2026-11-08).** The backup itself runs on its own in production: publish always enables it, PostgreSQL ships WAL and the `backup-agent` container runs its own schedule (daily full at 03:00, objects every 10 minutes, retention), independent of the application server; the server only watches (`BackupMonitor`). In Development it stays off (`Parameters:backup-enabled`) so a dev machine does not run the agent, send real alert e-mails when it sleeps, or change the test setup. What does not run on its own is the monthly restore drill: `scripts/restore-drill.sh` is run by hand and the "monthly" cadence is only a rule in chapter 40. To do with the production deployment: a scheduled drill (monthly, throwaway environment, record written, e-mail on `reprovado`).
Backup and point-in-time restore (F-46; chapter `documentation/40-backup-restore.md`).

- ~~**`restore.sh` cannot restore a monthly full older than the 30-day window.**~~ **Closed 2026-12-12 (S-3):** `restore.sh --backup <name>` / `--list-backups`, object versions kept 12 months plus 2 days, drill `--backup <name|latest-monthly>`. Still to prove: a drill against a monthly backup older than 30 days (WAL-G keeps its WAL). Original entry: The 12 monthly permanent fulls are kept, but `restore.sh` has only `--target-time` and `--latest`, both of which need the WAL after the full (removed after 30 days). A monthly restore needs a manual procedure (`wal-g backup-fetch <name>`, `recovery_target = 'immediate'`) until a `--backup <name>` option is added (ruling I-4, 2026-11-08: YAGNI before production).
- **Point-in-time replay not yet shown end to end.** Drill 4 replayed no change written after the full backup and overlaid no object version folder. The drill now records both (and counts the agent's `BackupRuns` rows as changes); drill 5, with a change after the full and an object overwritten after the target, is pending.
- **Key rotation leaves a window without point-in-time restore** between the redeploy with the new key and the first new-key full (chapter 40 §6); forcing a full by hand (`docker exec <agent> wal-g backup-push`) is documented but not exercised.
- **Development data is polluted by tests.** The dev database has 6 `content_changed` chains and about 520 missing objects written by the test suite; they pre-exist any restore, so the drill runs in baseline mode and lists them separately. Clean the dev data or isolate the tests.
- **A real S3 with a missing bucket was not demonstrated.** SeaweedFS creates buckets on the first PUT; only the expected behavior (the archiver retries until the bucket exists) is documented.
- ~~**The restored-versus-current check assumes an empty destination bucket.**~~ Resolved 2026-11-08: the check is the object restore's "restored >= objects in `current/`", and `restore.sh` now requires `RESTORE_S3_BUCKET` explicitly (no default) and refuses a destination bucket that already holds any object, so the check holds and a restore can never revert a live store.
- **The first start of a fresh volume with an unreachable destination is only documented** (`timeout 60`, `PGCTLTIMEOUT=300`), not measured; the destination must be reachable.
- **Advisories remain in Tests/AppHost:** `Microsoft.AspNetCore.SignalR.Common` (NU1903) and `MessagePack` (NU1902). Pkcs and Cryptography.Xml were moved to 10.0.14.
- **The production drill is pending.** The local drill (2026-11-07) passed; "cofre" needs production plus an `aprovado` drill in the last 90 days, repeated monthly.
- A failed `wal-g backup-list` at agent start skips the immediate full only before 03:00 (the 03:00 slot covers it; after 03:00 the first loop pass takes one); `--latest` against a still-archiving origin may need "run again".

## Dossiê do paciente

Patient dossier (F-44; chapter `documentation/39-patient-dossier.md`).

- **Structured clinical data (scales, diagnoses, medication, objectives) is not in the dossier as CSV.**
- **No e-mail delivery.** The provider downloads the ZIP and hands it over.
- **No request from the patient portal.** Only the provider generates dossiers.
- **The race paths are untested** (two requests at once, a discard during a build).
- **A row stuck after a database error blocks new requests for that patient until the server restarts** (the restart handling fails or re-enqueues it).
- **A dossier row stuck `queued` after a database error** (F-44): if the first `queued -> running` update in `DossierWorker.RunAsync` throws, `FailAsync` matches only `running`, so the row stays `queued` and blocks the patient until the restart re-enqueues it.
- **Memory per external file:** each file is read into memory while copied (about twice its size, roughly 40 MB at the 20 MB limit); a streaming store API would remove it.
- **The disclosure summary row is dated by its authorization** even when a link or access pulled it into the period.
- **Provider UI minors:** no `keepPreviousData` (pager flicker), the page is not reset to 1 after a request, a second bell click on `#dossiers` does not re-trigger, a `dossier_ready` notice without a patient id falls back to the calendar link, no pending state on the receipt and token buttons, no UI tests, not exercised in a browser.
- **The dossier token is a separate download** from the receipt; it is not embedded in the ZIP.

## Anamnese estruturada

Structured intake (F-31; chapter `documentation/43-structured-intake.md`).

- **Patient-filled intake (second phase).** Only the provider fills the intake today; the patient portal version (the patient answers before the first session, the provider reviews) is not built.
- **No AI suggestions from the transcript.** Answers are typed; nothing proposes them from a session recording.
- **No templates per approach.** Only the Anamnys default (6 sections, 36 questions) and the provider's own copies exist; ready-made CBT or child templates are not provided.
- **Draft intakes are not in the account export.** A signed intake is exported through its note (with the template's section titles); the answers of a draft intake (and its unsigned note's link to it) are not, because a draft is not part of the record (ruling 2026-11-14).
- **Unlock and discard leave audit rows not keyed to the deleted note.** Points "para retomar" marked on the deleted draft are deleted with it and those resolved in it are reopened, but any audit row that is not note-keyed survives; the unlock warning mentions only note edits.
- **"First session" is approximated as "no signed note".** The Note Editor shortcut appears when the patient has no intake and no signed note (one extra notes query per view); the server has no notion of a first session.
- **No unsaved-text warning on tab close.** Answers save on blur; closing the tab with a field still being typed loses it (no `beforeunload` guard).
- **Unlock and discard lose the edit history of the unsigned note.** Its note audit rows are deleted with it (they hold note text and block the deletion); the intake audit row (ids only) records the event.
- **Transfers build the medication, diagnosis and objective inline** instead of through shared constructors with the record's own routes; a rule change there has to be repeated in `IntakeTransfers`.
- **The shortcut for an archived patient on `/note-editor/new` depends on the picker** (which patients it lists), not on a check of its own.
- **No provider component tests exist** for the intake pages or the template editor.
- **Dev database:** `2026-11-12-structured-intake.sql` is not applied there yet; the note-related dev-database suites (41 failures in the first round) fail until it is, and must be re-run with Aspire stopped. Full suite pending.
- **Not exercised in a browser or against a live server;** build, lint and scratch-database tests only. The Confluence page is pending.

## Consentimento para gravação

Recording consent (F-23 + F-24; spec `design/specs/2026-11-15-recording-consent-design.md`).

- **The signed copy cannot be sent again.** The revocation link exists only in the signed-copy e-mail; when that e-mail
  fails (logged with the consent id) or no sender is configured, nothing reissues it. The patient can still revoke by
  asking the provider ("Registrar revogação"). A "reenviar cópia" action (new revocation token, new e-mail) is not built.
- **Signed copy is a link, not the PDF.** `EmailMessage` has no attachments and the PDF holds the date of birth, so the e-mail links to the revocation page (signed term with the date of birth masked, hash). The patient never receives the PDF itself.
- **No heads-up before a minor turns 18.** The consent expires (`adulthood`, lazily) with no notice to the provider; a new one must be asked afterwards.
- **Consent per patient, not per treatment plan.** `TreatmentPlanId` stays null.
- **No signing without e-mail (paper term).** Sending needs the patient's contact e-mail; a patient without one cannot sign.
- **Lawyer review of the term (D-03).** The text of `v1` was written without legal review (built with the caveat of 2026-11-03).
- **Dictation audit row per begin.** A reconnect of the hub calls begin again and writes another `dictation_confirmed` row.
- **Revocation mid-recording.** A consent revoked while a session is being recorded does not stop that recording; only a reconnect is refused (`consent_required`), which drops the audio held by the client.
- **No background expiry job (deviation from spec §3, "lazily and by job").** Expiry (link, discharge, adulthood) is evaluated lazily on every read and at capture; between reads a stale state is not persisted, though the capture rule always evaluates it, so nothing user-visible depends on the persistence.
- **Consents and the signed term are not in the dossier (F-44) nor the account export.** The term is "filed in the record" and clause 7 tells the patient they may ask for access, but neither `DossierData` nor `AccountExportBuilder` includes consents or the signed PDF.
- **The signed-copy e-mail is skipped, with a warning log (consent id), when the patient's contact e-mail was removed after sending;** the revocation token is then lost (see the first item).
- **Tab audio capture (F-25)** is G2; **transient-audio proof (F-26)**, pseudonymisation (F-27) and transcript as source (F-28) are G2 to G4.
- **Not exercised in a browser or against a live server;** the migration is not applied to the dev database, so a few dev-database suites fail until it is. The Confluence page is pending.

## Captura de áudio

Transient audio proof and online session capture (F-25 + F-26; spec `design/specs/2026-11-16-transient-audio-tab-capture-design.md`; chapter `documentation/45-transient-audio-online-capture.md`).

- **No direct capture of a call app's audio on mobile.** iOS and Android do not allow it; "Online pelo viva-voz" covers it (the call on the loudspeaker, no headset).
- **No system audio on macOS.** The browser cannot capture a desktop app's audio there; use the web version of the call or the speaker method.
- **Screen off on a phone.** Browsers suspend the page: the recording pauses and "Retomar" continues it; nothing is recorded meanwhile.
- **No speaker separation in the transcript.** The two voices are mixed into one stream.
- **No video or screen recording.** The video track is stopped at once.
- **No unit-test runner in the provider app.** The pure logic of `audioCapture.ts` (support detection, constraints, state machine, `pauseWhenHidden`, `sourceFor`, `processingMatches`) is ready to be tested but has no tests; only build and lint plus manual checks.
- **A resume that adds a source is not audited.** `BeginRecording` on a resume adds the new source to the recording's set without a `recording_source_switched` entry (only `SwitchSource` audits); the destruction row still lists every source.
- **The source audit is not atomic with the source change.** `SwitchSource` adds the source to the buffer first and audits second; if the audit save fails the source stays added and the call throws (the client can retry).
- **Test gaps on the hub:** mode mismatch on a resume is tested on the buffers (a resume with another mode is refused with `invalid`) but not through a real hub; `forbidden` through a real hub and concurrent switches are not covered.
- **A buffer that expired and is re-opened can take another mode.** A resume of a live buffer must keep its mode, but an expired buffer leaves no memory of the recording id, so a dictation-mode begin with the same id is accepted (it needs the dictation confirmation; a session begin runs the consent gate again).
- **One destruction row per destroyed server copy, not per recording.** A recording swept during a pause longer than 10 minutes, a suspension or a disconnection (or whose finalize failed) and then re-sent by the client ends with an `abandoned`/`failed` row (note null) and then its final row (`transcribed`); no audio survives and the note page shows its own latest row. No keep-alive is sent. A finalize ack lost across a reconnect that is never retried ends with `abandoned` next to `transcribed`.
- **Audio sent after the finalize** is covered by the same row only when the client calls the finalize again after re-opening; otherwise the sweeper writes an `abandoned` row.
- **A failed finalize transaction still destroys the audio** and records a `failed` row (no note); a server restart loses in-memory audio with no row (by design, nothing to recover).
- **The cue outside our tab needs notification permission.** When the share stops or the page is suspended, the tab title gets "Gravação pausada · "; the system notification appears only if the browser permission was already granted (the app never asks for it), so on a desktop without it the cue is weak.
- **Hidden page pauses only on mobile.** On desktop the provider sits in the call tab, so a hidden page does not pause; only a real `AudioContext` suspension does (a deviation from the spec's wording, decided in the ledger; to be confirmed by the user).
- **Partial-join paths are untested in a browser.** Paths where only part of a new method joined during a switch (the call or the microphone missing) depend on `AudioMixer.add` throwing, which is unlikely in practice.
- **The exact-constraint retry for echo cancellation was not observed in a browser.** If a device cannot honour it, the plain stream is kept and the mismatch remains.
- **No begin audit for a session (deviation from spec §2.2, "the existing begin audit").** The source is kept in the meta and the destruction row; `recording_source_switched` is the only audit value naming a source. A dictation reconnect writes one `dictation_confirmed` per begin (see the consent gap above).
- **Not exercised in a browser or against a live server by the implementers;** the migration is not applied to the dev database, so `NoteEndpointTests` and other dev-database suites fail until it is. The Confluence page is pending.

## Pseudonimização

Third-party pseudonymisation (F-27; spec `design/specs/2026-11-17-pseudonymization-design.md`; chapter `documentation/46-pseudonymization.md`). The wording is "reduz a exposição de terceiros", never "anonimizado": the data stays pseudonymised personal data.

- **"Zé" and "José" get different tokens.** The fingerprint is of the normalised surface string; nicknames and spelling variants of one person are not linked (spec §9).
- **What the provider writes in review is not pseudonymised.** The manual note and any edit made in review keep the typed names (spec §9).
- **Names inside uploaded external documents and their extracted facts are not pseudonymised** (spec §9).
- **No provider-side legend of tokens.** It would rebuild a reversible map (spec §9).
- **Residual risk: with the patient's secret one can test a guessed name** against the stored fingerprints. No mapping from a token back to a name exists.
- **Sentence-start over-suppression.** The first-name safety net also fires at the start of a sentence, so ordinary words that are first names ("Rosa", "Clara", "Vitória", "Glória") may become person tokens; over-suppression is preferred to a leak. The same goes for a capitalised word right after a name (an organisation after a person) and for a segment cut inside a name that the 200-character overlap does not recover.
- **A relative with the patient's surname stays partly visible.** The patient's own names are never tokenised, so "Pedro Silva" for a patient "Ana Silva" becomes "[P1] Silva".
- **The provider's first name alone is not excluded.** Only the provider's full profile name is; a third party who shares the provider's first name is replaced.
- **No nickname field.** `Patients` has none, so a nickname of the patient is replaced unless it is also a name of the patient.
- **A legacy note restructured before the backfill converts it still sends its original names to the in-process model.** Until the backfill converts it, a legacy transcript is restructured and theme-suggested from its original text; the draft sections written before are never converted either (the notice is shown on the transcript only). Accepted by spec ("applied from now on").
- **Backfill assumes a single server instance.** Two instances would both process a running backfill; the guarded update keeps one conversion per note but the `Total` can be decremented twice for a note changed by the other.
- **The backfill advances only between live requests** (background priority on the model gate), and a run over the 12-minute budget counts as a failed note.
- **Backfill HTTP paths are tested through the service.** The 202 and 409 answers and the retry endpoint's authenticated paths are covered through `TryStartAsync` and `PseudonymizationRetry`, not through an authenticated HTTP call; only the 401 is tested over HTTP.
- **The 12-minute run budget is an estimate** (`NoteStructuring:PseudonymizationRunTimeout`, about 2 tokens per second plus prompt evaluation), not measured on the target CPU.
- **A restart loses the held text.** After a restart or after 10 minutes a failed note cannot be retried; a typed AI-mode note left in `Processing` by a restart is failed with `server_restart`.
- **Development key ring uses DPAPI.** Without a certificate the pseudonymisation keys in `PseudonymizationKeys` are bound to the Windows user: a dev database copied to another machine or user loses every patient secret (tokens change, existing patients fail until the secret row is deleted).
- **Certificate rotation needs the old certificate installed** and listed in `DataProtection:PreviousCertificateThumbprints`; losing it makes the older keys, and so the secrets they protect, unreadable.
- **Real-model quality is a manual check.** Tests use a fake detector with fixed answers; the prompt on real Portuguese clinical speech is verified only by the user.
- **Not exercised in a browser or against a live server by the implementers;** the migration is not applied to the dev database. The Confluence page is pending (spec §10).

## Transcrição como fonte

Transcript as source (F-28; spec `design/specs/2026-11-19-transcript-source-design.md`; chapter `documentation/47-transcript-source.md`).

- **No per-note override of the retention.** The period is one setting per provider (spec §6).
- **A purged transcript cannot be restored.** Lengthening the period never brings back text already deleted (spec §6).
- **Audio retention is out of scope:** the audio is already destroyed after transcription (chapter 45).
- **Purge granularity is the daily run.** The job runs once a day at 03:00 (São Paulo); "Transcrição guardada até {data}" is the day of the run that deletes it, and "apagar ao assinar" is immediate only through the signing path, with the daily job as backstop.
- **The transition is per provider, 30 days from the migration.** Until then nothing is purged and Settings shows the pending count.
- **The PDF proof relies on extracted text.** PDFs are compressed, so the tests check the PdfPig-extracted text (positive controls included), the text/JSON entries of the ZIPs and the DTO reflection test; a new export path must be added to the proof by hand.
- **The migration is not applied to the dev database** and the UI is not exercised in a browser; the Confluence page is pending (spec §7).

## Guarda e descarte

Retention and compliance panel (F-06; chapter `documentation/30-retention-panel.md`).

- **The discard dialog shows categories, not counts.** The server knows the counts only after the discard,
  so the dialog lists what is deleted and what is kept; the exact counts are on the disposal term.
- **Export ZIPs made before a discard keep the record** until they expire (`ExportSweep`), and so does any
  copy the provider downloaded. The discard does not touch them.
- **The Keycloak user of a patient portal account is not removed.** Only the `PatientAccounts` row is
  deleted, and only when no other provider's patient row uses it.
- **The guard rule per record kind is not used beyond `prontuario`.** `RetentionRules` can hold other
  kinds, but the clock reads only the `prontuario` row.
- **The per-note and per-document audit rows of a discarded patient are deleted** (they hold clinical text
  and have restrict foreign keys). Only the `patient_discarded` row (ids and counts) and the provider-level
  rows remain.
- **No e-mail alerts, by decision.** Deadlines and unsigned notes reach the provider only through the bell
  and the page.
- **Not exercised in a browser;** the page, dialog and settings section are type-checked and built only.

## Exportação

Full account export (F-60; chapter `documentation/24-account-export.md`).

- **F-57 and F-56 own the 60-day window and the deletion.** D-08 promises the export for 60 days after
  cancellation, and (Terms 10.3, FAQ) after a trial ends or an account is suspended, then deletion; only
  active accounts can export today, and nothing deletes account
  data.
- **The downloaded ZIP leaves our control.** It holds patients' health data, is not encrypted and has no
  password; the screen only warns the provider.
- **Whole-account text in memory.** The text of the entire account is loaded before the ZIP is written
  (PDFs are streamed); a very large account costs memory in proportion. Not measured.
- **Single instance assumed.** The queue is in-process and the restart sweep fails every queued or
  running export, like `OrphanNoteSweep`; with several instances it would fail another one's job. A
  shutdown also leaves a running export until the next start.
- **Retention is 7 days**, swept hourly; after that the provider generates a new export.
- **Excluded on purpose:** voice transcripts, the original typed text and audit values. Pending AI theme
  proposals are included and flagged. A signed document whose PDF is neither stored nor renderable shows
  "PDF indisponível" (text kept in the JSON and HTML).
- **Termos:** cláusula de preservação após suspensão ainda com [60] entre colchetes — decidir junto
  com F-56.
- **Manual browser check pending** for the "Exportar meus dados" section (request, polling, download,
  retry, expired, bell link); so are the new `.http` requests against a live AppHost.

## Portal do paciente e convites

- **Invitations:** no re-send rate limit; no reminder before expiry; the registration form
  does not prefill the invited email.
- **Dev only:** patient registration must start from the patient app origin (5274); from
  5273 Keycloak refuses the `redirect_uri`.

## Contas e e-mail

- **Email in production.** Verify a sending domain in Resend and configure `Email__*` in the
  deployed environment. Keycloak has no production SMTP either: account verification and
  password reset do not work outside dev. Until a domain is verified, Resend's sandbox only
  delivers to the account owner's own address.
- ~~**Login theme hides Keycloak's global messages**~~ Resolved 2026-12-04 (S-1): `Template` renders
  `kcContext.message` through `TemplateMessage.tsx`; pages that already show the field error hide it (chapter 15).
- ~~**2FA with several authenticators breaks login**~~ Resolved 2026-12-04 (S-1): `LoginOtp.tsx` lists the
  devices and posts `selectedCredentialId`; "Esqueci a senha" now uses the custom flow "reset credentials keep otp" and
  never touches the OTP (user decision: a lost authenticator goes through support). Pending: the user's browser check.
- ~~**OTP policy**~~ Resolved 2026-12-04 (S-1): `HmacSHA1` with look-ahead 1 in all three realms; existing
  environments are synced with `tools/keycloak-realm-sync/2026-12-04-login-fixes.mjs` (SHA256 enrolments must be redone).
- **Password history removed from the providers realm** (2026-10-08, user's decision): the
  policy is now `length(12) and notUsername and notEmail`. The owners realm still has
  `passwordHistory(10)`.

## LGPD e segurança

- **Patient rights (LGPD).** The portal cannot list or remove provider links, and the
  patient cannot delete their account. `Patients.AccountId ON DELETE SET NULL` is ready.
- ~~**PHI read logging.**~~ Resolved 2026-12-07 (S-2): provider reads are written to `AccessLogs` and appointment
  changes to `AppointmentHistory` (chapter 55). Built on `feature/phi-read-logging`, not merged.
- **No export of the access log.** The provider can only read it on screen (tab "Acessos").
- **No patient-portal view of the access log** (phase 2).
- **Break-glass endpoints still do not exist:** `staff` rows are never written, only the columns are ready.
- **Patient-cookie reads are not logged:** the read-log filter acts only for a provider id.
- **Discard race:** a read in flight while the patient is discarded can leave one `AccessLogs` row (the writer
  checks `DiscardedAt`, the discard deletes without a lock, and there are no triggers on the new tables).
- **Duration-only or modality-only edits are not in the appointment history** (no action fits; a confirmed
  appointment reset to scheduled by such an edit is recorded as `status_changed`).
- **A split's regenerated occurrences start a fresh panel history:** they have new ids; the patient tab shows both.
- **Note creation (marks the session attended) and live finalize do not refresh the "Histórico" panel query;**
  it refetches the next time the panel opens.
- **Polling inflates read counts** (S-2, 2026-12-07): screens that poll a `LogsRead` route while work is pending
  (`DossiersCard`, `DocumentFactsModal`, `ExternalDocumentsCard`, `ReceivedDocumentsList`, `NoteThemes`, the note page)
  and react-query's refetch on window focus each count as a read, so the "Acessos" tab can say e.g. "abriu o dossiê —
  40 vezes". The spec counts requests, not views; a fix would skip background refetches (e.g. a header) or not count them.
- **Access-log paging can shift a row** (S-2, 2026-12-07): pages are ordered by `LastAt`, which a later read in the same
  15-minute window moves, so a read between two "Carregar mais" clicks can show one line twice or skip one. Acceptable;
  a keyset cursor would fix it.

## Qualidade

- **No frontend automated tests**; UI is verified manually in the browser only.
- **`anamnys-aspire.Server.http`** has no requests for the appointment or patient endpoints.
- **Tests load `appsettings.Development.json`**, so the server under test downloads
  `ggml-base.bin` on the first transcription job if it is not in the model directory; this
  may slow CI.
- ~~**`.gitignore` ignores `**/src/routeTree.gen.ts`**, contradicting the CLAUDE.md gotcha~~ Resolved 2026-12-07: the
  CLAUDE.md gotcha now says it is generated and gitignored.

## Documentação

- **Notion "Modelo de Dados":** add `PatientAccounts` (split from `Patients`),
  `PatientDiagnoses`, `PatientInvitations` and `Patients.ArchivedAt` / `ContactEmail`.
  Blocked by the workspace's block limit.
- **`anamnys-aspire/CLAUDE.md`** frames HIPAA/BAA as hard requirements; the product operates
  under the LGPD (processor agreements, art. 39). Align the wording.
- ~~**`anamnys-aspire/CLAUDE.md` route tree gotcha is stale**~~ Resolved 2026-12-07: it now says the file is generated
  and gitignored (clean checkout: bare `npx vite build` first).

## Concluído

- **Patient portal (delivery 3):** done in `2026-10-04-patient-portal-sessions`.
- **Provider app accepted a patient-only session:** fixed in `fix/realm-scoped-session`.
- **Appointments had no write path:** done in `2026-10-05-provider-calendar`.

## Faturamento (convênios)

- The provider sidenav entry "Faturamento" (`/billing`) is hidden (feature flag `billing: false` in `packages/shared/src/api-mock/featureFlags.ts`, 2026-11-07): the route never existed. It comes back with group F (F-19 to F-22, TISS/TUSS).

### F-1 TISS guides (2026-12-01, chapter 50)

- **Portal acceptance and the hash are unverified.** Every XML validates against the committed 4.03.00 XSD and the hash follows the ANS manual (tags ignored, Latin-1, MD5), but no real operator or portal has received a file. The user must upload a batch to an insurer's portal (or test validator) to confirm it.
- **Keycloak registration still asks "Número do CRP"** (user decision 2026-11-29; since 2026-12-04 it also asks the UF, `crpUf`, written to `CouncilUf`). A physiotherapist registers as a CRP and then fixes council type, number, region, UF and CBO in the profile.
- **Every provider must fill the council UF** (state acronym) before a guide can be marked ready; existing providers have none (no backfill, because a CRP region does not map to one state). Already ready guides without UF or CBO are caught only at batch time (422 `missing_values`).
- **CBO for psychology is limited to 251510 and 251545**, the only psychology CBOs in the TISS domain dm_CBOS 4.03.00; other valid CBO codes would fail the XSD.
- **Only SP/SADT guides.** Consulta guides, honorários and other types are not built; consultation codes (50001221, 50000144, 50001248, 50000241) are sent as SP/SADT with `tipoAtendimento` 04 and `tipoConsulta` 1 or 2 derived from earlier guides (patient, provider, insurer); an insurer that classifies differently will deny. F-20 should check this.
- **No webservice sending**; the provider uploads the XML to the portal and marks the batch as sent.
- **Authorization date is typed by the provider** until F-21 links a real authorization; no balance or expiry alerts.
- **The note's guide is found by listing all guides** (`NoteGuideAction`); the API has no `noteId` filter. The guides list (`GET /api/phi/tiss-guides`) also has no paging; add `noteId=` and paging in F-2.
- **A draft created with a CRP-registered physiotherapist (before switching the profile to CREFITO) keeps a psychology code**; after the switch the code is refused (`procedure_profession`, 400 on PUT) and the provider must pick a physiotherapy code.
- **Orphan PHI files:** if deleting an unsent batch commits and the object delete from the store then fails, the XML and ZIP stay in the bucket with no row pointing at them (only a log line by exception type).
- **Latin-1 sanitising can lengthen a value after the length check** (for example an exotic character becoming "..."), giving a schema error instead of a missing-field message; rare.
- **Catalog scope (D-04):** RPG, Pilates, quiropraxia, hidroterapia, hospital codes, 50000519 and the physicians' psychotherapy codes are not in the 32-code catalog; those procedures cannot be billed yet. Operators that still use 50000462 need a decision (it does not exist in Table 22 202609; 50001221 is seeded instead). No seeded code has a minimum duration, so the suggestion by duration does not discriminate; physiotherapy guides start without a procedure.
- **A guide's CID-10 goes nowhere:** the 4.03.00 SP/SADT guide has no CID element, so the optional field is kept on the guide but not sent or printed.
- Fixed defaults with no field (documented in chapter 50): `caraterAtendimento` 1, `indicacaoAcidente` 9 (an accident-related physiotherapy case would need a field), `atendimentoRN` N, CNES 9999999.
- Editing a plan's card number does not change ready or sent guides (card snapshot), so a renewal needs the guide back in draft.
- The provider's "valid until" of a plan is checked only when marking ready (`plan_expired`).
- Minor UI: a council UF cannot be cleared once set while a council exists; `parseBrl("1.234")` is refused as three decimals; `routeTree.gen.ts` is gitignored on this branch although CLAUDE.md says it must stay committed (already listed in the Qualidade section).

### F-2 insurer authorizations (2026-12-02, chapter 51)

- **The renewal request itself is done in the insurer's portal**; the system only warns (bell, tab, calendar).
- **Forecast warnings follow a single create, a single edit, a new series and a series split ("esta e as seguintes")**; there is no drag-move in the calendar, and patient self-booking does not warn.
- **The first job run emits "closed" notices for every long-expired authorization** (no age cutoff).
- **Notice dedupe is check-then-insert**, protected by the unique index per provider; the loser of a race is retried on the next daily run.
- **Going back to draft keeps a stale authorization number** on the guide until the next save.
- **The forecast may over-warn when two authorizations cover the same date** (appointments carry no procedure code).

### F-3 pre-submission checks (2026-12-02, chapter 52)

- **Rules start empty:** no defaults from the ANS; the provider types them from each insurer's contract.
- **A count-based dismissal holds if the month or year count grows:** the counts are not part of the fingerprint.
- **After a rule edit, ready and batched guides show pending warnings again,** and the batch count (`guidesWithDismissedWarnings`) leaves them out until dismissed again.
- **The batch list recomputes the warnings of every batched guide on each call** (no paging, no caching).

### F-4 denial history (2026-12-03, chapter 53)

- **The insurer's TISS return XML (demonstrativo de análise de conta) is not imported;** denials are typed from the statement.
- **Recovered and kept record the server date:** the client cannot send the recovery date (only the appeal sent date is accepted).
- **The report moves a guide's sent amount to its return month:** a guide is dated by `ReturnedAt`, else by its submission date, so registering the return changes the month it counts in.
- **Table 38 descriptions are trimmed of edge spaces** by the extractor; inner spacing is kept, so they are not byte-exact to the sheet.
- **The Enviadas tab fetches all guides and filters on the client,** and each call also computes the F-3 warnings of every draft and ready guide. Later: a multi-status filter (`status=submitted,paid,denied`) on `GET tiss-guides`.
- **The return date is not checked against the submission date:** only against the service date and today, so a statement dated before the guide was submitted is accepted.

## Marcadores de fala

Speech markers (F-47a; chapter `documentation/54-speech-markers.md`).

- **F-47b: no voice separation for single-microphone modes.** In person and speakerphone recordings get only pauses and a whole-session speech rate (attribution `none`); no patient share. Accepted: F-47b (diarization) was DROPPED by the user 2026-12-13: a fragile, costly feature for a small gain (new native dependency and models, a biometric voice sample, frequent misattribution with one microphone, embedding-model licence unverified).
- **The chart's dashed mean is computed in the browser,** per place over all points of the series, so it is not split by pause threshold or by attribution as the note's baseline is, and it includes the latest session. After a provider changes the threshold it can differ from the baseline on the note. Fix: return the server baseline in the series endpoint.
- ~~**Nine tests were unverified:** 8 `TranscriptionHub` tests (including `SendActivity_...`) and 1 `SpeechMarkerEndpointsTests` test stop at login because the dev Keycloak user `dev.provider` has no `crpUf` (required since S-1).~~ Resolved 2026-12-05: CRP attributes set on the dev user; `TranscriptionHub` 11/11 and `SpeechMarkerEndpoints` 8/8 pass.
- **Not exercised in a browser:** the recorder timeline (no unit test in `apps/provider`), the chart, the note block and the setting; only build and lint.
- **The note shows nothing for reasons `dictation` and `none`;** only `too_short` has a line. A failed measure on a recording is therefore silent for the provider (only the log shows it).
- **Cached old worklet:** without the sample count no timeline is sent and the recording gets attribution `none`.
- **A finalize answered `buffer_expired` loses the timeline already sent;** the 70 % rule then gives attribution `none`.
- **The voice-activity floor assumes a dip in some seconds of the recording;** audio voiced end to end would raise it to speech level.
- ~~**The dev database has no F-47a schema until the migration is applied.**~~ Applied to the dev database 2026-12-05.

## Planos e permissões

Plans and entitlements (F-50, F-51; chapter `documentation/57-plan-entitlements.md`).

- **Billing is off until F-52/F-53:** `Billing:Enabled` defaults to false, so every provider has every key and no plan notice shows. Switching it on needs `Billing:EnabledAt`, and until checkout exists nobody can subscribe: after the 14-day window every provider would have no keys.
- **Trial claims are not called yet:** `TrialClaims.ClaimAsync` is built and tested; the checkout (F-52) has to call it.
- **No subscription screen:** the provider sees only the "<recurso>: disponível no plano X" notices; there is no page to see the plan, the trial end or to change plan.
- **The recording quota (20/60/120 a month) is only published:** F-58 enforces it; until then the pricing page promises a limit the server does not apply.
- ~~**The pricing link in the notice is `/pricing`:**~~ Fixed 2026-12-15: `appUrls.pricing` points at the web app (port 5275 in dev).
- ~~**Provider screens not exercised in a browser.**~~ Browser-tested by the user 2026-12-15 (Profissional). Still open: judgement calls on the server side are listed in the task 2 report (facts discard as delete, medication from a fact under `external_documents`, marks gated by `own_room`).
- **Prices and quotas rest on an estimate of processing cost,** to be checked against real machine time once testers use the app (design section 9).

## Financeiro

Session finance (F-72; chapter `documentation/58-session-finance.md`).

- **Not exercised in a browser:** the Financeiro page, the appointment block, the payment dialog, the calendar badge, the patient card and the two price fields were built and compile (provider build and lint clean) but nobody has used them.
- ~~**The dev database needs `design/migrations/2026-12-15-session-finance.sql`.**~~ Applied 2026-12-15; the server `*Finance*` and `*Appointment*` tests pass against it (278/278 on 2026-12-16).
- **A session's price cannot be reset to "sem valor":** the price field takes a value only; once set, a session can be changed to another price but not back to none.
- ~~**The appointment details linked a convênio session to the Convênios list, not to its guide:**~~ Fixed in fix round 1: the appointment list item carries `guideId`.
- ~~**The patient card is one month at a time:**~~ Fixed 2026-12-16: the finance lists hold all open sessions of any month and the card shows them all.
- **Sessions attended before F-72 are not in any finance view** (no billing type); they enter on their first finance change. No backfill.
- **No CSV download feedback:** the export is a plain link; an error answer (invalid month) would show the browser's own page.
- **Out of scope by design:** expenses, cash flow, NFS-e, bank reconciliation, partial payments, prepayments, convênio copay.
