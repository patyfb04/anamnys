# Chapter 48: Own Room, Call and Resilience (F-38 to F-41, F-43)

How an optional, self-hosted video room works: a 1:1 WebRTC call between the provider and the patient, signalled over our
own SignalR hub, relayed (when it has to be) only by our own coturn, with a pre-join check on both sides and recording
from the room through the existing live-session pipeline (new source `room`). Last checked against the code on
2026-11-27 (H2-1 and H2-2 are merged into `develop`; H2-2 merge `c29c2a5`). Designs: `design/specs/2026-11-21-own-room-call-design.md` (H2-1: F-38, F-39, F-40) and
`design/specs/2026-11-26-own-room-resilience-design.md` (H2-2: F-41, F-43; sections 14 to 18 here). H2-3 (F-42: marked
moments and the session panel) is chapter 49. Depends on chapter 45 (recording sources, mixer), chapter 44 (consent gate) and the appointment
confirmation and reminder e-mails.

What a future change has to respect: the room is OPTIONAL and off by default, and nothing else may depend on it
(section 1); media never passes through our application servers, only through coturn as encrypted relay (section 2); the
patient's SDP and ICE are never relayed before admission, and SDP, ICE, tokens and names are never stored or logged
(sections 6 and 9); a link is one per appointment and only its hash and a Data Protection copy are stored (section 3);
`OfferOwnRoom` is read and written with SQL and is deliberately **not** mapped on the `Provider` entity (section 10); the
secret and at least one `turns:` URL are required outside Development (section 11); audit values carry ids and codes,
never names or tokens (section 9); the hub's `Offer` always takes both arguments, `(sdp, restart)`, because SignalR binds
by argument count (section 14); the patient is only told "external tool" after the provider's switch really took effect
(section 17).

---

## 1. Purpose and scope

F-38 (the room), F-39 (self-hosted STUN/TURN), F-40 (pre-join check) and the recording from the room. Decision D-06
(2026-11-03): the own room is OPTIONAL. The provider turns it on in Settings → Agenda ("Oferecer sala Anamnys nas
consultas online", default **off**); only then does an online appointment get a patient link in its e-mails. A provider
who keeps using Meet, Zoom or the phone loses nothing. Web only: provider on a desktop browser, patient on a mobile or
desktop browser.

H2-2 (sections 14 to 18) adds F-41 (fast rejoin, ICE restart, audio-only degradation, Wake Lock) and F-43 (the
external-tool fallback), plus a microphone mute that reaches the recording, a sticky call video and a hint under "Iniciar
gravação".

Out of scope (section 13): instrumentation (F-42, H2-3), chat and screen share.

---

## 2. Architecture

- **Peer to peer.** One `RTCPeerConnection` between the provider's browser and the patient's. The provider always makes
  the offer (when it receives `PeerJoined("patient")`), the patient answers.
- **Signalling** only over our hub `/hubs/room` (section 6). It carries SDP, ICE candidates and room events, nothing else.
- **STUN and TURN** are both our own coturn (`coturn/coturn:4.7.0`, an Aspire container in the dev graph); no public STUN
  is used anywhere. Media reaches our network only as TURN relay, encrypted end to end by DTLS-SRTP (coturn cannot read
  it).
- **Short-lived credentials.** coturn runs with `use-auth-secret` (the TURN REST API). `TurnCredentials.Issue(roomId, now)`
  gives username `"{unixExpiry}:{roomId}"` and credential `base64(HMAC-SHA1(secret, username))`, valid 4 hours, only to
  someone who passed the room's checks (provider session, or the patient's room cookie). Without a secret the list holds
  STUN only.
- **Recording** is not part of the call: the provider's browser mixes its microphone and the patient's incoming audio and
  sends it through the live-session pipeline (section 7). The call works without recording.

---

## 3. The patient link

Code: `OwnRoom/RoomTokens.cs`, `RoomService.cs`, `RoomRules.cs`, `RoomCookie.cs`.

- **One link per appointment.** A token is 32 random bytes, base64url (43 characters), in `{portal}/sala/{token}`; nothing
  identifying is in the URL. `RoomSessions` stores the SHA-256 hash (`EntryTokenHash`, unique) for lookup and a **Data
  Protection copy** (`EntryTokenProtected`) so the same link can be handed out again without issuing a new one.
