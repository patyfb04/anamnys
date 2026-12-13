# Speech Markers (F-47) — Design

Status: approved in chat on 2026-12-04 (user). Two deliveries: **F-47a** (this spec in full) and **F-47b** (outlined in §9,
specified in its own spec before it starts).

## 1. Goal

After a recorded session, show descriptive measures of how the patient spoke, each compared with the patient's own
history, never with a population norm. The product shows the MEASURE, never a label: "Pausas acima de 8 s: 7 (média
anterior: 2)" is in scope; "o paciente parecia ansioso" is not. Replaces the dropped emotion detection.

Decisions (user, 2026-12-04):

- Hybrid separation in two deliveries: F-47a uses the separate audio channels the browser already has (own room and tab
  capture) plus pauses and speech rate for every mode; F-47b adds in-process diarization (sherpa-onnx) for the
  single-microphone modes (in person, speakerphone).
- In F-47b the patient's voice is told apart by a one-time voice sample of the provider (embedding only).
- Always on for every provider (no opt-in). The recording consent term gets a new version that mentions the measures;
  it does not gate anything.
- Baseline: mean of the last 5 earlier sessions of the same place (in person with in person, online with online),
  shown only with at least 3 earlier sessions.
- Long-pause threshold: 8 s by default, configurable per provider from 3 to 30 s.
- Shown on the session note, on the patient record (chart) and in the case analysis.

Hard constraints: everything in-process (no Python, no sidecar, no cloud); the audio stays transient (F-26) — measures
are computed inside the transcription job before the audio is destroyed and only numbers are stored; provider scoping on
every query; no PHI in logs (ids, codes and counts only).

## 2. Scope

Only recordings in the session mode ("Gravar a sessão"). Dictation ("Ditar resumo") never produces markers: it is the
provider's own voice.

Out of scope: any interpretation or label; any population norm; markers of the provider's speech shown as a finding
(the provider's share is shown only as the complement of the patient's); pitch, prosody or emotion; re-computing markers
of old sessions (the audio no longer exists).

## 3. Measures

Per recording, all computed on the recorded audio timeline (paused stretches are not in the audio, so they never count):

| Kind | Value | Needs attribution | Without attribution |
|---|---|---|---|
| `patient_speech_share` | patient speaking time / total speaking time, 0..1 | yes | not produced |
| `long_pause_count` | silences of everyone ≥ threshold | no | same |
| `long_pause_seconds` | total seconds of those silences | no | same |
| `speech_rate_wpm` | patient words per minute of patient speech | yes | whole-session rate, kind stays the same, attribution `none` |
| `speech_rate_variation` | coefficient of variation of the per-segment rate (only segments ≥ 3 s), 0..n | yes | whole session, attribution `none` |

Definitions:

- **Speech and silence** come from an energy voice-activity pass over the 16 kHz PCM samples inside the transcription
  job (30 ms frames, threshold from the recording's own noise floor: 20th percentile of frame energy plus a margin,
  hangover of 300 ms). Whisper segment timestamps are not used for silences: they are known to swallow pauses.
- **Words** come from the Whisper segments (`TranscriptSegment` start, end and text span) of the original transcript,
  counted before pseudonymisation replaces names (a replacement must not change counts).
- **Attribution** (F-47a): for `room` and `online_capture` the browser sends an activity timeline (§4). Each 100 ms slot
  says which side was active: provider (microphone), patient (call), both, none. A Whisper segment belongs to the side
  active for most of its span; segments in "both" or "none" slots count for neither side's rate. Speaking time per side
  is the sum of its active slots inside VAD speech.
- Recordings that switched source mid-way (F-25 `SwitchSource`) are attributed only for the stretches recorded with a
  channel source; if those stretches cover less than 70 % of the speech, the recording is stored with attribution
  `none` (a partial share would mislead).
- Recordings shorter than 5 minutes of speech produce no markers (too little to compare).

Each stored row records the threshold that was used (`PauseThresholdSeconds`) so later threshold changes never rewrite
history; the baseline compares pause measures only with rows of the same threshold.

## 4. Activity timeline (browser)

`apps/provider` recorder: for sources of kind `microphone` and `call` (`audioCapture.ts`), an `AnalyserNode` per source
reads the RMS level every 100 ms while the capture state is `recording`. The slot index is the recorded-audio time
(samples already handed to the worklet / 16, i.e. ms), so slots line up with the audio the server receives. A slot is
"active" for a source when its level is above that source's adaptive floor (running 20th percentile + margin) — a pure,
Vitest-covered module in `packages/shared` (`speechActivity.ts`).

