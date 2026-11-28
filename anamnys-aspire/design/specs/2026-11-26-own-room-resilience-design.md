# Own Room — Resilience and External-Tool Fallback (H2-2: F-41, F-43)

**Date:** 2026-11-26
**Status:** Approved for implementation (user, 2026-11-26)
**Scope:** Second of three Group H2 deliveries. Builds on H2-1 (`2026-11-21-own-room-call-design.md`, chapter 48).
H2-2 = session resilience and fast rejoin (F-41), the external-tool fallback (F-43), and the UI tweaks left from the
user's H2-1 test. H2-3 = instrumented room (F-42).

F-41 "pronto quando": locking the patient's phone screen and reopening the link resumes the session in under 10 seconds,
with the recording session intact. F-43 "pronto quando": switching from the own room to an external tool mid-session
keeps everything already captured.

## 1. Decisions (agreed with the user, 2026-11-26)

| Topic | Decision |
|---|---|
| Scope | F-41 + F-43 + the pending H2-1 UI tweaks (hint under "Iniciar gravação" in room mode, sticky call video, mute). |
| Mute | The call's mic button also mutes the provider's microphone in the recording. The patient's audio keeps being recorded. "Pausar gravação" stays the recording's own control. |
| F-43 room | The room stays open when the provider moves to an external tool; the patient is told to wait for contact. The provider can leave the room or come back to it if the external tool fails too. |
| Audio-only | Automatic (each side watches its own outgoing video) and a manual "Só áudio" toggle. Automatic degradation recovers by itself after a stable period; a manual "Só áudio" never recovers by itself. |
| Fast rejoin | With a valid room cookie and a patient already admitted, the patient page skips the pre-join check and the guidance and joins at once with the remembered devices. |

## 2. Fast rejoin (F-41)

- **Server.** `GET /api/public/room/{token}` with this link's room cookie adds `returning: true` when the room has
  `AdmittedAt` set and is not ended (absent otherwise, like `roomId`). Without a cookie nothing changes (no patient data
  before verification). The hub already re-admits a returning patient (`TakeSeatAsync` with `AdmittedAt`), so nothing
  else changes on the server for the rejoin itself.
- **Patient page** (`routes/sala.$token.tsx`). New step `rejoin`: "Voltando para a consulta…". It asks for camera and
  microphone with the device ids remembered for this room and joins the room directly (no check, no guidance). If
  `getUserMedia` fails (permission revoked, device gone), it falls back to the full pre-join check. A link "Verificar
  câmera e microfone" is shown during the rejoin and in the call screen's reconnecting overlay.
- **Remembered devices.** After a successful pre-join check the page stores `{ audioInputId, videoInputId,
  audioOnly }` in `localStorage` under `anamnys.room.<roomId>.devices` (device ids are opaque browser ids, not patient
  data). Cleared when the room ends or the link is revoked. Pure helper for read/validate/write.
- **Provider side.** Nothing new: on `PeerJoined("patient")` it makes a new offer (existing rule) and the recorder
  re-mixes the new remote audio track into the same recording (`syncRoomRemote`); no new consent, no provider action.
  The provider's "paciente saiu" notice clears on the rejoin as today.
- **Target.** Under 10 s from reopening the link to media flowing, on a normal connection. Measured manually (see §8).

## 3. ICE restart (F-41)

- **Policy (pure module `packages/shared/src/lib/ownRoomRecovery.ts`).** Input events: peer connection state
  changes, a `disconnected` timer, the browser `online` event, the outcome of each restart. Output actions:
  `restart_ice`, `new_peer`, `give_up`. Rules: `disconnected` for 3 s, `failed`, or `online` while not `connected` →
  `restart_ice`; up to 3 restarts, waits 0 s / 2 s / 5 s; a restart that does not reach `connected` within 10 s counts
  as failed; after the third failed restart → `new_peer` (a fresh RTCPeerConnection and offer); if that one fails too
  → `give_up` (the existing "Conexão perdida — Tentar de novo"). A `connected` state resets the counters.
