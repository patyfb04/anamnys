# Own Room — Resilience and External-Tool Fallback (H2-2: F-41, F-43) — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The own room survives a locked phone screen (rejoin in under 10 s with the same recording), transient network changes (ICE restart) and poor connections (audio-only), and offers a first-class switch to an external tool without losing anything captured; plus the H2-1 UI tweaks (hint, sticky video, mute that also mutes the recording).

**Architecture:** Two new pure modules in `packages/shared/src/lib` (`ownRoomRecovery.ts`, `ownRoomQuality.ts`) plus a remembered-devices helper, unit-tested with Vitest (new dev dependency in `packages/shared` only). Small hub additions (`Offer(sdp, restart)`, `SetVideoPaused`, `MoveToExternal`) and a `returning` flag on the public room view; no migration. The provider and patient hooks wire the modules; the recorder gains a microphone gain control.

**Tech Stack:** .NET 10, SignalR, React 19, WebRTC (`restartIce`, `replaceTrack`, `getStats`), WebAudio, Screen Wake Lock API, Vitest.

**Spec:** `design/specs/2026-11-26-own-room-resilience-design.md` (binding). Background: `design/specs/2026-11-21-own-room-call-design.md`, chapter 48.

## Global Constraints

- Branch `feature/own-room-resilience` from `develop` (created by the controller before Task 1). **Subagents never commit, stage, stash or switch branches;** nothing is committed before the user has seen the changes.
- Tests: `timeout 1500 dotnet run --project anamnys-aspire.Tests/anamnys-aspire.Tests.csproj -- -class "*X*"` from `anamnys-aspire/` (never `dotnet test`). One test process at a time; output to a file in the scratchpad `C:/Users/patri/AppData/Local/Temp/claude/cddb4cc4d594bfe5/5c14b98d-81b1-4ae5-b440-b22a589e8105/scratchpad/` and grep it. Fixture classes only when no AppHost/Server/aspire/Tests/dcp process runs (Docker must be up); otherwise build with `--artifacts-path "$TEMP/anamnys-artifacts"` and report not run. Never start/stop Aspire.
- Front unit tests: `npx vitest run` in `packages/shared` (`*.test.ts` next to the `.ts` file).
- Change files only with Edit/Write (no shell commands that write, move or delete files; keep UTF-8 accents).
- Never log or store SDP, ICE candidates, stats values, names or tokens; log events carry ids and codes only.
- Hub relays between the two seats only when paired (after admission); a third connection or an unadmitted patient gets nothing.
- No migration in H2-2 (spec §6): the F-43 switch is audited by the existing `recording_source_switched`.
- Copy in `pt.json` under `ownRoom.*`; `npm run build` and `npm run lint` pass in `apps/provider`, `apps/patient` and `packages/shared`.
- Code style per `anamnys-aspire/CLAUDE.md` (primary constructors, file-scoped namespaces, CancellationToken, test naming `<Method>_<Conditions>_<Outcome>` with Arrange/Act/Assert comments).

## File map

| File | Responsibility | Task |
|---|---|---|
| `anamnys-aspire.Server/OwnRoom/RoomContracts.cs` | `PublicRoomView.Returning` | 1 |
| `anamnys-aspire.Server/OwnRoom/PublicRoomEndpoints.cs` / `RoomService.cs` | compute `returning` | 1 |
| `anamnys-aspire.Server/OwnRoom/RoomHub.cs`, `RoomSignals.cs` | `Offer(sdp, restart)`, `SetVideoPaused`, `MoveToExternal`, events | 1 |
| `anamnys-aspire.Tests/OwnRoom/PublicRoomEndpointsTests.cs`, `RoomHubTests.cs` | server tests | 1 |
| `packages/shared/package.json`, `vitest.config.ts` | Vitest | 2 |
| `packages/shared/src/lib/ownRoomRecovery.ts` (+ test) | ICE restart policy | 2 |
| `packages/shared/src/lib/ownRoomQuality.ts` (+ test) | audio-only policy + stats sampling | 2 |
| `packages/shared/src/lib/ownRoomDevices.ts` (+ test) | remembered devices | 2 |
| `packages/shared/src/lib/wakeLock.ts` | wake lock moved from provider `audioCapture.ts` | 2 |
| `packages/shared/src/lib/ownRoomHub.ts`, `ownRoomPeer.ts`, `api/ownRoom.ts` | client contract, `restartIce`, `setVideoSending` | 3 |
| `apps/patient/src/routes/sala.$token.tsx`, `components/room/*` | rejoin step, restarts as answerer, quality, wake lock, notices | 4 |
| `apps/provider/src/components/live-session/room/*`, `lib/signalr.ts` | restarts as offerer, quality, Só áudio, F-43, sticky, hint | 5 |
| `apps/provider/src/lib/audioCapture.ts`, `hooks/useLiveRecorder.ts` | mixer `setGain`, `setMicrophoneMuted` | 5 |
| `documentation/48-own-room-call.md`, `45-…`, status, gaps, Confluence | docs | 6 |