- **Copy vs regenerate.** "Copiar link do paciente" returns the existing link (the e-mailed one included); it issues one
  only when none exists. "Gerar novo link" (behind a confirmation) replaces it: the old link, including the e-mailed one,
  stops working, `FailedBirthDateCount` goes back to 0, and a patient connected with the old link is thrown out (section 5).
  A regenerate is also how a blocked link is reopened.
- **E-mails.** When `OfferOwnRoom` is on, the server `OwnRoom:Enabled` is true, the appointment is online and the patient
  has a birth date, the confirmation and the 1-hour reminder carry "Entrar na sala" with the link (a token is issued
  at send time if none exists, after the send succeeded). Without the birth date the link is not offered: the patient could
  never pass the check.
- **Window** (`RoomRules.Evaluate`, pure): open when `StartsAt - 15 min <= now <= EndsAt + 30 min` (ends included),
  provider setting on, modality online, room not ended. States: `not_yet_open` (with `opensAt`), `open`, `expired`
  (cancelled, `attended`, `no_show`, past the window or ended by the provider), `blocked`. Blocked beats not-yet-open
  but not expired.
- **Birth-date check.** `POST .../verify` compares the patient's birth date; a mismatch answers 400 with the remaining
  attempts; the **5th** failure blocks the link until the provider regenerates it. A patient who already passed is not
  affected by later failed attempts (a stranger guessing dates cannot kick a verified patient out).
- **Cookie bound to the link.** A successful verify sets `__Host-anamnys-room` (HttpOnly, Secure, SameSite=Strict,
  Path=/, expires at the window end); the value is a Data Protection payload with room id, appointment id and expiry,
  plus a tag of the current link. The hub and `ice` accept it only while the link is the same: a regenerated link voids
  the cookie. A reload with the cookie skips the birth-date step.

---

## 4. Admission and takeover

- **Waiting room.** The patient joins the hub and waits; the provider gets `PatientWaiting` and "{Paciente} está na sala de
  espera — Admitir". Admit is the hub `Admit()` or `POST .../room/admit`; both need a patient connected and waiting now.
  Before admission nothing crosses between the seats in either direction.
- **Two seats.** Each room has one provider seat and one patient seat. A third connection gets `occupied`.
- **Takeover.** A participant who returns on a new connection (reload, another tab, network switch) takes its own seat
  at once: same provider id, or a patient whose cookie carries the same link tag. The old connection gets `Replaced` and is
  disconnected; a patient admitted with that link is re-admitted automatically. The provider then re-offers.
  Clients treat `occupied` as "reconectando…" and retry with backoff.
- **Ending.** "Encerrar sala" (hub `End()` or `POST .../room/end`) sends `Ended("ended")` to both and is **final** for the
  appointment (the link becomes expired). "Sair da sala" only leaves: the patient gets `PeerLeft` and can be admitted
  again.

---

## 5. Revocation

A regenerated link voids the patient's pass: the server re-checks the connected patient after every link issue; a stale
pass gets `Ended("revoked")` and is disconnected, the provider gets `PeerLeft("patient")`. Cancelling the appointment or
turning the room setting off is **not** pushed to an already-connected patient (the check is point in time: on negotiate,
connect and every `Join`); see section 13.

---

## 6. Endpoints and the hub

All routes answer `Cache-Control: no-store`.

**Public** (`/api/public/room`, the `public` rate-limit policy, anonymous):

| Route | Result |
|---|---|
| `GET {token}` | `200 { state, opensAt, providerName }`; with this link's room cookie also `roomId`, and `returning: true` when the patient was already admitted and the room is not ended (absent otherwise); no patient data before verification; unknown or malformed token 410 |
| `POST {token}/verify { birthDate }` | `200 { roomId }` + cookie; 400 `birthdate_required` or `birthdate_mismatch` with `remainingAttempts`; 409 `{ code, state, opensAt }` (`blocked`, `not_yet_open`, `expired`); 410 |
| `GET {token}/ice` | `200 { iceServers, iceTransportPolicy }` with the room cookie; 401 without it; 409 not open |