- **Provider (offerer).** `RoomPeer` gains `restartIce()` = `pc.restartIce()` + a new offer on the same connection.
  The hub's `Offer` gains a second argument: `Offer(string sdp, bool restart)`; the relayed event carries it.
- **Patient (answerer).** `restart = true` and a live peer → apply the offer on the existing connection (renegotiation;
  never two `acceptOffer` calls at once — a restart offer arriving while one is being applied waits for it).
  `restart = false` → a new connection as today. A restart offer with no live peer is treated as a new connection.
- **State machine.** `ownRoomCall` keeps phase `reconnecting` during restarts (media `lost` while the peer is present);
  no new phase. The provider side reports `media_state` as today.
- **Hub compatibility.** `restart` is a required argument (SignalR binds hub arguments by count and cannot fill a
  missing optional one), so the client always sends it (`false` for a first offer); the server and both apps ship
  together.

## 4. Audio-only degradation (F-41)

- **Quality (pure module `packages/shared/src/lib/ownRoomQuality.ts`).** Input: periodic samples (every 2 s) from
  `getStats` on the outgoing video (`outbound-rtp` kind video: `qualityLimitationReason`, frames sent;
  `remote-inbound-rtp`: `fractionLost`, `roundTripTime`; `candidate-pair`: `availableOutgoingBitrate`). A sample is
  "poor" when loss > 10 %, or RTT > 600 ms, or available bitrate < 150 kbps, or the limitation reason is `bandwidth`
  with frames sent stalled. Poor for 8 s → `pause_video`; after an automatic pause, good for 20 s → `resume_video`.
  Thresholds are constants in the module and covered by unit tests. While the video is not being sent (automatic pause,
  manual "Só áudio", camera off) the sample reads loss and RTT from the audio stream and ignores the frozen video
  stats and the bitrate estimate (audio-only traffic cannot lift the estimate back above 150 kbps), so a paused video is
  not judged "stalled" or "low bandwidth" forever and can resume.
- **Effect.** Pause = `sender.replaceTrack(null)` on the video sender (no renegotiation; the local preview stays on).
  Resume = `replaceTrack(cameraTrack)`. The camera button and "Só áudio" stay independent: the camera off or a manual
  "Só áudio" means no automatic resume.
- **Manual "Só áudio".** A toggle on both sides next to mic and camera; it pauses video the same way and blocks the
  automatic resume until turned off.
- **Telling the other side.** New hub method `SetVideoPaused(bool paused, bool automatic)` (either role, only when
  paired, otherwise `not_admitted`), relayed as `VideoPaused(paused, automatic)`. The sender shows "Conexão fraca — vídeo pausado para manter o
  áudio" (automatic) or nothing extra (manual); the receiver shows "Vídeo de {name} pausado pela conexão" (automatic)
  or "{name} está só com áudio" (manual). The receiver's remote video shows the name tile while paused. Not stored.
- **Audio itself is never paused** by this logic.

## 5. Wake Lock and guidance (F-41)

- Patient page requests the Screen Wake Lock in the waiting room and during the call; re-requests on
  `visibilitychange` back to visible; releases on leave/end. Unsupported or refused: silently nothing. Shared helper
  (the provider recorder's existing wake-lock code moves to `packages/shared` if it fits; otherwise a small new
  helper).
- Guidance step: add "Se a tela bloquear ou a página fechar, abra o link de novo — você volta direto para a consulta."

## 6. External-tool fallback (F-43)

