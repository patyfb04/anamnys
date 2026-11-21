# Transcript as Source (G4: F-28) — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Give the transcript its own retention after signing (D-02), prove exports/shares/dossiers/search cannot carry it, and drop the unused `Transcripts` table.

**Architecture:** Provider setting + daily hosted purge job (`TranscriptRetention`), note view fields, settings endpoint; proof tests with a marker and an architecture (reflection) test; provider UI in Settings and on the note page.

**Tech Stack:** .NET 10, EF Core + Npgsql, React 19 + TanStack, i18next.

**Spec:** `design/specs/2026-11-19-transcript-source-design.md` (binding).

## Global Constraints

- Branch `feature/transcript-source`. **Never commit, stage, stash or switch branches.**
- Tests: `timeout 1500 dotnet run --project anamnys-aspire.Tests/anamnys-aspire.Tests.csproj -- -class "*X*"` from `anamnys-aspire/` (never `dotnet test`). One test process at a time; output to a file in the scratchpad `C:/Users/patri/AppData/Local/Temp/claude/cddb4cc4d594bfe5/13806727-9a85-492d-af33-bc5a7050064b/scratchpad/` and grep it. Fixture classes only when no AppHost/Server/aspire/Tests/dcp process runs (Docker must be up); otherwise build with `--artifacts-path "$TEMP/anamnys-artifacts"` and report not run. Never start/stop Aspire. Do not apply migrations to the dev DB. Scratch databases for new-schema tests.
- Change files only with Edit/Write (no shell commands that write, move or delete files; never perl/sed/heredoc on files; keep UTF-8 accents).
- Never modify signed note sections, seals or the integrity chain; never touch unsigned notes' transcripts.
- Audit values: ids and codes only.
- Provider scoping; 404 for foreign ids; 401 first; `no-store`.
- Copy in `pt.json` (`transcriptRetention.*`); `npm run build` / `npm run lint` pass in the provider app.

---

### Task 1: Server — retention, purge job, proof

**Files:** `design/migrations/2026-11-19-transcript-source.sql` (spec §2) + `anamnys-db-script.sql` + migration-test chains (after `2026-11-17-pseudonymization.sql`; remove `Transcripts` from shape comparisons where needed); entity/mapping updates (remove the `Transcript` entity if mapped); create `anamnys-aspire.Server/Retention/TranscriptRetention.cs`, `TranscriptPurgeJob.cs`, settings endpoint (in the retention endpoints file or new `TranscriptRetentionEndpoints.cs`); signing path purge for setting 0; note view fields; `Program.cs`; `.http`; tests `anamnys-aspire.Tests/Retention/TranscriptRetentionTests.cs`, `anamnys-aspire.Tests/Exports/TranscriptNeverLeavesTests.cs` (marker proof + reflection test), `Data/TranscriptSourceMigrationTests.cs`.

**Interfaces (produced):** `GET/PUT /api/phi/providers/me/transcript-retention` (spec §3); note view `transcriptPurgedAt`, `transcriptKeptUntil`.

- [ ] Spec §2, §3, §5 server bullets; tests first.

### Task 2: Provider UI

**Files:** shared API/types; `components/settings/TranscriptRetentionSection.tsx` in the Prontuário tab; note page lines; `pt.json`.

- [ ] Spec §4. Build and lint.

### Task 3: Documentation

**Files:** `documentation/47-transcript-source.md`, `documentation/30-retention-panel.md` (cross-reference), `00-index.md`, `design/status/2026-10-15-implementation-status.md` (F-28 row; D-02 decided; verification line), `design/gaps/2026-10-03-patient-flows-gaps.md` (spec §6).

- [ ] Spec §7 (Confluence by the controller).