**Provider** (`/api/phi`, provider cookie only, 401 first, 404 for another provider's or unknown ids):

| Route | Result |
|---|---|
| `POST appointments/{id}/room/link` | `{ url }`; copy or regenerate; 400 `patient_birthdate_missing`; 409 `room_disabled`, `not_online`, `room_closed` |
| `GET appointments/{id}/room` | `{ roomId, state, opensAt, patientWaiting, patientJoinedAt, admittedAt, endedAt, iceServers, iceTransportPolicy }`; creates the `RoomSessions` row while the room is not expired |
| `POST appointments/{id}/room/admit`, `.../room/end` | the view; idempotent; 409 `no_room`, `room_not_open`, `patient_not_waiting` |
| `GET/PUT providers/me/room-settings` | `{ offerOwnRoom }`; PUT 400 `invalid` without a boolean |

**Hub `/hubs/room`** (JSON protocol). The provider authenticates with the provider session cookie; the patient connects
with `?role=patient` and the room cookie (the cookie is read only with that role, so a provider who also holds one stays
a provider). Otherwise negotiate answers 401. Every client method returns `{ status }`.

| Method | Who | Notes |
|---|---|---|
| `Join(roomId)` | both | `ok`, `not_found`, `not_open`, `ended`, `revoked`, `occupied`, `not_joined` (the connection closed while the Join ran), `forbidden` (no role) |
| `Leave()` | both | `ok`, `not_joined` |
| `Admit()`, `End()` | provider | same rules and audit as the REST routes |
| `SetRecording(bool)` | provider | the provider's recorder state; the admitted patient gets `Recording(bool)` |
| `Offer(sdp, restart)`, `Answer(sdp)`, `IceCandidate(c)` | both | relayed to the other seat only after admission (`not_admitted`, `no_peer` otherwise); `restart` is required, `false` for a first offer (section 14) |
| `SetVideoPaused(paused, automatic)` | both | only when paired, otherwise `not_joined` or `not_admitted`; relayed as `VideoPaused(paused, automatic)` to the other seat only (section 15) |
| `MoveToExternal(external)` | provider | `ok`, `not_joined`, `not_admitted`, `forbidden` (the patient); relayed to the patient as `MovedToExternal(external)` (section 17) |
| `ReportRelay(bool)` | both | `true` sets `RelayUsed` (sticky) |

Server events: `PatientWaiting`, `Admitted`, `PeerJoined(role)`, `PeerLeft(role)`, `Recording(bool)`, `Replaced`,
`Ended("ended"|"revoked")`, `Offer(sdp, restart)`, `Answer`, `IceCandidate`, `VideoPaused(paused, automatic)`,
`MovedToExternal(external)`. After an accepted `Join` the server sends the events that
describe the room's state at that moment. `PeerJoined` during a call means the other side has a new connection: close the
old `RTCPeerConnection` and negotiate again (a connection that only lost its network is recovered by an ICE restart
instead, section 14). Presence (the seats) is **in memory** (`RoomPresence`).

Data written: `PatientJoinedAt` (first accepted patient `Join` with the current link), `AdmittedAt`, `StartedAt` (first
time both are connected), `EndedAt`, `RejoinCount` (+1 per accepted `Join` after `StartedAt`), `RelayUsed`. A new link
clears `AdmittedAt` and `PatientJoinedAt`.

---

## 7. Recording from the room

- **Source `room`**, session mode only (`RecordingSources.Room`, chapter 45). Same G1 consent gate as `online_capture`
  (signed term, otherwise the assent or dictation options of chapter 44); the destruction log and the source switch accept
  it (`AudioDestructionLogs_Sources_ck`). Dictation with `room` is invalid.
- **In the provider's browser** the mixer (chapter 45) gets the microphone (a separate `getUserMedia`, echo cancellation on)
  plus the patient's remote audio track as a non-owning source; the recorder never stops the remote track. If the remote
  track ends while recording (patient left, new peer, room ended), the mic keeps recording and a notice says the patient's
  audio is not arriving; a new remote stream is mixed again. Pause, resume, stop and the G2 audio destruction are unchanged.
  The call's microphone button also mutes the provider's microphone in this recording (section 18).
  Starting needs the room open and `appointmentId` (the room needs a linked appointment).
- **No speaker method beside the room (ruling M2).** The room's call opens the microphone with echo cancellation on; the
  speaker method needs it off on the same device, and a device still open keeps its processing. So while the room's call is
  open "Pelo viva-voz" is not offered (`effectiveMethod`, `switchTargets`), and the room offers no switch to it. The cost:
  a provider who wants the speaker method must leave the room's call first. **Exception (H2-2):** while the provider has
  moved to an external tool (section 17) M2 is suspended: the speaker method can be chosen with the room still open and is
  not switched back to the room.
- **A speaker recording begun before the room opened** (`mustLeaveSpeaker` in `lib/audioCapture.ts`). Once the room's call
  is open and the patient's stream is live, a running recording on the speaker method switches to `room` automatically
  through the usual switch (once per open room; a paused recording switches right after it is resumed), with the toast "A
  gravação passou para a Sala Anamnys". Until then the panel warns that the patient's voice may not be recorded; if the
  automatic switch fails the warning stays and "Trocar para a Sala Anamnys" is offered by hand.
- **Server-driven patient badge.** The patient always sees "Gravando para transcrição" while recording, and the badge is
  driven by the server, not by the patient's client: `Recording(true)` is sent while the provider's `SetRecording(true)`
  holds **or** a session recording of this appointment is open on the server (until finalize or the idle sweep). The
  provider's client re-sends `SetRecording` after every accepted `Join`. If the recording consent is pending, the patient
  page shows a non-blocking notice pointing to the consent e-mail (no link: the consent token is stored hashed).

---

## 8. The pre-join check (F-40)

Both sides, built from the same pure modules in `packages/shared/src/lib` (`ownRoomPrejoin`, `ownRoomBrowser`,
`ownRoomMedia`, `ownRoomPeer`): unsupported-browser notice; camera preview; microphone level meter; speaker test tone;
connectivity test with our ICE servers (relay found, "TURN unreachable" warning, or test failed: it never blocks, the call
still tries direct); per-browser unblock instructions (Chrome, Edge, Safari on iOS, Chrome on Android, generic). **No
microphone: cannot enter.** Camera denied or failed with the microphone OK: enters audio-only with a notice; the provider
sees "Paciente sem câmera". The patient then gets a short guidance step (keep the tab open, headphones, a private place).

---

## 9. Audit and privacy

Actions (`AuditEntries_subject_ck`), field `own_room`, ids and codes only: `room_link_issued` (`"{roomId} provider"` or
`"{roomId} email"`), `room_patient_joined` (`"{roomId}"`, actor null), `room_patient_admitted`, `room_ended`
(`"{roomId} provider"`), and `room_settings_changed` (field `offer_own_room`, previous and new value `on`/`off`, actor the
provider). SDP, ICE, stats, tokens, birth dates and names are never stored or logged (SignalR log level Warning on both
clients). H2-2 adds no audit action and no migration; the server only logs the events `room_moved_external` (room id and the flag) and
`room_video_paused` (room id and the two flags) (section 17).

Link tokens in request paths (the room, consent, revocation, confirmation and invitation links, on the public APIs and on
the patient app's deep links in published builds) are redacted from the server's traces: `Sharing/PublicTokenPaths.Redact`
replaces every 43-character base64url path segment by `{token}` in `url.path`, `http.target`, `url.full` and the span name
(service defaults, `Extensions.cs`, on request start and stop). The exported logs carry no scopes (`IncludeScopes = false`),
so the hosting `RequestPath` scope never leaves the server. A reverse proxy's access log still sees the paths and must be
scrubbed at deployment (as for the share page).

---

## 10. Data and migration

Migration `design/migrations/2026-11-21-own-room.sql` (idempotent, mirrored at the end of `anamnys-db-script.sql`, appended
to every migration-test chain after `2026-11-19-transcript-source.sql`). **Apply it to every persistent environment before
the new server starts.**

- `RoomSessions` recreated (the legacy table was empty; the migration stops with an error if it holds rows) with
  `ProviderId`, composite FK (`AppointmentId`, `ProviderId`) to `Appointments` (new `Appointments_Id_ProviderId_key`),
  `EntryTokenHash` unique, `TokenIssuedAt`, `FailedBirthDateCount` (0..5), `PatientJoinedAt`, `AdmittedAt`, `StartedAt`,
  `EndedAt`, `RejoinCount`, `RelayUsed`, `CreatedAt`; the hash and its issue time are both null or both set.
- `Providers.OfferOwnRoom boolean NOT NULL DEFAULT false`, read and written with SQL and **not mapped on `Provider`** (the
  `TranscriptRetentionDays` pattern); the e-mail worker reads it through `to_jsonb(p)`, so it works on a database without
  the migration.
- `AudioDestructionLogs_Sources_ck` accepts `room`; `AuditEntries_subject_ck` gains the five actions.
- **Order.** own-room must run after `2026-11-16-transient-audio.sql`, as every chain already does. That older migration
  drops and re-adds `AudioDestructionLogs_Sources_ck` without `room`, so re-running it after own-room would silently narrow
  the check (every later room recording's destruction row would then fail). Old migrations are not edited: if
  transient-audio is ever re-run, run own-room again after it.

---

## 11. Configuration

| Key | Meaning |
|---|---|
| `turn-secret` (AppHost secret parameter, the seventh) | HMAC secret; passed to the server as `OwnRoom__TurnSecret` and to coturn as `static-auth-secret`. Set before the first `aspire run`: `dotnet user-secrets --project anamnys-aspire.AppHost set "Parameters:turn-secret" "$(openssl rand -hex 32)"` |
| `Parameters:turn-external-ip` | the address clients use to reach coturn (default `127.0.0.1`, both browsers on this machine); coturn `--external-ip`, and the host of `OwnRoom__TurnUrls__0..2` (`stun:`, `turn:` udp, `turn:` tcp) |
| `turn-public-url` (AppHost parameter, publish mode only) | the production ICE URLs, comma-separated; the server splits them (`OwnRoomOptions.SplitUrls`) into `OwnRoom:TurnUrls` |
| `OwnRoom:Enabled` | server-wide switch, default true; false behaves as "setting off" everywhere |
| `OwnRoom:TurnUrls`, `OwnRoom:TurnSecret` | see above |
| `OwnRoom:ForceRelay` | dev only, default false: clients use `iceTransportPolicy: "relay"`, to exercise TURN |

Dev coturn: ports 3478 UDP+TCP and a relay range 49160-49179 UDP, published as in the Keycloak 8443 pattern; flags
`--use-auth-secret --realm=anamnys --fingerprint --no-cli --no-multicast-peers`, private, link-local, CGNAT and ULA peer
ranges denied, and `--allow-loopback-peers` only so a local test works (do not copy that flag to production).

**Production.** Outside Development the server **refuses to start** when the room is enabled without a secret and at least
one `turns:` URL, or with `ForceRelay` true. Production TURN runs over TLS on port 443 (`turns:`, so it passes restrictive
networks), with a real certificate and the public hostname; this is configuration only here. In publish mode there is no
coturn container: the parameter `turn-public-url` is a comma-separated list of ICE URLs, passed as `OwnRoom__TurnUrls__0`
and split by the server, and the publish-mode parameters are required even with the room off. The recommended set:

```
stun:turn.host:3478,turn:turn.host:3478?transport=udp,turn:turn.host:3478?transport=tcp,turns:turn.host:443?transport=tcp
```

STUN gives the browsers their public (server-reflexive) candidates, so two peers behind ordinary NAT connect directly
and only the rest are relayed; TURN over UDP is the cheap relay, TURN over TCP 3478 the next, and `turns:` on 443 the
fallback for restrictive networks. With `turns:` alone every call would be relayed over TCP. It cannot be tested locally.

---

## 12. Testing

Server (scratch databases, Aspire stopped): tokens (hash only, regenerate invalidates, 43 characters); window rule table;
TURN credentials (HMAC, expiry, no secret); public and provider endpoints (no patient data before verify, 5-attempt
block, scoping, 401 and 404, `no-store`); hub on an in-process Kestrel host (foreign provider and missing cookie rejected,
patient SDP not relayed before admission, third connection refused, takeover, revocation, recording event); recording source
`room` (consent gate, switch, destruction row); e-mail link only with the setting on; migration and chains; AppHost model
(coturn and `turn-secret`); the trace redaction of link tokens (`PublicTokenPathsTests`); the production ICE list split
(`TurnCredentialsTests`); a throwing recording listener during a sweep (`AudioDestructionTests`). Front: `npm run build`
and `npm run lint` in both apps; the state machines are pure but the apps have no unit-test framework. H2-2 added Vitest
to `packages/shared` (`npx vitest run` or `npm test` there): 56 tests in `ownRoomRecovery`, `ownRoomQuality`,
`ownRoomDevices` and `ownRoomMedia`. H2-2 server tests (written, not yet run when this was written, because a running
Aspire holds the fixture): `returning` in the public view (only with this link's cookie, only when admitted, absent when
ended), `Offer` relaying `restart`, `SetVideoPaused` relayed only when paired, `MoveToExternal` provider only and relayed
with its flag.

Manual for H2-2 (not done yet): close the patient tab and reopen the link and time it (target under 10 seconds);
DevTools offline and online, and network throttling, on each side for the ICE restart and the audio-only pause;
`OwnRoom:ForceRelay=true`; F-43 while recording from the room (the timer does not reset, the transcript has both parts,
two `recording_source_switched` rows); mute while recording; the speaker method with the room still open (does the
patient's voice reach the transcript?).

Manual (not done by the implementers): two browsers on the same machine (or a normal and a private window), provider in
one and patient in the other; `OwnRoom:ForceRelay=true` to force TURN and see "via TURN"; camera blocked and microphone
blocked at the patient; regenerate during a call; recording from the room and the patient's badge; a speaker recording
started before opening the room (the automatic switch). The dev patient app is plain HTTP on `localhost:5274`, so a phone
cannot be used as it is: from a LAN IP over plain HTTP the page is not a secure context, `getUserMedia` is blocked and the
`Secure` room cookie is not stored. Phone testing (iOS Safari: meter `AudioContext` and autoplay of the remote video with
sound) needs HTTPS (a tunnel, or `vite --host` with a dev certificate plus a matching `PatientPortal__BaseUrl`), and is
listed in the gaps file.

---

## 13. Where things are, and gaps

| Piece | Path |
|---|---|
| Migration | `design/migrations/2026-11-21-own-room.sql` |
| Server | `anamnys-aspire.Server/OwnRoom/`, `LiveSession/RecordingBuffers.cs` (`room`), `Notifications/` (e-mail link), `anamnys-aspire.AppHost/AppHost.cs` (coturn) |
| Shared modules | `packages/shared/src/lib/ownRoom*.ts` (H2-2: `ownRoomRecovery`, `ownRoomQuality`, `ownRoomDevices`, `ownRoomMedia`, `wakeLock`, with `*.test.ts`), `src/api/ownRoom.ts`; copy under `ownRoom.*` in `locales/pt.json` |
| Patient app | `apps/patient/src/routes/sala.$token.tsx`, `src/components/room/`, `src/lib/roomDevices.ts` |
| Provider app | `apps/provider/src/components/live-session/room/`, `components/settings/RoomSettingsSection.tsx`, `lib/audioCapture.ts`, `hooks/useLiveRecorder.ts` |
| Tests | `anamnys-aspire.Tests/OwnRoom/`, `Data/OwnRoomMigrationTests.cs` |

Limits and known gaps (full list in `design/gaps/2026-10-03-patient-flows-gaps.md`, section "Sala própria"):

- F-42 is built in H2-3 (chapter 49); not built: chat and screen share. Production TURN over TLS 443 is untestable locally.
- Cancelling the appointment or turning the setting off does not push anything to a connected patient.
- "Entrar na sala" shows only on the appointment's day.
- A camera turned off mid-call sends black frames; the other side does not show "sem vídeo".
- The speaker method is unavailable while the room's call is open (section 7): the provider must leave the call to use it,
  or first move to an external tool (section 17). With the room still open that method may lose the patient's voice to
  the room microphone's echo cancellation: a manual test is pending.
- Moving to an external tool with a switch that only half-joined (the tab picker answered but the announce is pending)
  does not tell the patient; the provider can choose it again after resuming.
- The remembered-devices key (`anamnys.room.<roomId>.devices`) stays in `localStorage` if the patient closes the page at
  the moment the room ends (opaque ids only).
- The sticky call column is not height-capped: on a very short window the controls can sit below the fold while stuck.
- The real iPhone lock-screen test of F-41 needs HTTPS (same gap as phone testing).
- Phone testing needs HTTPS (section 12); the dev coturn refuses a relay-to-relay call over a LAN address (private peer
  ranges denied, loopback only allowed), so `ForceRelay` is tested with both browsers on this machine.
- Presence is in memory: more than one server would need a SignalR backplane.
- H2-2 was built and checked only by build, lint and the shared unit tests: no browser or device test yet.
- Not exercised in a browser or on real devices by the implementers; the migration is not applied to the dev database and
  the `turn-secret` must be set; the Confluence page is updated separately.

---

## 14. Fast rejoin and ICE restart (F-41)

H2-2 (merged into `develop` 2026-11-27). Target: locking the patient's phone screen and reopening the link resumes
the session in under 10 seconds with the recording intact (measured manually, not yet).

- **Fast rejoin.** `GET /api/public/room/{token}` with this link's cookie adds `returning: true` when the room has an
  `AdmittedAt` and is not ended. The patient page (`routes/sala.$token.tsx`) then shows the step `rejoin` ("Voltando para a
  consulta…"): it asks for the camera and microphone with the device ids remembered for this room
  (`acquireRememberedMedia` in `ownRoomMedia.ts`; a device that is gone is retried once without its id) and joins at
  once, with no check and no guidance. If media cannot be had, or nothing is remembered, it falls back to the full check
  and then goes straight to the room. "Verificar câmera e microfone" is offered during the rejoin and in the
  reconnecting overlay. The hub already re-admits a returning patient; the provider's side needs nothing new: on
  `PeerJoined("patient")` it re-offers and the recorder mixes the new remote audio track into the same recording (no new
  consent).
- **Remembered devices.** After a pre-join check the patient page stores `{ audioInputId, videoInputId, audioOnly }`
  under `anamnys.room.<roomId>.devices` (`ownRoomDevices.ts`, `apps/patient/src/lib/roomDevices.ts`); only opaque ids.
  Cleared when the room ends or the link is revoked.
- **ICE restart.** A pure policy (`ownRoomRecovery.ts`): `disconnected` for 3 s, `failed`, or the browser `online` event
  while not connected gives `restart_ice`; up to 3 restarts, waiting 0, 2 and 5 s; a restart that does not reach
  `connected` in 10 s counts as failed; after the third, `new_peer` (a fresh connection and a plain offer); if that fails
  too, `give_up`. On the provider, `give_up` only dispatches media state `failed`, which is already how the screen reads
  (the overlay keeps "Conexão perdida — reconectando…" with the "Tentar de novo" button); nothing reconnects by itself
  any more, and only that button (or the patient rejoining) starts a new attempt. `connected` resets everything. The provider
  (offerer) calls `RoomPeer.restartIce()` and sends `Offer(sdp, true)`; the patient (answerer) applies a restart offer
  on its live connection (offers and candidates are serialised in `ownRoomPeer`; candidates for the new ICE credentials
  wait until the new description is set). A restart offer with no live peer is treated as a new connection. The call
  phase stays `reconnecting` during restarts.
- **`Offer(sdp, restart)`.** `restart` has no default value: SignalR binds hub arguments by count and a missing one
  fails, so clients always send it (`false` for a first offer). Server and apps ship together.
- **Wake Lock.** The patient page holds the Screen Wake Lock in the waiting room and during the call, re-requests it when
  the page becomes visible again, and releases it on leave. `packages/shared/src/lib/wakeLock.ts` is the helper the
  provider recorder's wake lock moved into (re-exported from `audioCapture.ts`). Unsupported or refused: silently
  nothing. The guidance step gains "Se a tela bloquear ou a página fechar, abra o link de novo — você volta direto para a
  consulta."

## 15. Audio-only degradation (F-41)

- **Quality (pure `ownRoomQuality.ts`).** Both sides sample `getStats` every 2 s on their outgoing video
  (`RoomPeer.stats()`; `sampleFrom`). A sample is poor when loss is above 10 %, RTT above 600 ms, available bitrate
  under 150 kbps, or the limitation reason is `bandwidth` with frames stalled. Poor for 8 s pauses the video; after an
  automatic pause, good for 20 s resumes it. While the video is not being sent (automatic pause, manual "Só áudio",
  camera off) the sample reads loss and RTT from the audio stream and ignores the bitrate estimate (audio-only traffic cannot lift it
  above 150 kbps), so a paused video does not look stalled or bandwidth-starved forever and can resume.
- **Effect.** `RoomPeer.setVideoSending(false)` is `sender.replaceTrack(null)`: no renegotiation, the local preview
  stays on. Audio is never paused by this logic.
- **Manual "Só áudio"** is a pill button beside the microphone and camera buttons (only with a camera). It pauses video
  the same way and never resumes by itself. The camera button stays independent; camera off blocks the automatic resume.
- **Telling the other side.** `SetVideoPaused(paused, automatic)`, relayed as `VideoPaused`, not stored. The sender sees
  "Conexão fraca — vídeo pausado para manter o áudio" (automatic only); the receiver sees a name tile over the video
  with "Vídeo de {nome} pausado pela conexão" or "{nome} está só com áudio" (manual). Cleared when the peer joins or
  leaves; re-told after each reconnection. The patient's older "no camera" notice key is now `ownRoom.call.noCamera`.

## 16. Server changes (H2-2)

`PublicRoomView.Returning` (set in `RoomService.ViewAsync` from `AdmittedAt`, no extra query), the hub methods and events
of section 6, and `ILogger<RoomHub>` in the hub. Relays still happen only when the pair is admitted, and the sender never
gets an echo. No migration, no audit action, no new data.

## 17. External-tool fallback (F-43)

Goal: switching from the own room to an external tool mid-session keeps everything already captured.

- **Provider.** In the room call panel, once the patient is in the call, the link-button "Com dificuldade? Continue na sua
  ferramenta de sempre" opens a dialog: "Capturar a aba da chamada" (only where the browser can capture a tab) or "Pelo
  viva-voz". Choosing one is the confirmation (it keeps the click's user activation for the tab picker).
  - **Recording running:** `switchMethod(target)`, the existing path: same recording, same consent, the partial
    transcript kept, `recording_source_switched` audited. The external state is set only if the switch fully took effect
    (`switchMethod` now resolves `true` or `false`); on failure or a cancelled picker nothing changes and the patient is
    not told.
  - **No recording:** only the method selection changes.
  - The room stays open. The panel then says "Sessão continuando em ferramenta externa" with "Voltar para a sala"
    (`switchMethod("room")` when recording, and `MoveToExternal(false)`). The provider may also "Sair da sala".
  - While external, ruling M2 is suspended (section 7) and the room's mic button mutes only the call, not the recording.
- **Hub.** `MoveToExternal(external)` (provider only) is relayed to the patient as `MovedToExternal(external)`. The
  provider's hook re-sends the current flag after every accepted `Join` once it was ever used, and re-sends `true` on
  every `PeerJoined("patient")`, so a patient who reopened the page gets the notice back.
- **Patient.** `true` shows "{profissional} vai continuar a consulta por outra ferramenta — aguarde o contato. Você pode
  deixar esta página aberta." in the call and in the waiting view; `false` clears it at once; it also clears when a new
  provider connection reaches connected without a new `true`.
- **Log only.** `room_moved_external` with the room id and the flag; no audit action, because the switch itself is already
  audited. The server also logs `room_video_paused` (room id and the `paused`/`automatic` flags) when a side reports a
  video pause (section 15). The client logs nothing.

## 18. Mute, sticky video and hint

- **Mute.** `AudioMixer.setGain(id, value)` (chapter 45) and `useLiveRecorder.setMicrophoneMuted(muted)` set the
  microphone source's gain to 0 or 1; the choice is kept in a ref and re-applied after every microphone add (start,
  resume, share again, method switch), so it survives a switch. The remote source is untouched: the patient's voice keeps
  being recorded. The call's mic button drives both the call track and this, but the recording is muted only when it is
  the room's recording (source `room`, or planned as `room`) and not while external; a dictation or an external-tool
  recording keeps the microphone. While muted and recording the recording card says "Seu microfone está mudo — a voz do
  paciente continua sendo gravada" and the "Você" meter reads zero. The room panel's own note reads "Microfone desligado:
  o paciente não ouve você pela sala."
- **Sticky call video.** The room column in Sessão ao vivo is `sticky` at the top on wide screens (below the red online
  banner when it shows) and in flow on narrow screens.
- **Hint.** Under "Iniciar gravação" with the room as the source: "Grava sua voz e o áudio do paciente pela sala."

## 19. Marking and the session panel (H2-3, F-42)

Details in chapter 49. In the room, "Marcar este momento" sits in the call control bar after "Só áudio" (`extraControls` of
`RoomStage` and `RoomCallPanel`), sharing one state, the count, the 10-second label field and the M shortcut with the
button in the recording card; it works only while the room's recording is in the `recording` state. The panel "Contexto da
sessão" (open follow-ups, plan objectives, link to the previous signed note, all read-only, links in a new tab) is the
first block of the side column of Sessão ao vivo, outside the sticky room column, with or without the room. Nothing is
shown to the patient: the instrument on the patient's screen was dropped.