- **Provider UI.** In the room call panel, always visible during the call (not inside a menu): "Com dificuldade?
  Continue na sua ferramenta de sempre". It opens a small choice: "Capturar a aba da chamada" (`online_capture`) or
  "Pelo viva-voz" (`speaker`), with one line on what to do ("abra sua ferramenta e chame o paciente"). Confirming:
  - If a recording is running, calls the existing `switchMethod(target)`: same recording, same consent, the partial
    transcript kept, `recording_source_switched` audited by the existing path (from `room`).
  - If no recording is running, only switches the live-session method selection (nothing to preserve).
  - Sends the new hub method `MoveToExternal(bool external)` with `true` (provider only, joined and paired;
    `ok | not_joined | not_admitted | forbidden`), relayed to the patient as `MovedToExternal(external)`.
  - The room stays open; the call is not ended or left. The provider may then "Sair da sala" (patient gets the usual
    "saiu") or keep it as a backup. The panel shows "Sessão continuando em ferramenta externa" with "Voltar para a
    sala" (switches the method back to `room` — the recording through `switchMethod("room")` when one is running —
    and sends `MoveToExternal(false)`). While external, the speaker method is not forced back to the room (ruling M2 is
    suspended) and the room's mic button mutes only the call, not the recording.
  - A provider still external tells the patient again (`MoveToExternal(true)`) on every `PeerJoined("patient")`, so a
    patient who reopened the page gets the notice back.
- **Patient.** On `MovedToExternal(true)`: "{profissional} vai continuar a consulta por outra ferramenta — aguarde o
  contato. Você pode deixar esta página aberta." The page stays in the room (if the provider comes back, the call
  continues). On `MovedToExternal(false)` the notice clears at once; it also clears when a new provider connection
  (`PeerJoined`, then media connected) arrives without a new `MovedToExternal(true)`.
- **No new audit action and no migration:** the switch is already audited as `recording_source_switched`, and
  `MoveToExternal` itself carries no new fact (it is a notice). It is only logged as the event `room_moved_external`
  (room id and the flag, nothing else).

## 7. H2-1 tweaks

- **Hint under "Iniciar gravação"** in room mode: "Grava sua voz e o áudio do paciente pela sala."
- **Sticky call video:** the room stage (remote video + self view + controls) is `sticky` at the top of the live-session
  page's scroll container on wide screens, so it stays visible while the provider scrolls the note; on narrow screens
  it stays in flow.
- **Mute:** the recorder exposes `setMicrophoneMuted(bool)` that sets the gain of the microphone source in the mixer
  to 0/1 (the worklet and chunking unchanged; the remote source untouched). The room panel's mic button drives both
  the call track (`track.enabled`) and this, when the recording is the room's (a dictation or a recording from an
  external tool keeps the microphone; the mute is then only the call's). When the mute is on while recording, the recording area shows "Seu
  microfone está mudo — a voz do paciente continua sendo gravada".

## 8. Errors and logs

As built, only the server logs: `room_moved_external` (room id and the flag) and `room_video_paused` (room id and the
two flags `paused`/`automatic`). The apps have no client logging, so restarts and recovery are not logged (the client
events `room_ice_restart` and `room_new_peer` planned here were not built). Nothing ever logs SDP, candidates, stats values, names or tokens.

## 9. Testing

- **Server:** public view `returning` (only with this link's cookie, only when admitted, absent when ended or without
  cookie); `Offer` relays `restart`; `SetVideoPaused` relayed only when paired (not before admission, not to a third
  connection); `MoveToExternal` provider only, relayed to the patient with its flag (true and false), forbidden for the patient.
- **Front (unit):** `ownRoomRecovery` (timers, limits, reset on connected, `online` event), `ownRoomQuality`
  (thresholds, hysteresis, manual block), remembered-devices helper; call reducer unchanged behaviour; build and lint.
- **Manual:** two browsers on localhost: close the patient tab and reopen the link (time it); DevTools offline/online
  and network throttling for restart and audio-only; `OwnRoom:ForceRelay=true`; F-43 switch while recording, checking
  the transcript continues. The real iPhone lock-screen test needs HTTPS (open gap, unchanged).

## 10. Out of scope / gaps

Everything in F-42 (H2-3). Chat and screen share (not in H2). Phone testing over HTTPS in dev (existing gap). Simulcast
or adaptive resolution (only on/off video here).

## 11. Documentation

Chapter 48 (new sections for resilience, audio-only, fallback, mute); chapter 45 (mixer mute); index; status (F-41,
F-43; H2 section); gaps (remove the H2-2 entries, keep the HTTPS phone gap); Confluence (tick F-41, F-43 when done).
