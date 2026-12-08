# Speech Markers F-47a — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** After a recorded session, store and show the patient's speech measures (speech share, long pauses, speech rate and its variation) compared with the patient's own last sessions, never as a label.

**Architecture:** An energy voice-activity pass over the PCM and the Whisper segments, inside the transcription job before the audio is destroyed, produce numbers only; the own room and tab capture add a per-channel activity timeline sent by the browser; rows in the reshaped `SpeechMarkers` table; baseline computed on read; note block, record chart, case-analysis section and a setting.

**Tech Stack:** .NET 10, EF Core + Npgsql, SignalR, React 19 + TanStack Query, i18next, Web Audio `AnalyserNode`, Vitest.

**Spec:** `design/specs/2026-12-04-speech-markers-design.md` (binding; F-47a = §1-§8 and §10; §9 is NOT in this plan). Background: chapters 44 (consent term), 45 (transient audio and capture), 31 (case analysis), 49 (marks: how the hub, buffers and finalize work).

## Global Constraints

- Branch `feature/speech-markers` (already created). **Subagents never commit, stage, stash or switch branches;** never touch `apps/web/src/routes/_marketing/contact-support.tsx` nor the untracked `packages/shared/src/assets/anamnys-1.png` / `anamnys-2.png`.
- Server tests: `timeout 1500 dotnet run --project anamnys-aspire.Tests/anamnys-aspire.Tests.csproj --artifacts-path C:/Users/patri/AppData/Local/Temp/claude/cddb4cc4d594bfe5/5c14b98d-81b1-4ae5-b440-b22a589e8105/scratchpad/art -- -class "*X*"` from `anamnys-aspire/` (never `dotnet test`), one at a time, output to the scratchpad. Tests that need the test database require Aspire stopped: if such a test fails to connect, stop and report to the controller; never stop or start Aspire, never apply migrations to the dev DB; new-schema tests on scratch DBs as the existing migration tests do.
- Front: `npx vitest run` in `packages/shared`; `npm run build` / `npm run lint` in `apps/provider`.
- Everything in-process; no new NuGet package in F-47a. The audio stays transient: only interval lists and numbers leave the samples; `Array.Clear` and `job.Audio.Destroy()` still run on every path; the activity timeline lives in the recording buffer metadata and is cleared with it.
- No PHI in logs (ids, codes, counts). Provider scoping on every query; 404 for foreign; 401 first; `no-store`. Never a label or interpretation in copy: only measure + baseline, as in spec §1 and §7.
- Edit/Write only; keep UTF-8 and each file's line endings. UI psychology-only; copy in `pt.json`. Style per `anamnys-aspire/CLAUDE.md`. Bounded commands; append a line per step to the task's progress file in `.superpowers/sdd/speech-markers/`.

---

### Task 1: Server — measures, schema, transcription hook, hub timeline, endpoints, setting, term

**Files:**
- Create: `anamnys-aspire.Server/SpeechMarkers/VoiceActivity.cs`, `SpeechMeasures.cs`, `SpeechMarkerService.cs`, `SpeechMarkerQueries.cs`, `SpeechMarkerEndpoints.cs`, `SpeechMarkerContracts.cs`; `Data/Entities/SpeechMarker.cs` (+ DbContext mapping); `design/migrations/2026-12-04-speech-markers.sql`.
- Modify: `anamnys-db-script.sql` and the migration-test chains; `Data/Entities/Provider.cs` (`SpeechPauseSeconds`); `LiveSession/NoteTranscription.cs`; `LiveSession/TranscriptionHub.cs` (`SendActivity`); `LiveSession/RecordingBuffers.cs` (timeline in metadata, cleared on destroy/sweep); `RecordingConsent/ConsentTerm.cs` (new version, spec §8 sentence); case-analysis aggregation (chapter 31 code) for the "Marcadores de fala" section; `anamnys-aspire.Server.http`; endpoint registration.
- Test: `Tests/SpeechMarkers/VoiceActivityTests.cs`, `SpeechMeasuresTests.cs`, `SpeechMarkerQueriesTests.cs`, `SpeechMarkerEndpointsTests.cs`; `Tests/Data/SpeechMarkersMigrationTests.cs`; additions to the transcription, hub and consent-term test classes.

