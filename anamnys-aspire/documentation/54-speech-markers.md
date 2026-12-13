# Chapter 54: Speech Markers (F-47a)

How the system measures how the patient spoke in a recorded session (share of speaking time, long pauses, speech rate), compares each measure with the
patient's own earlier sessions, and shows it on the note, the patient record and the case analysis. Last checked against the code on
2026-12-05 (delivery F-47a, branch `feature/speech-markers`, not merged at the time of writing). Design:
`design/specs/2026-12-04-speech-markers-design.md` (its "As built" section lists where the code differs from the design).
Builds on chapter 45 (recording buffers, transient audio), chapter 44 (consent term), chapter 46 (pseudonymisation) and
chapter 31 (case analysis). F-47b (voice separation for the single-microphone modes) was dropped by the user on 2026-12-13.

What a future change has to respect:

- The product shows the **measure**, never a label: no "ansioso", no score, no population norm. Each measure is compared
  only with the same patient's earlier sessions.
- The audio stays transient (chapter 45). The measures are computed inside the transcription job before the samples are
  zeroed; only numbers are kept. The activity timeline the browser sends is derived from the audio, so it has the same
  lifetime and destruction as the audio (section 5).
- The migration `design/migrations/2026-12-04-speech-markers.sql` **must be applied before the new server starts**. It is
  idempotent, runs in one transaction, is mirrored in `anamnys-db-script.sql`, and stops with an error if `SpeechMarkers`
  still holds rows of the old shape (the table was never written). Not applied to the dev database at the time of writing.
  Until it is applied, the case analysis endpoint (which now reads `SpeechMarkers`), the speech-marker endpoints and the
  setting fail with a database error; a transcription still ends Ready and only logs that the markers failed.
- No PHI in logs or audit: ids, codes and counts only.

---

## 1. Purpose and decisions

Agreed with the user on 2026-12-04. Replaces the dropped emotion detection.