The timeline is sent in batches through a new hub method `SendActivity(recordingId, fromSlot, byte[] slots)` (one byte
per slot: bit 0 provider, bit 1 patient), at most every 5 s and once more before `FinalizeStream`. The server keeps it in
the recording buffer's metadata (memory only, same lifetime and destruction as the audio buffer; it is not audio but it
is derived from it). Limits: 4 h of slots per recording; out-of-order or overlapping batches are ignored with a
`gap`-style ack; a provider can only write to their own recording (same check as `SendAudioChunk`).

Only `room` and `online_capture` send a timeline; `in_person` and `online_speaker` do not (one microphone).

## 5. Data model

Migration `design/migrations/2026-12-04-speech-markers.sql` (mirrored in `anamnys-db-script.sql` and the migration-test
chains). The schema-only `SpeechMarkers` table is empty and is reshaped:

```sql
SpeechMarkers(
  Id uuid PK,
  ProviderId uuid NOT NULL, PatientId uuid NOT NULL, NoteId uuid NOT NULL,
  RecordingSource text NOT NULL   -- in_person | online_capture | online_speaker | room
  Place text NOT NULL             -- in_person | online (baseline grouping)
  Attribution text NOT NULL       -- channels | diarization | none
  Kind text NOT NULL,             -- §3 kinds
  Value numeric NOT NULL,
  PauseThresholdSeconds integer NOT NULL,
  MeasuredAt timestamptz NOT NULL DEFAULT now()
)
```

Composite FKs to the provider's patient and note (pattern of the other provider-scoped tables), `ON DELETE CASCADE` from
the note (discarding a record removes its markers), unique `(NoteId, Kind)`, index `(ProviderId, PatientId, Place, Kind,
MeasuredAt)`. Columns `SessionId` and `PatientBaseline` are dropped: the baseline is computed on read so it corrects
itself when an earlier record is discarded.

`Providers.SpeechPauseSeconds integer NOT NULL DEFAULT 8` with a check 3..30.

## 6. Server

- `SpeechMarkers/` module: `VoiceActivity` (energy VAD over samples), `SpeechMeasures` (pure: VAD intervals + segments +
  optional timeline → measures), `SpeechMarkerService` (writes rows), `SpeechMarkerQueries` (per note, per patient
  series, baseline), endpoints.
- `NoteTranscription.ProcessAsync`: before `Array.Clear(samples)`, for session-mode jobs, run `VoiceActivity` on the
  samples and keep only the interval list (numbers); after the transcript succeeds, compute the measures with the
  segments and the timeline and write them in the same flow as the destruction record. A failure in the markers step is
  logged (codes only) and never fails the note. The `AudioDestructionLogs` proof is unchanged; the integration test that
  scans for surviving audio also covers the timeline.
- Endpoints (group `/api/phi`, provider realm, provider scoping, 404 for foreign, `no-store`):
  - `GET /api/phi/notes/{noteId}/speech-markers` → measures of that note with the baseline per kind
    (`{ kind, value, attribution, baseline: { mean, count } | null, thresholdSeconds }`).
  - `GET /api/phi/patients/{patientId}/speech-markers?kind=` → series for the chart (date, value, place, attribution).
  - `GET/PUT /api/phi/settings/speech` → `{ pauseSeconds }` (3..30).
- Baseline: the 5 most recent earlier rows of the same patient, place and kind (and threshold for pause kinds) with
  `MeasuredAt` before this note's; `null` when fewer than 3. Attribution `none` rows are compared only with `none` rows
  for the rate kinds (a whole-session rate is not a patient rate).
- Case analysis (`documentation/31-case-analysis.md` pipeline): one section "Marcadores de fala" with, per kind, the last
  value, the baseline and the direction (higher / lower / within ±10 % of the baseline) as numbers and arrows; no text
  generation by the model.
- Audit: reading markers follows the note's read rules; changing the setting appends an audit entry (ids only).

## 7. Provider UI

- Note page: block "Marcadores de fala" below the transcript sources: one line per measure in the §1 wording, the
  baseline in parentheses, "ainda sem base de comparação" below 3 earlier sessions, and "sem separação de vozes neste
  modo" for attribution `none`. A short note says the measures are descriptive and are not a diagnosis.
- Patient record, tab Avaliação: card "Marcadores de fala" with a selector of the measure and a line chart over sessions
  (in person and online in two series), the mean of the last 5 as a dashed line.
- Case analysis: the §6 section.
- Ajustes: "Pausa longa a partir de [8] segundos" (3..30), hint that it applies to new sessions.
- Copy in `pt.json`; pure formatting in `packages/shared/src/lib/speechFormat.ts` with Vitest.

## 8. Consent term

