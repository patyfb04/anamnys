# Own Room — Basic Call (H2-1: F-38, F-39, F-40)

**Date:** 2026-11-21
**Status:** Approved for implementation
**Scope:** First of three Group H2 deliveries. H2-1 = 1:1 WebRTC room (F-38), self-hosted STUN/TURN (F-39), pre-join
check (F-40), and recording from the room through the existing live-session pipeline. H2-2 = resilience and the
external-tool fallback (F-41, F-43). H2-3 = instrumented room (F-42).

The room is OPTIONAL for the provider (D-06, decided 2026-11-03): off by default; nothing else in the product depends on
it. Web only: provider on a desktop browser, patient on a mobile or desktop browser.

## 1. Decisions (agreed with the user, 2026-11-21)

| Topic | Decision |
|---|---|
| Split | H2-1 F-38+F-39+F-40 (+ recording from the room); H2-2 F-41+F-43; H2-3 F-42. |
| Patient entry | Opaque link token per appointment (hash stored; nothing identifying in the URL), sent in the existing confirmation and reminder e-mails and copyable by the provider. Birth-date check before entering (5 attempts, then blocked until the provider re-issues the link). Opens 15 min before `StartsAt` until `EndsAt + 30 min`; cancelled or completed appointments give "link expirado". Waiting room until the provider admits. |
| Recording | Provider-controlled "Gravar sessão" in the side panel, same G1 consent gate (signed term; otherwise assent/dictation options). Audio = provider microphone mixed with the patient's incoming call audio, in the provider's browser, new recording source `room`. Patient always sees "Gravando para transcrição" while recording. Pause/resume and G2 audio destruction unchanged. |
| STUN/TURN | Self-hosted coturn (Aspire container) for BOTH STUN and TURN; no public STUN. `use-auth-secret` (TURN REST API): the API issues HMAC credentials valid 4 h, only to room participants. Dev port 3478 UDP+TCP; TURN over TLS 443 for production is configuration + documentation only. |
| Provider surface | Inside the existing "Sessão ao vivo": new method "Sala Anamnys" next to the G2 methods (online appointments only). Calendar: "Entrar na sala" + "Copiar link do paciente". Settings → Agenda: "Oferecer sala Anamnys nas consultas online" (default off); only when on does the link go in e-mails. |
| Pre-join check | Both sides: camera preview, mic level, speaker test tone, connectivity test (relay candidate from our TURN), unsupported-browser notice, plain-language unblock instructions per browser (Chrome, Safari iOS, Android Chrome, Edge). Camera denied/failed but mic OK → enter audio-only with a notice (provider sees "paciente sem câmera"). No mic → cannot enter. |
| In-call | Minimal: mic, camera, leave/end. Provider admits and ends. Names shown to the other side (patient sees provider name; provider sees patient name + connection quality: direct/relay). No chat, no screen share. |

## 2. Data

Migration `design/migrations/2026-11-21-own-room.sql` (idempotent, mirrored in `anamnys-db-script.sql`, migration-test
chains after `2026-11-19-transcript-source.sql`):

