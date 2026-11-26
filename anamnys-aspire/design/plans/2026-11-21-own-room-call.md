# Own Room — Basic Call (H2-1: F-38, F-39, F-40) — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A 1:1 WebRTC room per online appointment (patient joins by link, no account), self-hosted coturn for STUN/TURN, a pre-join check on both sides, and recording from the room through the existing live-session pipeline.

**Architecture:** `OwnRoom/*` server module (tokens, window rule, TURN credentials, public + provider endpoints, SignalR hub `/hubs/room` for signalling only); coturn container in the AppHost; new recording source `room`; patient route `/sala/$token`; provider "Sala Anamnys" method inside Sessão ao vivo, calendar actions and a settings toggle.

**Tech Stack:** .NET 10, EF Core + Npgsql, SignalR, Aspire 13 containers, React 19 + TanStack Router/Query, WebRTC + WebAudio, i18next.

**Spec:** `design/specs/2026-11-21-own-room-call-design.md` (binding).

## Global Constraints

- Branch `feature/own-room`. **Never commit, stage, stash or switch branches.**
- Tests: `timeout 1500 dotnet run --project anamnys-aspire.Tests/anamnys-aspire.Tests.csproj -- -class "*X*"` from `anamnys-aspire/` (never `dotnet test`). One test process at a time; output to a file in the scratchpad `C:/Users/patri/AppData/Local/Temp/claude/cddb4cc4d594bfe5/13806727-9a85-492d-af33-bc5a7050064b/scratchpad/` and grep it. Fixture classes only when no AppHost/Server/aspire/Tests/dcp process runs (Docker must be up); otherwise build with `--artifacts-path "$TEMP/anamnys-artifacts"` and report not run. Never start/stop Aspire. Do not apply migrations to the dev DB. Scratch databases for new-schema tests.
- Change files only with Edit/Write (no shell commands that write, move or delete files; never perl/sed/heredoc on files; keep UTF-8 accents).
- No PHI in URLs, logs or tokens; the link token is opaque and stored only as a SHA-256 hash; SDP/ICE never stored or logged.
- Audit values: ids and codes only.
- Provider scoping; 404 for foreign ids; 401 first; `no-store`. A wrong-realm credential gives 401, never 403.
- Media never passes through our servers except as encrypted TURN relay; no public STUN.
- The room is optional: setting `OfferOwnRoom` default false; everything works with it off.
- Copy in `pt.json` (`ownRoom.*`); `npm run build` / `npm run lint` pass in the provider and patient apps.
- Code style per `anamnys-aspire/CLAUDE.md` (primary constructors, file-scoped namespaces, CancellationToken, test naming `<Method>_<Conditions>_<Outcome>` with Arrange/Act/Assert comments).

---

### Task 1: Server — data, tokens, endpoints, TURN, e-mails, coturn

**Files:** `design/migrations/2026-11-21-own-room.sql` (spec §2) + `anamnys-db-script.sql` + migration-test chains (append after `2026-11-19-transcript-source.sql` in every `*MigrationTests.cs` chain that already lists it); entity `Data/Entities/RoomSession.cs` + DbContext mapping; `OwnRoom/RoomTokens.cs`, `RoomRules.cs`, `TurnCredentials.cs`, `OwnRoomOptions.cs`, `PublicRoomEndpoints.cs`, `RoomEndpoints.cs` (provider + settings), `RoomContracts.cs`; e-mail link in `Notifications/AppointmentEmails.cs` (confirmation + reminder) when the setting is on; `Program.cs` wiring and the outside-Development startup guard; AppHost coturn container + `turn-secret` secret parameter + env to the server (`OwnRoom__TurnSecret`, `OwnRoom__TurnUrls__0..`); CLAUDE.md first-time setup list gains `turn-secret`; `.http`; tests `anamnys-aspire.Tests/OwnRoom/RoomTokensTests.cs`, `RoomRulesTests.cs`, `TurnCredentialsTests.cs`, `RoomEndpointsTests.cs`, `PublicRoomEndpointsTests.cs`, `Data/OwnRoomMigrationTests.cs`.

**Interfaces (produced):** spec §3 endpoints exactly; room cookie name `__Host-anamnys-room`; `RoomRules.Evaluate(...)` outcomes `NotYetOpen|Open|Expired|Blocked`; `TurnCredentials.Issue(roomId, now)` → `IceServer[]`; settings `GET/PUT /api/phi/providers/me/room-settings`.

- [ ] Spec §2, §3 (all but the hub and the recording source), tests first.

### Task 2: Server — signalling hub and recording source `room`

**Files:** `OwnRoom/RoomHub.cs` (+ registration at `/hubs/room` in `Program.cs`), cookie-based patient auth for the hub (scheme or hub filter reading the data-protected room cookie from Task 1); `LiveSession` `RecordingSources` + destruction-log mapping for `room`; migration check updated in Task 1's SQL if not already; tests `anamnys-aspire.Tests/OwnRoom/RoomHubTests.cs`, recording-source test in the existing live-session test area.

**Interfaces:** consumes Task 1's cookie, entity and rules; produces hub methods/events from spec §3.

- [ ] Spec §3 hub + recording source bullets; tests first.

### Task 3: Patient app — `/sala/$token`

**Files:** `packages/shared` API client `ownRoom.ts` + pure modules (pre-join state machine, call state machine, browser support / permission-help selection, WebRTC peer helper shared by both apps); `apps/patient/src/routes/sala.$token.tsx` and components; `pt.json` (`ownRoom.*`); `routeTree.gen.ts` regenerated.

- [ ] Spec §4 patient bullets, §5. Build and lint.

### Task 4: Provider app — settings, calendar, Sessão ao vivo method

**Files:** settings toggle (Agenda tab); calendar actions; `live-session.tsx` + `lib/audioCapture.ts` (method "Sala Anamnys", source `room`, WebAudio mix of mic + remote track, remote-track-ended notice); room video panel component; `pt.json`.

- [ ] Spec §4 provider bullets, §5. Build and lint.

### Task 5: Documentation

**Files:** `documentation/48-own-room-call.md`, chapter 45 cross-reference, `00-index.md`, `design/status/2026-10-15-implementation-status.md` (H2 section: F-38/F-39/F-40; verification line), `design/gaps/2026-10-03-patient-flows-gaps.md` (spec §7).

- [ ] Spec §8 (Confluence by the controller).