| Topic | Decision |
|---|---|
| Scope | Recordings of the session mode ("Gravar a sessão"). Dictation never produces markers (it is the provider's own voice). |
| Always on | No opt-in. The consent term has a new version (v2) that mentions the measures; the version does not gate anything. |
| Separation | F-47a uses the two audio channels the browser already has (own room, tab capture). In person and speakerphone have one microphone: only pauses and the whole-session speech rate. F-47b (diarization for those) was dropped on 2026-12-13. |
| Baseline | Mean of the last 5 earlier sessions of the same place, shown only with at least 3. |
| Long pause | 8 s by default, 3 to 30 s per provider. |
| Shown on | Session note, patient record (chart), case analysis. |

## 2. The measures

Computed on the recorded audio timeline: stretches paused during the recording are not in the audio, so they never count.

| Kind | Value | Needs attribution | Without attribution |
|---|---|---|---|
| `patient_speech_share` | patient speaking time / (patient + provider speaking time), 0 to 1, 3 decimals | yes | not produced |
| `long_pause_count` | number of silences at or above the threshold | no | same |
| `long_pause_seconds` | total seconds of those silences, 1 decimal | no | same |
| `speech_rate_wpm` | words per minute of speech, 1 decimal | yes (patient's words) | rate of the whole session, attribution `none` |
| `speech_rate_variation` | coefficient of variation (population standard deviation / mean) of the per-segment rate, 3 decimals | yes | whole session, attribution `none` |

### 2.1 Voice activity (`SpeechMarkers/VoiceActivity.cs`)

An energy detector over the 16 kHz float samples, run inside the transcription job:

- **Frames** of 30 ms; the energy of a frame is the mean of the squared samples.
- **Noise floor by minimum statistics.** The frames are grouped in windows of 1 s; each window gives its lowest frame
  energy; the floor is the 20th percentile of those minima. Speech has a dip between words in almost every second, so the
  floor stays at the background even when most frames are voiced (a plain percentile over all frames would sit at speech level).
- **Active frame:** energy above the floor plus 10 dB, and never below `MinEnergy` = 1e-5 (-50 dBFS), so near-digital
  silence with clicks and breaths is not speech.
- **Onset:** at least 2 consecutive active frames (60 ms) open a stretch of speech; an isolated click does not.
- **Edges** of each run are refined to 1 ms blocks above the same threshold, so a measured silence is the real silence and
  not a multiple of 30 ms.
- **Hangover:** runs closer than 300 ms are joined; each interval ends 300 ms after its last voiced millisecond (clamped to
  the audio length). `SpeechInterval` carries both `EndMs` (with the hangover, used for speaking time) and `VoicedEndMs`
  (without).

Whisper segment timestamps are not used for silences: they swallow pauses.

### 2.2 Pauses (`SpeechMeasures.Compute`)

A pause is the silence between two stretches of speech, measured **from the voiced end of the first (without the
hangover) to the start of the next**. It counts when it is at least the provider's threshold (`>=`: a silence of exactly 8000 ms counts at 8 s, 7990 ms does not).
The silence before the first stretch and after the last is not a pause. Both measures are produced for every recording,
with or without attribution.

### 2.3 Words, rate and variation

- Words come from the Whisper segments (`TranscriptSegment` start, end and text range) of the **original** transcript, counted
  before pseudonymisation replaces names, so a replacement never changes a count. A word is a run of non-blank characters
  with at least one letter or digit.
- **Rate** = words of the rated segments x 60 000 / milliseconds of VAD speech inside those segments. With channel
  attribution the rated segments are the patient's; without, all segments.
- **Variation** uses only rated segments of at least 3 s, each at words x 60 000 / segment span; it needs at least 2 such
  segments and a mean above 0.

### 2.4 Attribution

For `room` and `online_capture` recordings the browser sends an activity timeline (section 4): one byte per 100 ms slot, bit 0 =
provider active (microphone), bit 1 = patient active (call). The server sets bit 7 ("covered") on every slot it received, so
a slot that was never received (for example a stretch recorded on the speaker method after a source switch) is not mistaken for silence.

- **Speaking time of a side** = milliseconds of VAD speech inside covered slots where that side is active. A slot where both
  are active counts for both.
- **A segment belongs to a side** when that side alone is active, in covered slots, for more than half of the segment's span.
  Segments where both, or neither, dominate count for neither side's rate.
- **70 % rule.** If the covered slots do not cover at least 70 % of the VAD speech, the recording is stored with attribution
  `none` (a partial share would mislead): no share, and the rate and variation are of the whole session.
- **Under 5 minutes of speech** (VAD speech, with hangover): no markers at all, `too_short`.
- The timeline is only used when the recording's sources include `room` or `online_capture`; a timeline sent for an in-person or speakerphone
  recording is ignored (attribution `none`).
- The row records the recording source (with channel attribution, the first `room` or `online_capture` source of the
  recording; otherwise the first source) and its **place**: `in_person` for an in-person recording, `online` for the others.

Attribution values: `channels`, `none`; `diarization` was reserved for F-47b, dropped on 2026-12-13.

## 3. The long-pause setting

`Providers.SpeechPauseSeconds`, default 8, check 3 to 30. Ajustes, tab Prontuário: "Pausa longa a partir de [8] segundos"; it
applies to new sessions only (each row keeps the `PauseThresholdSeconds` it used, so history is never rewritten). The setting
is read and written with SQL, not through the `Provider` entity (as `TranscriptRetention` is), so loading a provider does not
depend on the new column. Saving locks the row and writes the audit entry `speech_settings_changed` (field `speech_pause`, old
and new value) only when the value changes.

## 4. The browser activity timeline

`packages/shared/src/lib/speechActivity.ts` (pure, Vitest) and `apps/provider/src/hooks/useLiveRecorder.ts`.

- Sent only for session recordings whose current source is `room` or `online_capture` (`sendsTimeline`). Never for dictation.
- **Slots.** One slot = 100 ms of **recorded** audio. The recorder worklet (`apps/provider/public/worklets/pcm16-recorder.js`)
  counts the 16 kHz samples it produces and reports the total with each `level` message, so the slot index is
  `floor(samples / 1600)`. Paused, suspended or switching states produce no worklet messages, so those stretches take no slots.
- **Readings.** One reading per source (microphone, call) on each worklet level message, about every 50 ms of audio, so two readings per slot, OR-combined
  into the slot. (The design said a 100 ms timer; the worklet clock was chosen because a hidden tab throttles timers.) The RMS comes from the per-source `AnalyserNode` of
  `audioCapture.ts` (`AudioMixer.rmsLevels()`, fft size 2048).
- **Adaptive floor** per source (`AdaptiveFloor`): a 1 dB histogram from -100 to 0 dBFS; the floor is the running 20th
  percentile of all readings so far. A reading is active when it is at least floor + 10 dB and at least -60 dBFS.
  Readings at or below -90 dBFS (digital silence, muted source) are inactive and do not enter the histogram. Nothing reads active until 20 readings have been
  taken (about 1 s). A source that is not in the recording (muted microphone, call audio lost) reads as inactive and does not move the floor.
- **Gaps.** A skip of up to 5 slots (a late reading) is filled with the reading that follows; a longer stretch with no readings stays uncovered and is sent as a separate run.
- **Batches.** At most every 5 s of recording (50 complete slots) and once more, awaited, right before every `FinalizeStream`. A batch is at most 4000 slots (`MAX_BATCH_SLOTS`, about
  5.4 KB base64, under the SignalR default message size). The slot still being recorded is held back unless it is the final send.
- **In-flight resend.** `ActivityTimeline.take()` returns the next batch and keeps returning exactly that batch (same `fromSlot` and bytes) until `acked()` is called. If
  the call throws (connection trouble) the same batch is resent first, never merged with newer slots. `accepted` and `gap` both
  advance past the batch (a `gap` on a resent batch means it was already stored).
- **Hub method** `TranscriptionHub.SendActivity(recordingId, fromSlot, slots)` returns `ActivityAck(status)`:

| Status | Meaning | Browser |
|---|---|---|
| `accepted` | stored | next batch |
| `gap` | `fromSlot` is before the end already stored (or `slots` is null) | next batch |
| `too_long` | would pass 144 000 slots (4 h) | timeline dropped for this recording |
| `forbidden` | the recording belongs to another provider | timeline dropped |
| `buffer_expired` | unknown or already finalized recording | timeline dropped |

  Batches only move forward; a forward jump is allowed (uncovered slots in between). A dictation recording's batch is
  accepted (harmless: it is zeroed with the job and never measured). Activity never fails a recording or blocks the finalize.
- If the browser serves a cached old worklet without the sample count, no timeline is sent and attribution is `none`.
- After a `FinalizeStream` answered `buffer_expired` (the buffer was re-opened), the activity already sent is gone and is
  not resent, so the server sees partial or no coverage and the 70 % rule gives `none`.

## 5. The transient-audio guarantee

Only numbers are stored: the interval list, word counts and the measures. Where the audio and the timeline are destroyed:

- `NoteTranscription.ProcessAsync` (`LiveSession/NoteTranscription.cs`) runs `SpeechMarkerService.DetectSpeech(samples, ...)`
  **before** `Array.Clear(samples)` and `job.Audio.Destroy()`; only the interval list leaves the method (the samples are read
  in place, never copied). The words are counted on the original text before pseudonymisation.
- The activity timeline sits on the `RecordingBuffers` entry next to the PCM. The hub zeroes the incoming `slots` array after copying it. On take, the entry's array
  moves into the job (`TranscriptionJob.Activity`) and the live copy is zeroed; the sweeper and discard zero it too. The job's copy
  is zeroed with `Array.Clear(job.Activity)` in `NoteTranscription`'s `finally` and again in `TranscriptionWorker`'s `finally`.
  No timeline is ever persisted.
- In the browser the timeline is zeroed with the audio: on finalize ok or failure, reset, start of a new recording and unmount.
- The markers are written **after** the note is saved Ready and the destruction record (`AudioDestructionLogs`) is written. A failure in the markers step is
  caught and logged (`Speech markers failed for note {NoteId}: {ExceptionType}`); the note stays Ready, with no partial rows and no audit row.
  `DetectSpeech` and `CountWords` also catch everything and skip the markers.
- The destruction proof (chapter 45 section 5) is unchanged; the integration test that scans for surviving audio also covers the timeline.

## 6. Data

Migration `design/migrations/2026-12-04-speech-markers.sql` (mirrored in `anamnys-db-script.sql` and in the chains of the
`Data/*MigrationTests`). The existing, never written `SpeechMarkers` table is reshaped:

- Columns: `Id`, `ProviderId`, `PatientId`, `NoteId`, `RecordingSource` (`in_person`, `online_capture`, `online_speaker`, `room`),
  `Place` (`in_person`, `online`), `Attribution`, `Kind`, `Value` (at least 0; the share at most 1), `PauseThresholdSeconds` (3 to 30), `MeasuredAt`.
  `SessionId` and `PatientBaseline` are dropped: the baseline is computed on read.
- Composite foreign keys to the provider's patient and note (a row never points at another provider's data), `ON DELETE CASCADE`
  from the note (discarding a record removes its markers). Unique `(NoteId, Kind)`; index `SpeechMarkers_Baseline_idx` on
  `(ProviderId, PatientId, Place, Kind, MeasuredAt)`.
- Check `SpeechMarkers_Place_ck` ties place to source (`in_person` only for source `in_person`, `online` for the other three).
- `Providers.SpeechPauseSeconds`; the audit constraint accepts `speech_settings_changed`.
- Audit entries on the note: `speech_markers_measured` (field `speech_markers`; the new value is the row count, or `too_short`) and, on the provider,
  `speech_settings_changed`. The `too_short` reason of a note is read back from the first.

## 7. The baseline (computed on read)

`SpeechMarkerQueries.Baseline`. For a row, the earlier rows are those of the same provider, patient, **place** and kind, from
**other notes** with a smaller `MeasuredAt`, with two extra conditions:

- pause kinds (`long_pause_count`, `long_pause_seconds`) only with rows of the **same threshold**;
- rate kinds (`speech_rate_wpm`, `speech_rate_variation`): attribution `none` only with `none`, and a channel rate only with a channel rate (a whole-session rate is not a patient rate).

The 5 most recent are averaged (3 decimals); with fewer than 3 the baseline is `null` ("ainda sem base de comparação"). Because it is recomputed on every read, discarding
an earlier note corrects the baseline by itself. The direction is `up`, `down` or `same` (within +/-10 % of the baseline mean).

## 8. Endpoints

All under `/api/phi`, provider realm, 401 first, provider-scoped (404 for another provider's data), `no-store`; documented in
`anamnys-aspire.Server.http`.

- `GET /notes/{noteId}/speech-markers` -> `{ items: [{ kind, value, attribution, thresholdSeconds, baseline: { mean, count } | null }], reason }`. `reason` is set only when `items` is empty: `dictation`
  (the recording was a dictation), `too_short` (less than 5 minutes of speech), `none` (typed note, recording from before
  the markers, or the measures failed).
- `GET /patients/{patientId}/speech-markers?kind=` -> `{ items: [{ noteId, measuredAt, value, place, attribution }] }`; 400 for an unknown kind.
- `GET` and `PUT /settings/speech` -> `{ pauseSeconds }`; the `PUT` answers 400 `invalid_pause` outside 3 to 30.
- Case analysis (chapter 31): the answer of `GET .../patients/{patientId}/analysis` carries `speechMarkers`: per kind, the latest
  value with `noteId`, `measuredAt`, `place`, `attribution`, `thresholdSeconds`, `baseline` and `direction`. It **ignores the `from`/`to` period**
  (it is the latest value). Numbers only, no generated text.
- Hub: `TranscriptionHub.SendActivity` (section 4).

## 9. Consent term v2

`ConsentTerm.CurrentVersion` is `v2` (`RecordingConsent/ConsentTerm.cs`). It is v1 plus one sentence in clause 3, "O que é gravado"
(`SpeechMeasuresSentence`): numeric measures of speech such as speaking time, pauses and speed are extracted from the audio,
used only for clinical follow-up, and the audio is still destroyed right after transcription. A v1 text renders exactly as before and consents
already sent or signed keep their stored text and hash. Markers are produced whatever version the patient signed; the term does not gate them.
Chapter 44 describes the renewal of consents of an older version.

## 10. Provider UI

Copy in `packages/shared/src/lib/i18n/locales/pt.json` under `speechMarkers.*` and `settings.speech.*`; pure wording in
`packages/shared/src/lib/speechFormat.ts` (`formatMarker`, `formatBaseline`, `formatValue`, `formatDuration`, `direction`);
API client and types in `packages/shared/src/api/speechMarkers.ts`.

| Where | Component |
|---|---|
| Note page, below the transcript card | `apps/provider/src/components/notes/NoteSpeechMarkers.tsx` (route `routes/_app/notes/$noteId.tsx`) |
| Patient record, tab Avaliação | `components/speechMarkers/SpeechMarkersCard.tsx`, `SpeechMarkerChart.tsx`, `speechChartModel.ts` |
| Análises page | `components/analysis/SpeechMarkersAnalysisCard.tsx` (anchor in `AnalysisNav.tsx`) |
| Ajustes, tab Prontuário | `components/settings/SpeechSettingsSection.tsx` |

- **Note:** one line per measure, for example "Pausas acima de 8 s: 7 (média anterior: 2)"; "(ainda sem base de comparação)" under 3 earlier
  sessions; a second line "sem separação de vozes neste modo" for attribution `none`; a footer saying the measures are descriptive and not a diagnosis. Reason `too_short`
  shows "Sem marcadores de fala nesta sessão: a gravação teve menos de 5 minutos de fala."; `dictation` and `none` show nothing. The query is refreshed when the note's status or structure status changes,
  because the markers are written just after the status changes to ReadyForReview, so an early fetch can return an empty answer.
- **Patient record:** a measure selector and an SVG line chart over sessions, in person and online as two series (colour and shape), a hollow point when the
  attribution is `none`, each point opens its note; the dashed line is the mean of the last 5 points of that place, drawn with at least 3.
- **Análises:** per kind an arrow (up, down, equal), the measure line with the baseline in parentheses, place and date, a link "Abrir a nota". No arrow without a baseline.
- **Ajustes:** the pause field, 3 to 30, with the hint that it applies to new sessions.

## 11. Testing

Run from `anamnys-aspire/`, aspire stopped, one class pattern at a time, on scratch databases:

| Set | Result |
|---|---|
| `VoiceActivityTests` | 12 |
| `SpeechMeasuresTests` | 14 |
| `SpeechMarkersMigrationTests` | 6 |
| `SpeechMarkerQueriesTests` | 17 |
| `SpeechMarkerEndpointsTests` | 8 of 8 (rerun 2026-12-05 after the dev user fix) |
| `RecordingBuffersTests` | 14 |
| `NoteTranscriptionTests` | 12 |
| `*AudioDestruction*` | 13 |
| `*Consent*` | 63 |
| `*CaseAnalysis*` | 10 |
| `*Discard*` | 24 |
| `*MigrationTests*` | 222 |
| `*TranscriptionHub*` | 11 of 11 (rerun 2026-12-05 after the dev user fix) |
| Shared Vitest | 157 in 12 files (39 in the speech files) |

The consent, case analysis, discard, migration and audio-destruction sets were run before the review fix round of task 1; the
`NoteTranscription`, `VoiceActivity`, `SpeechMeasures` and `RecordingBuffers` sets were re-run after it (counts above). Provider build and lint are clean.
Not run: the whole suite, a browser check (an own-room session and an in-person session, then the note, the record chart and the case analysis, are left to the user).
The recorder wiring has no unit test (no Vitest in `apps/provider`).

## 12. Limits and known gaps

Full list in `design/gaps/2026-10-03-patient-flows-gaps.md`, section "Marcadores de fala". Highlights:

- **F-47b was dropped (2026-12-13).** In person and speakerphone recordings have no voice separation: only pauses and a whole-session speech rate, attribution `none`.
- **The chart's dashed mean is computed in the browser**, per place, over all points of the series, **including the session just recorded**. It is not split by pause
  threshold or by attribution as the note's baseline is, so after a provider changes the threshold it can differ from the number on the note.
- ~~**Hub and HTTP tests were blocked**~~ Resolved 2026-12-05: the dev Keycloak user `dev.provider` had no CRP attributes (`crpUf` is required since S-1), so
  the login went to `login-update-profile`. After setting them, `TranscriptionHub` 11/11 and `SpeechMarkerEndpoints` 8/8 pass.
- The VAD floor assumes that some second of the recording has a dip; audio that is voiced without any pause for the whole recording would raise the floor to speech level.
- Browser behaviour (the activity timeline, the chart) has only been checked by build and lint.
- The measures of recordings made before this delivery do not exist and cannot be computed (the audio is gone).

| What | Where |
|---|---|
| Migration | `design/migrations/2026-12-04-speech-markers.sql` |
| Server | `anamnys-aspire.Server/SpeechMarkers/` (`VoiceActivity`, `SpeechMeasures`, `SpeechMarkerContracts`, `SpeechMarkerService`, `SpeechMarkerQueries`, `SpeechMarkerEndpoints`), `Data/Entities/SpeechMarker.cs` |
| Hooks | `LiveSession/` (`RecordingBuffers`, `TranscriptionQueue`, `LiveRecordings`, `TranscriptionHub`, `TranscriptionWorker`, `NoteTranscription`), `RecordingConsent/ConsentTerm.cs`, `Analysis/CaseAnalysisQuery.cs`, `CaseAnalysisEndpoints.cs`, `Program.cs` |
| Browser | `packages/shared/src/lib/speechActivity.ts`, `speechFormat.ts`; `apps/provider/src/lib/audioCapture.ts`, `lib/signalr.ts`, `hooks/useLiveRecorder.ts`, `public/worklets/pcm16-recorder.js` |
| UI | see section 10 |
| Tests | `anamnys-aspire.Tests/SpeechMarkers/` (`VoiceActivityTests`, `SpeechMeasuresTests`, `SpeechMarkerQueriesTests`, `SpeechMarkerEndpointsTests`), `Data/SpeechMarkersMigrationTests.cs`, `LiveSession/` (`RecordingBuffersTests`, `TranscriptionHubTests`, `AudioDestructionTests`, `NoteTranscriptionTests`), `RecordingConsent/ConsentRulesTests.cs`; `packages/shared/src/lib/speechActivity.test.ts`, `speechFormat.test.ts` |