---

### Task 1: Server — `returning`, restart flag, video-paused and external notices

**Files:** Modify `OwnRoom/RoomContracts.cs`, `OwnRoom/PublicRoomEndpoints.cs` (and `RoomService.cs` where the public view is built), `OwnRoom/RoomHub.cs`, `OwnRoom/RoomSignals.cs` (event names in `RoomEvents`), `anamnys-aspire.Server.http` (note the new view field). Tests in `anamnys-aspire.Tests/OwnRoom/PublicRoomEndpointsTests.cs`, `RoomHubTests.cs` (use the existing `RoomHubHost`/`RoomScene` helpers).

**Interfaces (produced):**
- `PublicRoomView.Returning` — `bool?`, `[JsonIgnore(WhenWritingNull)]`, JSON `returning`; `true` only with this link's valid cookie, `AdmittedAt` set and room not ended; otherwise absent.
- Hub `Offer(string sdp, bool restart = false)` → relays event `Offer` with args `(sdp, restart)`; same statuses as today.
- Hub `SetVideoPaused(bool paused, bool automatic)` → either role; `ok | not_joined | not_admitted`; relays event `VideoPaused(paused, automatic)` to the other seat only.
- Hub `MoveToExternal()` → provider only (`forbidden` for the patient), `ok | not_joined | not_admitted`; relays event `MovedToExternal()` to the patient. Server logs `room_moved_external` with the room id only.

- [ ] **Step 1: Failing tests** — `GetRoom_CookieAndAdmitted_ReturnsReturningTrue`; `GetRoom_CookieNotAdmitted_OmitsReturning`; `GetRoom_RoomEnded_OmitsReturning`; `GetRoom_NoCookie_OmitsReturning`; `Offer_RestartTrue_RelaysRestartFlag`; `Offer_OneArgument_RelaysRestartFalse`; `SetVideoPaused_Paired_RelaysToOtherSeat`; `SetVideoPaused_PatientNotAdmitted_ReturnsNotAdmitted`; `MoveToExternal_Provider_RelaysToPatient`; `MoveToExternal_Patient_ReturnsForbidden`.
- [ ] **Step 2: Run** `-class "*PublicRoomEndpointsTests*"` and `-class "*RoomHubTests*"`; expect the new tests to fail (compile or assertion).
- [ ] **Step 3: Implement** the view flag (reuse the room lookup already done for `roomId`), the hub methods via the existing `RelayAsync` / pair checks (`here.Room.Pair`), new `RoomEvents.VideoPaused` = `"VideoPaused"`, `RoomEvents.MovedToExternal` = `"MovedToExternal"`.
- [ ] **Step 4: Run** both classes again, all pass; then the whole `*OwnRoom*` set.

### Task 2: Shared — Vitest, recovery policy, quality policy, devices, wake lock