**Interfaces (produced, used by Tasks 2-3):**
- Hub: `ActivityAck SendActivity(Guid recordingId, int fromSlot, byte[] slots)`; `ActivityAck(string Status)` with `accepted | gap | too_long | forbidden | buffer_expired`; slot = 100 ms of recorded audio; bit 0 provider, bit 1 patient.
- `GET /api/phi/notes/{noteId}/speech-markers` → `{ items: [{ kind, value, attribution, thresholdSeconds, baseline: { mean, count } | null }], reason: null | "dictation" | "too_short" | "none" }`.
- `GET /api/phi/patients/{patientId}/speech-markers?kind=` → `{ items: [{ noteId, measuredAt, value, place, attribution }] }`.
- `GET/PUT /api/phi/settings/speech` → `{ pauseSeconds }` (3..30, 400 `invalid_pause` outside).
- Kinds: `patient_speech_share`, `long_pause_count`, `long_pause_seconds`, `speech_rate_wpm`, `speech_rate_variation`. Attribution: `channels | none` (`diarization` reserved for F-47b). Place: `in_person | online`.

- [ ] **Step 1:** Tests first for `VoiceActivity` (synthetic 16 kHz PCM: tone/silence boundaries, noise floor from the 20th percentile, 300 ms hangover) and `SpeechMeasures` (spec §3: shares from the timeline, pauses at threshold edges, rates, variation over segments ≥ 3 s, the 70 % attribution rule, < 5 min of speech → no rows, words counted on the original transcript). Run; expect compile failures.
- [ ] **Step 2:** Implement both as pure static code; run until green.
- [ ] **Step 3:** Migration (spec §5) + entity + script + migration test; run `*SpeechMarkersMigrationTests*`.
- [ ] **Step 4:** Buffer timeline + `SendActivity` with tests (ownership, order/overlap → `gap`, 4 h cap → `too_long`, cleared with the buffer); then `NoteTranscription` hook (session mode only; VAD before `Array.Clear`; rows written after a successful transcript; a markers failure is logged with codes and never fails the note) with integration tests including the surviving-audio scan covering the timeline.
- [ ] **Step 5:** Queries, baseline (spec §6: last 5 earlier rows, same patient/place/kind, same threshold for pause kinds, `none` rate rows only against `none`, `null` below 3, recomputed after discard), endpoints, setting with audit, consent term version, case-analysis section; tests for each; update `.http`.
- [ ] **Step 6:** Run the new classes, then `*NoteTranscription*`, `*TranscriptionHub*`, `*AudioDestruction*`, `*Consent*`, `*CaseAnalysis*`, `*Discard*`, `*MigrationTests*`; record counts in the progress file.

### Task 2: Shared modules and recorder timeline

**Files:** Create `packages/shared/src/lib/speechActivity.ts` (+ `.test.ts`), `packages/shared/src/lib/speechFormat.ts` (+ `.test.ts`); modify `apps/provider/src/lib/audioCapture.ts` (an `AnalyserNode` per `microphone`/`call` source), `apps/provider/src/hooks/useLiveRecorder.ts` (sample every 100 ms while `recording`, slot index from samples handed to the worklet, batches every 5 s and before finalize, only for `room` and `online_capture`).

**Interfaces:** consumes the hub `SendActivity` from Task 1. Produces `speechFormat` helpers used by Task 3: `formatMarker(kind, value, thresholdSeconds): string`, `formatBaseline(kind, mean): string`, `direction(value, mean): "up" | "down" | "same"` (±10 %).

- [ ] **Step 1:** Vitest first for `speechActivity` (adaptive floor = running 20th percentile + margin, slot indexing by samples, no slots while paused/suspended, bitmask encoding) and `speechFormat` (spec §1 wording, pt-BR numbers, seconds as "3 min 10 s", percentages).
- [ ] **Step 2:** Implement; `npx vitest run` green.
- [ ] **Step 3:** Wire the recorder; provider build + lint.

### Task 3: Provider UI

**Files:** `packages/shared/src/api/` (speech markers client + query keys), note page block, patient record Avaliação card with the chart (reuse the scale-trajectory chart component of chapter 33 if it fits), case-analysis section rendering, Ajustes field, `pt.json`.

Spec §7. "ainda sem base de comparação", "sem separação de vozes neste modo", the not-a-diagnosis note; no label anywhere.

- [ ] **Step 1:** Implement; provider build + lint; shared Vitest.

### Task 4: Documentation

Chapter 54 `documentation/54-speech-markers.md` (measures, attribution, timeline, baseline, transient-audio guarantee, setting, term version, limits), cross-links in 44, 45, 31; index; status (F-47 row "F-47a done, F-47b pending", dated entry with real test counts); gaps (F-47b, any limits found); spec "As built" where reality differs. Confluence by the controller.