New version of the recording consent term with one added sentence in clause 3, "O que é gravado": "Do áudio também são
extraídas medidas numéricas da fala, como tempo de fala, pausas e velocidade, usadas apenas para acompanhamento clínico;
o áudio continua sendo destruído logo após a transcrição." Terms already sent or signed keep their stored text (as in
chapter 44); markers are produced regardless of the version.

## 9. F-47b outline — DROPPED by the user on 2026-12-13 (cost and fragility outweigh the gain)

- sherpa-onnx (`org.k2fsa.sherpa.onnx` NuGet, CPU) with the pyannote segmentation 3.0 ONNX model and a speaker-embedding
  ONNX model, downloaded on first use and verified by SHA-256 like Whisper and Qwen; threads capped by configuration.
- Ajustes: "Amostra da sua voz" — about 20 s recorded once, its embedding stored (no audio), explicit acceptance text
  (biometric data, LGPD art. 11), delete at any time.
- For `in_person` and `online_speaker`: diarize, pick the cluster farthest from the provider's embedding as the patient,
  attribution `diarization`. Without a sample, behaviour stays as F-47a (`none`).

## 10. Tests

- Server: `VoiceActivity` on synthetic PCM (tones, silences, noise floor); `SpeechMeasures` (shares, pauses at the
  threshold edge, rates, variation, partial attribution below 70 %, < 5 min); timeline hub method (ownership, order,
  limits, destruction with the buffer); `NoteTranscription` integration (markers written, dictation none, marker failure
  does not fail the note, no audio or timeline survives); queries (baseline 5/3, same place, same threshold, discard
  recomputes, provider scoping, 404 foreign, 401 first); settings validation; migration test.
- Shared Vitest: `speechActivity.ts` (adaptive floor, slot indexing by samples, paused stretches) and `speechFormat.ts`.
- Provider build and lint. Browser check by the user: an own-room session and an in-person session, then the note, the
  record chart and the case analysis.

## As built (2026-12-05)

Where the code differs from the text above (chapter `documentation/54-speech-markers.md` describes what exists):

- **VAD floor (§3).** Not the 20th percentile of all frame energies: the frames are grouped in 1 s windows, each window gives its lowest frame energy and the
  floor is the 20th percentile of those minima (minimum statistics), plus the 10 dB margin, never below 1e-5 (-50 dBFS). A stretch of speech opens only on at least 2
  consecutive active frames (60 ms); run edges are refined to 1 ms; the hangover is 300 ms.
- **Pauses (§3).** Measured from the last voiced millisecond (without the hangover) to the start of the next speech; the hangover still counts in speaking time. A silence
  of exactly the threshold counts; leading and trailing silence are not pauses.
- **`Providers.SpeechPauseSeconds` (§5).** Read and written by SQL, not through the `Provider` entity, so a provider loads even on a database without the column.
- **`too_short` (§6).** The reason is read back from the `speech_markers_measured` audit entry (new value = row count or `too_short`); there is no extra column.
- **Place (§5).** `SpeechMarkers_Place_ck` ties place to source: `in_person` only for source `in_person`, `online` for the other three. With channel attribution the row's source is the first `room` or
  `online_capture` source of the recording; otherwise the first source.
- **Case analysis (§6).** The section ignores the `from`/`to` period and gives the latest value per kind with baseline and direction.
- **Activity readings (§4).** Taken on each recorder worklet `level` message (about every 50 ms of audio, two per slot, OR-combined), not on a 100 ms timer, with the slot index
  taken from a sample count the worklet now reports (`pcm16-recorder.js`). The adaptive floor ignores readings at or below -90 dBFS, needs 20 readings before anything is active
  and requires at least -60 dBFS.
- **Batches (§4).** At most 4000 slots per `SendActivity` call (under the SignalR message limit); an in-flight batch is resent unchanged after a connection failure; a `null` slots array
  answers `gap`; a forward jump is allowed (uncovered slots between runs); the server marks received slots with bit 7.
- **Dictation (§4).** A `SendActivity` for a dictation recording is accepted (harmless: zeroed with the job, never measured), not refused.
- **Timeline use.** The timeline is used only when the recording's sources include `room` or `online_capture`.
- **Consent term (§8).** v2 is the current version; a v1 text renders unchanged. The sentence is in clause 3, "O que é gravado". Existing v1 consents show "Nova versão do termo"; recording is not blocked.
- **Response shapes (§6).** The note endpoint answers `{ items, reason }` (not a bare list); the series answers `{ items }`, each point with `noteId`, `measuredAt`, `value`, `place`, `attribution`; each case-analysis item also carries `noteId`, `measuredAt`, `place`, `attribution` and `thresholdSeconds`.