- `RoomSessions` (existing, schema only, unused): add `ProviderId uuid NOT NULL` (FK Providers, composite FK with the
  appointment's provider like other provider-scoped tables — check the `RecordingConsents_Patient_fk` pattern),
  `EntryTokenHash bytea NULL UNIQUE`, `TokenIssuedAt timestamptz NULL`, `FailedBirthDateCount int NOT NULL DEFAULT 0`
  (check 0..5), `PatientJoinedAt timestamptz NULL`, `AdmittedAt timestamptz NULL`, `CreatedAt timestamptz NOT NULL
  DEFAULT now()`. Keep `StartedAt`, `EndedAt`, `RejoinCount`, `RelayUsed`. The table is empty, so it may be dropped and
  recreated (guard: only if it holds no rows; otherwise stop with an error).
- Provider setting `OfferOwnRoom boolean NOT NULL DEFAULT false` (on `Providers` or the existing provider settings table
  — follow where the calendar settings live).
- `AudioDestructionLogs_Sources_ck` (and any recording-source check) accepts `room`; `room` is a session-only source.
- Audit actions (check constraint `AuditEntries_subject_ck`): `room_link_issued`, `room_patient_joined`,
  `room_patient_admitted`, `room_ended`. Values: ids and codes only.

## 3. Server

- **Tokens** (`OwnRoom/RoomTokens.cs`): 32 random bytes, base64url in the link, SHA-256 hash stored (pattern of
  `RecordingConsent/ConsentTokens.cs`). Issuing a token replaces the previous one and resets `FailedBirthDateCount`.
- **Window rule** (`OwnRoom/RoomRules.cs`, pure): open when `StartsAt - 15 min <= now <= EndsAt + 30 min`, status not
  cancelled/completed, room not ended, provider `OfferOwnRoom` on, modality online. Outcomes: `NotYetOpen` (with opens-at),
  `Open`, `Expired`, `Blocked` (5 failed birth dates).
- **Public endpoints** (`/api/public/room`, existing public rate-limit policy, `no-store`):
  - `GET {token}` → `{ state, opensAt?, providerName }` (no patient data before verification).
  - `POST {token}/verify` `{ birthDate }` → sets an HttpOnly, SameSite=Strict, `__Host-` room cookie (data-protected
    payload: room id, appointment id, expiry = window end) and returns `{ roomId }`; mismatch increments the counter and
    answers 400 with remaining attempts; 5 → `Blocked`.
  - `GET {token}/ice` (room cookie) → `{ iceServers }` with TURN credentials.
- **Provider endpoints** (`/api/phi`, provider-scoped, 404 for foreign ids, 401 first, `no-store`):
  - `POST /api/phi/appointments/{id}/room/link` → issues/re-issues the token, returns `{ url }` (audit `room_link_issued`).
  - `GET /api/phi/appointments/{id}/room` → `{ roomId, state, patientWaiting, admittedAt, endedAt, iceServers }`.
  - `POST /api/phi/appointments/{id}/room/admit`, `POST .../room/end` (audits).
  - `GET/PUT /api/phi/providers/me/room-settings` → `{ offerOwnRoom }`.
- **E-mails**: when `OfferOwnRoom` is on and the appointment is online, the confirmation and reminder e-mails include
  "Entrar na sala" with the link (a token is issued at send time if none exists; re-sending re-issues).
- **TURN credentials** (`OwnRoom/TurnCredentials.cs`): username `"{unixExpiry}:{roomId}"`, credential
  `base64(HMAC-SHA1(secret, username))`, TTL 4 h; `iceServers` lists `stun:` and `turn:` (udp+tcp) URLs from config
  `OwnRoom:TurnUrls`; secret from `OwnRoom:TurnSecret` (AppHost secret parameter `turn-secret`, also passed to coturn as
  `static-auth-secret`). Outside Development the server refuses to start if the room is enabled without a secret and
  at least one `turns:` URL.
- **Signalling hub** `/hubs/room`: groups per room. Provider connects authenticated (provider realm) and must own the
  appointment; patient connects with the room cookie. Methods: `Join`, `Offer`, `Answer`, `IceCandidate`, `Leave`,
  `ReportRelay(bool)`; server events `PatientWaiting`, `Admitted`, `PeerJoined`, `PeerLeft`, `Ended`, plus relayed
  SDP/ICE. The patient's SDP/ICE is relayed only after admission. Nothing from SDP/ICE is stored or logged. Sets
  `PatientJoinedAt`, `StartedAt` (first admitted connection), `EndedAt`, `RelayUsed`, `RejoinCount`.
- **Recording source `room`**: add to `RecordingSources` (session mode only), the destruction-log check and the
  switch targets; same consent gate as `online_capture`.
- **coturn in the AppHost**: container `coturn/coturn` (pinned version), ports 3478 udp+tcp and a small relay port
  range, `--use-auth-secret --static-auth-secret=…`, `--no-cli`, `--fingerprint`, `--realm=anamnys`,
  `--no-multicast-peers`, deny private-range peers except the dev loopback needed for local tests (document it).
  Dev option `OwnRoom:ForceRelay` (default false) makes clients use `iceTransportPolicy: "relay"` for manual testing.

## 4. UI

- **Patient app** route `/sala/$token` (public): steps verify birth date → pre-join check → guidance (keep the tab open,
  use headphones) → waiting room ("Aguardando {profissional} admitir você"; if the recording consent is pending, a
  non-blocking link "Assinar termo agora" to the existing consent page) → call (remote video large, self-view small; mic,
  camera, leave; "Gravando para transcrição" badge while recording) → "Sessão encerrada". Mobile first.
- **Provider app**:
  - Settings → Agenda: toggle "Oferecer sala Anamnys nas consultas online" with an explanation (optional; media is
    peer-to-peer and never passes through our servers except as encrypted relay).
  - Calendar (online appointments, setting on): "Entrar na sala" (opens Sessão ao vivo with the room method) and
    "Copiar link do paciente".
  - Sessão ao vivo: method "Sala Anamnys"; pre-join check; split view (video left, existing panel right); waiting
    notice "{Paciente} está na sala de espera — Admitir"; mic, camera, connection indicator (direta / via TURN),
    "Encerrar sala". "Gravar sessão" with source `room` (mixing local mic + remote track via WebAudio); if the remote
    track ends while recording, keep recording the mic and show a notice. Switching to another G2 method keeps the
    call up.
- Shared pure modules (testable): pre-join state machine, room call state machine, browser support detection,
  permission-help text selection.
- Copy in `pt.json` under `ownRoom.*`.

## 5. Errors

Connection lost → "Conexão perdida — reconectando…" with a simple retry (full ICE restart is H2-2). Patient closes the
tab → provider sees "paciente saiu"; the link still works within the window (cookie or birth date again). TURN
unreachable → the connectivity test warns; the call still tries direct. Logs: ids and codes only — never names or tokens.

## 6. Testing

- Server: tokens (hash only, re-issue invalidates, window, cancelled/completed, setting off, 5-attempt block); public
  endpoints (no patient data before verify, cookie scoped to one room); provider endpoints (scoping, 401, 404);
  TURN credentials (HMAC, expiry); hub (foreign provider rejected, patient without cookie rejected, patient SDP not
  relayed before admission, third connection rejected); audits; recording source `room` (consent gate, destruction
  log); e-mail link only when the setting is on; migration and chains.
- Front: pure state machines and browser/permission helpers (unit tests where the app has them), build and lint.
- Manual: provider on desktop, patient in another browser or a phone on the same network; `OwnRoom:ForceRelay` to
  exercise TURN.

## 7. Out of scope / gaps

H2-2: fast rejoin to the same recording, full ICE restart, audio-only degradation by quality, Wake Lock, external-tool
fallback. H2-3: everything in F-42. Not in H2: chat, screen share. Production TURN over TLS 443 is documented, not
testable locally.

## 8. Documentation

Chapter `documentation/48-own-room-call.md`; chapter 45 (recording sources) cross-reference; index; status (F-38, F-39,
F-40; H2 section); gaps; Confluence.
