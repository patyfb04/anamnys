# Chapter 48: Own Room, Basic Call (F-38, F-39, F-40)

How an optional, self-hosted video room works: a 1:1 WebRTC call between the provider and the patient, signalled over our
own SignalR hub, relayed (when it has to be) only by our own coturn, with a pre-join check on both sides and recording
from the room through the existing live-session pipeline (new source `room`). Last checked against the code on
2026-11-23 (branch `feature/own-room`, not yet merged into `develop`, nothing committed). Design:
`design/specs/2026-11-21-own-room-call-design.md`. First of three Group H2 deliveries (H2-1); H2-2 (F-41, F-43) and H2-3
(F-42) are not built. Depends on chapter 45 (recording sources, mixer), chapter 44 (consent gate) and the appointment
confirmation and reminder e-mails.

What a future change has to respect: the room is OPTIONAL and off by default, and nothing else may depend on it
(section 1); media never passes through our application servers, only through coturn as encrypted relay (section 2); the
patient's SDP and ICE are never relayed before admission, and SDP, ICE, tokens and names are never stored or logged
(sections 6 and 9); a link is one per appointment and only its hash and a Data Protection copy are stored (section 3);
`OfferOwnRoom` is read and written with SQL and is deliberately **not** mapped on the `Provider` entity (section 10); the
secret and at least one `turns:` URL are required outside Development (section 11); audit values carry ids and codes,
never names or tokens (section 9).

---

## 1. Purpose and scope

F-38 (the room), F-39 (self-hosted STUN/TURN), F-40 (pre-join check) and the recording from the room. Decision D-06
(2026-11-03): the own room is OPTIONAL. The provider turns it on in Settings → Agenda ("Oferecer sala Anamnys nas
consultas online", default **off**); only then does an online appointment get a patient link in its e-mails. A provider
who keeps using Meet, Zoom or the phone loses nothing. Web only: provider on a desktop browser, patient on a mobile or
desktop browser.

Out of scope (section 13): fast rejoin to the same recording, full ICE restart, audio-only degradation by quality, Wake
Lock, the external-tool fallback (H2-2), instrumentation (F-42, H2-3), chat and screen share.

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
| `GET {token}` | `200 { state, opensAt, providerName }`; no patient data before verification; unknown or malformed token 410 |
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
| `Offer(sdp)`, `Answer(sdp)`, `IceCandidate(c)` | both | relayed to the other seat only after admission (`not_admitted`, `no_peer` otherwise) |
| `ReportRelay(bool)` | both | `true` sets `RelayUsed` (sticky) |

Server events: `PatientWaiting`, `Admitted`, `PeerJoined(role)`, `PeerLeft(role)`, `Recording(bool)`, `Replaced`,
`Ended("ended"|"revoked")`, `Offer`, `Answer`, `IceCandidate`. After an accepted `Join` the server sends the events that
describe the room's state at that moment. `PeerJoined` during a call means the other side has a new connection: close the
old `RTCPeerConnection` and negotiate again. Presence (the seats) is **in memory** (`RoomPresence`).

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
  Starting needs the room open and `appointmentId` (the room needs a linked appointment).
- **No speaker method beside the room (ruling M2).** The room's call opens the microphone with echo cancellation on; the
  speaker method needs it off on the same device, and a device still open keeps its processing. So while the room's call is
  open "Pelo viva-voz" is not offered (`effectiveMethod`, `switchTargets`), and the room offers no switch to it. The cost:
  a provider who wants the speaker method must leave the room's call first.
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
clients).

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
and `npm run lint` in both apps; the state machines are pure but the apps have no unit-test framework.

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
| Shared modules | `packages/shared/src/lib/ownRoom*.ts`, `src/api/ownRoom.ts`; copy under `ownRoom.*` in `locales/pt.json` |
| Patient app | `apps/patient/src/routes/sala.$token.tsx`, `src/components/room/` |
| Provider app | `apps/provider/src/components/live-session/room/`, `components/settings/RoomSettingsSection.tsx`, `lib/audioCapture.ts`, `hooks/useLiveRecorder.ts` |
| Tests | `anamnys-aspire.Tests/OwnRoom/`, `Data/OwnRoomMigrationTests.cs` |

Limits and known gaps (full list in `design/gaps/2026-10-03-patient-flows-gaps.md`, section "Sala própria"):

- Not in H2-1: fast rejoin to the same recording, full ICE restart, audio-only degradation by quality, Wake Lock, the
  external-tool fallback (H2-2), F-42 (H2-3), chat and screen share. Production TURN over TLS 443 is untestable locally.
- Cancelling the appointment or turning the setting off does not push anything to a connected patient.
- Mute does not mute the recording: the recorder opens its own microphone (choice pending).
- "Entrar na sala" shows only on the appointment's day.
- A camera turned off mid-call sends black frames; the other side does not show "sem vídeo".
- The speaker method is unavailable while the room's call is open (section 7): the provider must leave the call to use it.
- Phone testing needs HTTPS (section 12); the dev coturn refuses a relay-to-relay call over a LAN address (private peer
  ranges denied, loopback only allowed), so `ForceRelay` is tested with both browsers on this machine.
- Presence is in memory: more than one server would need a SignalR backplane.
- Not exercised in a browser or on real devices by the implementers; the migration is not applied to the dev database and
  the `turn-secret` must be set; the Confluence page is updated separately.