**Files:** Modify `packages/shared/package.json` (devDependency `vitest` at the latest version compatible with the repo's Vite 8; script `"test": "vitest run"`); create `packages/shared/vitest.config.ts` (environment `node`, include `src/**/*.test.ts`); create `src/lib/ownRoomRecovery.ts` + `.test.ts`, `src/lib/ownRoomQuality.ts` + `.test.ts`, `src/lib/ownRoomDevices.ts` + `.test.ts`, `src/lib/wakeLock.ts`. Run `npm audit` after installing; report anything new.

**Interfaces (produced):**

```ts
// ownRoomRecovery.ts — pure; the hook owns the timers and calls tick(now) every second.
export type RecoveryAction = { type: "none" } | { type: "restart_ice" } | { type: "new_peer" } | { type: "give_up" };
export interface RecoveryState { attempts: number; disconnectedSince: number | null; restartStartedAt: number | null; nextAt: number | null; phase: "ok" | "restarting" | "new_peer" | "gave_up"; }
export type RecoveryEvent =
  | { type: "connection"; state: RTCPeerConnectionState; now: number }
  | { type: "online"; now: number }
  | { type: "tick"; now: number };
export const RESTART_DISCONNECTED_MS = 3000;
export const RESTART_WAITS_MS = [0, 2000, 5000];
export const RESTART_TIMEOUT_MS = 10000;
export function initialRecovery(): RecoveryState;
export function recover(state: RecoveryState, event: RecoveryEvent): { state: RecoveryState; action: RecoveryAction };
```

Rules (spec §3): `connected` resets to `initialRecovery()`; `disconnected` for ≥ 3 s, `failed`, or `online` while not connected → schedule a restart at `now + RESTART_WAITS_MS[attempts]`; a restart not `connected` within 10 s counts as failed; after 3 failed restarts → `new_peer` once; if that is not connected within 10 s → `give_up`. Exactly one action per due time.

```ts
// ownRoomQuality.ts — pure policy plus a stats reader.
export interface QualitySample { at: number; lossFraction: number | null; rttMs: number | null; availableKbps: number | null; bandwidthLimited: boolean; framesStalled: boolean; }
export interface QualityState { poorSince: number | null; goodSince: number | null; autoPaused: boolean; manual: boolean; cameraOff: boolean; }
export type QualityAction = "none" | "pause_video" | "resume_video";
export const POOR_FOR_MS = 8000;
export const GOOD_FOR_MS = 20000;
export function isPoor(s: QualitySample): boolean; // loss > 0.10 || rtt > 600 || kbps < 150 || (bandwidthLimited && framesStalled)
export function initialQuality(): QualityState;
export function assess(state: QualityState, sample: QualitySample): { state: QualityState; action: QualityAction };
export function setManualAudioOnly(state: QualityState, on: boolean): { state: QualityState; action: QualityAction };
export function setCameraOff(state: QualityState, off: boolean): QualityState;
export function sampleFrom(reports: Iterable<StatsLike>, previousFramesSent: number | null, at: number): { sample: QualitySample; framesSent: number | null };
```

`assess` never resumes while `manual` or `cameraOff`; `pause_video` only once per poor period; `setManualAudioOnly(false)` resumes only when not auto-paused and the camera is on. `StatsLike` comes from `ownRoomPeer.ts`.

```ts
// ownRoomDevices.ts
export interface RememberedDevices { audioInputId: string | null; videoInputId: string | null; audioOnly: boolean; }
export function devicesKey(roomId: string): string; // "anamnys.room.<roomId>.devices"
export function readDevices(storage: Pick<Storage, "getItem">, roomId: string): RememberedDevices | null; // null on missing or malformed
export function writeDevices(storage: Pick<Storage, "setItem">, roomId: string, d: RememberedDevices): void;
export function clearDevices(storage: Pick<Storage, "removeItem">, roomId: string): void;
```

```ts
// wakeLock.ts — moved verbatim from apps/provider/src/lib/audioCapture.ts createWakeLock (re-export it there so the recorder is untouched).
export function createWakeLock(): { acquire(): Promise<void>; release(): Promise<void> };
```

- [ ] **Step 1:** add Vitest and the config; `npx vitest run` passes with no tests (`--passWithNoTests`).
- [ ] **Step 2: Failing tests** for recovery (disconnected 2.9 s → none; 3 s → restart_ice; failed → immediate restart; waits 0/2/5 s; timeout counts as failed; 4th → new_peer; new_peer timeout → give_up; connected resets; online while connected → none), quality (each threshold; 8 s hysteresis; 20 s recovery; manual blocks resume; camera off blocks resume; `sampleFrom` on fixture reports incl. missing fields → nulls), devices (round trip, malformed JSON → null).
- [ ] **Step 3:** run, see them fail; **Step 4:** implement; **Step 5:** run, all pass; `npm run build` and `npm run lint` in `packages/shared` (and `apps/provider` for the wake-lock re-export).

### Task 3: Shared — client hub contract and peer helpers

**Files:** Modify `packages/shared/src/lib/ownRoomHub.ts`, `packages/shared/src/lib/ownRoomPeer.ts`, `packages/shared/src/api/ownRoom.ts`.

**Interfaces (produced):**
- `RoomHubHandlers.onOffer?: (sdp: string, restart: boolean) => void` (missing second arg → `false`); `onVideoPaused?: (paused: boolean, automatic: boolean) => void`; `onMovedToExternal?: () => void`. `ROOM_EVENTS.videoPaused = "VideoPaused"`, `ROOM_EVENTS.movedToExternal = "MovedToExternal"`.
- `RoomHubClient.offer(sdp: string, restart?: boolean)`; `setVideoPaused(paused: boolean, automatic: boolean): Promise<RoomAck<"ok" | "not_joined" | "not_admitted">>`; `moveToExternal(): Promise<RoomAck<"ok" | "not_joined" | "not_admitted" | "forbidden">>`.
- `RoomPeer.restartIce(): Promise<void>` (offerer: `pc.restartIce()`, `createOffer({ iceRestart: true })`, `onLocalDescription("offer", sdp)` — the caller sends it with `restart = true`); `RoomPeer.acceptOffer` becomes safe to call again on the same connection (serialised through an internal promise chain); `RoomPeer.setVideoSending(on: boolean): Promise<void>` (`replaceTrack(null)` / the original video track on the video sender; no-op without one); `RoomPeer.stats(): Promise<StatsLike[]>`.
- `PublicRoomView.returning?: boolean` in `api/ownRoom.ts`.
- Update the comments that say "an ICE restart is H2-2" / "a second Offer always means a new peer".

- [ ] Implement; `npm run build` + `npm run lint` in `packages/shared`, `apps/patient`, `apps/provider` (the apps still compile with the optional new arguments).

### Task 4: Patient app — rejoin, answerer restarts, audio-only, wake lock, notices

**Files:** Modify `apps/patient/src/routes/sala.$token.tsx` (new step `rejoin`), `components/room/PrejoinCheck.tsx` (write remembered devices on continue), `components/room/useRoomCall.ts` (offers with `restart`, quality loop, `SetVideoPaused`, `MovedToExternal`, wake lock), `components/room/RoomCall.tsx` (Só áudio toggle, notices, "Verificar câmera e microfone" in the reconnecting overlay), `components/room/GuidanceStep.tsx` (new line), `packages/shared/src/lib/i18n/locales/pt.json`.

Behaviour (spec §2, §3, §4, §5):
- View with `roomId` and `returning: true` → step `rejoin`: "Voltando para a consulta…", `getUserMedia` with `readDevices` ids (`{ deviceId: { exact } }`, falling back to no constraint when an id is gone), audio-only when remembered; success → step `room`; failure → step `check`. Link "Verificar câmera e microfone" → step `check`.
- On `ended` or `revoked`: `clearDevices`.
- `onOffer(sdp, true)` with a live peer → `acceptOffer` on the same peer; otherwise the current new-peer path.
- Quality loop every 2 s while `in_call` with a video sender: `sampleFrom(await peer.stats(), …)` → `assess` → `setVideoSending` + `setVideoPaused(paused, true)`. Toggle "Só áudio" → `setManualAudioOnly` + `setVideoPaused(on, false)`. Camera button → `setCameraOff`.
- `onVideoPaused` → remote tile notice (`ownRoom.call.remoteVideoPausedAuto` / `remoteAudioOnly`); `onMovedToExternal` → banner `ownRoom.call.movedExternal`; cleared on the next `peer_joined` with media connected.
- Wake lock: acquire when the phase is `waiting`, `admitted`, `in_call` or `reconnecting`; re-acquire on `visibilitychange` to visible; release otherwise and on unmount.
- Copy (pt.json, `ownRoom.*`): `rejoin.title` "Voltando para a consulta…", `rejoin.check` "Verificar câmera e microfone", `call.audioOnly` "Só áudio", `call.videoPausedAuto` "Conexão fraca — vídeo pausado para manter o áudio", `call.remoteVideoPausedAuto` "Vídeo de {{name}} pausado pela conexão", `call.remoteAudioOnly` "{{name}} está só com áudio", `call.movedExternal` "{{provider}} vai continuar a consulta por outra ferramenta — aguarde o contato. Você pode deixar esta página aberta.", `guidance.reopen` "Se a tela bloquear ou a página fechar, abra o link de novo — você volta direto para a consulta."

- [ ] Implement; `npm run build` + `npm run lint` in `apps/patient`.

### Task 5: Provider app — offerer restarts, audio-only, F-43, mute, sticky video, hint

**Files:** Modify `apps/provider/src/lib/signalr.ts` (new handlers/methods), `components/live-session/room/useProviderRoom.ts`, `RoomCallPanel.tsx`, `RoomStage.tsx`, `apps/provider/src/routes/_app/live-session.tsx` (sticky stage, hint, F-43 wiring to `switchMethod`), `apps/provider/src/lib/audioCapture.ts` (mixer `setGain(id: string, value: number): void`), `apps/provider/src/hooks/useLiveRecorder.ts` (`setMicrophoneMuted(muted: boolean): void`, applied also to a microphone source added later), `pt.json`.

Behaviour (spec §3, §4, §6, §7):
- `useProviderRoom`: feed `onConnectionState`, `window` `online` and a 1 s tick into `recover`; `restart_ice` → `peer.restartIce()` and send with `offer(sdp, true)`; `new_peer` → the existing `offer()` (fresh peer, `restart = false`); `give_up` → `dispatch({ type: "media_state", state: "failed" })` and leave the existing retry UI. The 20 s negotiation timeout stays for the first negotiation only. Log events `room_ice_restart` / `room_new_peer` with the room id (no other data) through the existing client logging, if any; otherwise none.
- Quality loop and "Só áudio" exactly as the patient side (shared modules), with `onVideoPaused` showing `ownRoom.provider.remoteVideoPausedAuto` / `remoteAudioOnly` for the patient's name.
- F-43: button `ownRoom.provider.external.open` "Com dificuldade? Continue na sua ferramenta de sempre", always visible in the panel during the call; dialog with "Capturar a aba da chamada" (`online_capture`, only when `captureSupport` allows) and "Pelo viva-voz" (`speaker`) and the line "Abra sua ferramenta e chame o paciente."; confirm → if recording `switchMethod(target)`, else select the method; then `hub.client.moveToExternal()`; panel state "Sessão continuando em ferramenta externa" with "Voltar para a sala" (→ `switchMethod("room")` when recording, else select `room`). The room is neither left nor ended.
- Mute: the mic button sets `track.enabled` on the call track and calls `setMicrophoneMuted`; while muted and recording, the recording area shows `ownRoom.provider.mutedRecording` "Seu microfone está mudo — a voz do paciente continua sendo gravada".
- Hint under "Iniciar gravação" in room mode: `ownRoom.provider.recordHint` "Grava sua voz e o áudio do paciente pela sala."
- Sticky: the room stage container gets `lg:sticky lg:top-0 lg:z-10` (or the top offset of the page header) inside the live-session scroll container; in flow below `lg`.

- [ ] Implement; `npm run build` + `npm run lint` in `apps/provider`.
- [ ] Manual check list for the user (not run by subagents): spec §9 manual items.

### Task 6: Documentation

**Files:** `documentation/48-own-room-call.md` (sections: fast rejoin, ICE restart, audio-only, wake lock, external fallback, mute; remove "H2-2 not built" lines), `documentation/45-transient-audio-online-capture.md` (mixer `setGain`, microphone mute), the documentation index, `design/status/2026-10-15-implementation-status.md` (F-41, F-43 rows, H2 line, chapter 17 line, dated entry with test counts), `design/gaps/2026-10-03-patient-flows-gaps.md` (remove the H2-2 and mute entries, keep the HTTPS phone gap), `anamnys-aspire/CLAUDE.md` only if a command changed (Vitest: add `npx vitest run` in `packages/shared` to the Frontend commands). Confluence "Plano de Implementação" (page 425986) is updated by the controller after the user's review: SITUAÇÃO notes on F-41/F-43 and "PRÓXIMO" → H2-3.

- [ ] Update the files; no spec drift (where the build differs from the spec, change the spec too and say so).
