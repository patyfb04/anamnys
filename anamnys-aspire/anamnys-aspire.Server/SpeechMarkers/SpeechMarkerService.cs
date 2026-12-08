using Anamnys.Server.Data;
using Anamnys.Server.Data.Entities;
using Anamnys.Server.LiveSession;
using Anamnys.Server.Notes;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Server.SpeechMarkers;

// Writes the speech markers of a session recording inside the transcription job (design/specs/2026-12-04-speech-markers-design.md
// §6) and holds the provider's long-pause setting. Only numbers are kept: the VAD intervals leave the samples before they are
// zeroed, the words are counted on the original transcript, the timeline is read and then cleared with the audio. A failure
// here is logged with ids and the exception type and never fails the note.
public static class SpeechMarkerService
{
    public const int DefaultPauseSeconds = 8;
    public const int MinPauseSeconds = 3;
    public const int MaxPauseSeconds = 30;
    // On the note (ids and counts only): NewValue is the number of rows written, or "too_short".
    public const string MeasuredAction = "speech_markers_measured";
    public const string MeasuredField = "speech_markers";
    public const string TooShortCode = "too_short";
    public const string SettingsChangedAction = "speech_settings_changed";
    public const string SettingsField = "speech_pause";

    // The VAD intervals of a session recording's samples; null for a dictation (never measured) or when the pass fails.
    public static IReadOnlyList<SpeechInterval>? DetectSpeech(float[] samples, TranscriptionJob job, ILogger logger)
    {
        if (job.Meta.Mode != LiveRecordings.SessionMode)
        {
            return null;
        }
        try
        {
            return VoiceActivity.Detect(samples);
        }
        catch (Exception e)
        {
            logger.LogError("Speech activity pass failed for note {NoteId}: {ExceptionType}", job.NoteId, e.GetType().Name);
            return null;
        }
    }

    // The words of each segment, counted on the original Whisper text (before pseudonymisation); null when the count fails.
    public static IReadOnlyList<WordSegment>? CountWords(string text, IReadOnlyList<TranscriptSegment> segments, Guid noteId, ILogger logger)
    {
        try
        {
            return SpeechMeasures.CountWords(text, segments);
        }
        catch (Exception e)
        {
            logger.LogError("Speech word count failed for note {NoteId}: {ExceptionType}", noteId, e.GetType().Name);
            return null;
        }
    }

    // Computes and writes the markers of the job's note (replacing any earlier ones of the same note), with an audit entry, in
    // one transaction. Never throws but on shutdown.
    public static async Task<bool> TryRecordAsync(
        AnamnysDbContext db, TranscriptionJob job, IReadOnlyList<SpeechInterval> speech, IReadOnlyList<WordSegment> words,
        DateTimeOffset now, ILogger logger, CancellationToken ct)
    {
        try
        {
            var tooShort = speech.Sum(s => (long)s.Length) < SpeechMeasures.MinSpeechMs;
            var threshold = tooShort ? DefaultPauseSeconds : await PauseSecondsAsync(db, job.ProviderId, ct) ?? DefaultPauseSeconds;
            // Only a channel source (room, online capture) has a timeline; one sent for any other recording is ignored.
            var timeline = HasChannelSource(job.Meta.Sources) ? job.Activity : null;
            var measurement = SpeechMeasures.Compute(speech, words, timeline, threshold);
            var source = SourceOf(job.Meta.Sources, measurement.Attribution);
            var rows = measurement.Measures.Select(m => new SpeechMarker
            {
                Id = Guid.NewGuid(),
                ProviderId = job.ProviderId,
                PatientId = job.Meta.PatientId,
                NoteId = job.NoteId,
                RecordingSource = source,
                Place = SpeechPlaces.Of(source),
                Attribution = measurement.Attribution,
                Kind = m.Kind,
                Value = m.Value,
                PauseThresholdSeconds = threshold,
                MeasuredAt = now,
            }).ToList();
            await db.InTransactionAsync(async ct =>
            {
                await db.SpeechMarkers.Where(m => m.NoteId == job.NoteId && m.ProviderId == job.ProviderId).ExecuteDeleteAsync(ct);
                db.SpeechMarkers.AddRange(rows);
                NoteAudit.Add(db, job.NoteId, job.ProviderId, MeasuredAction, MeasuredField, null,
                    measurement.TooShort ? TooShortCode : rows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), now);
                await db.SaveChangesAsync(ct);
                return 0;
            }, ct);
            db.ChangeTracker.Clear();
            logger.LogInformation("Speech markers for note {NoteId}: {Count} measures, attribution {Attribution}",
                job.NoteId, rows.Count, measurement.Attribution);
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            logger.LogError("Speech markers failed for note {NoteId}: {ExceptionType}", job.NoteId, e.GetType().Name);
            return false;
        }
    }

    internal static bool HasChannelSource(IReadOnlyList<string> sources) =>
        sources.Any(s => s is RecordingSources.Room or RecordingSources.OnlineCapture);

    // The source a recording is filed under: with channels, the first channel source used (the timeline came from it);
    // otherwise the source it started with.
    internal static string SourceOf(IReadOnlyList<string> sources, string attribution) =>
        (attribution == SpeechAttribution.Channels
            ? sources.FirstOrDefault(s => s is RecordingSources.Room or RecordingSources.OnlineCapture)
            : null)
        ?? sources.FirstOrDefault()
        ?? RecordingSources.InPerson;

    // The provider's long-pause threshold, read with SQL so loading a Provider entity does not depend on the column (as the
    // transcript retention settings); null for an unknown provider.
    public static async Task<int?> PauseSecondsAsync(AnamnysDbContext db, Guid providerId, CancellationToken ct) =>
        (await db.Database.SqlQuery<int>($"""
            SELECT "SpeechPauseSeconds" AS "Value" FROM "Providers" WHERE "Id" = {providerId}
            """).ToListAsync(ct)).Cast<int?>().SingleOrDefault();

    public static bool IsValidPause(int? seconds) => seconds is >= MinPauseSeconds and <= MaxPauseSeconds;

    // Applies to new sessions only (each row keeps its threshold). Audited with the old and new values when it changes.
    // The caller validates first.
    public static Task SavePauseSecondsAsync(AnamnysDbContext db, Guid providerId, int seconds, DateTimeOffset now, CancellationToken ct) =>
        db.InTransactionAsync(async ct =>
        {
            var previous = (await db.Database.SqlQuery<int>($"""
                SELECT "SpeechPauseSeconds" AS "Value" FROM "Providers" WHERE "Id" = {providerId} FOR UPDATE
                """).ToListAsync(ct)).Cast<int?>().SingleOrDefault();
            if (previous is null || previous == seconds)
            {
                return 0;
            }
            await db.Database.ExecuteSqlAsync($"""
                UPDATE "Providers" SET "SpeechPauseSeconds" = {seconds}, "UpdatedAt" = {now.ToUniversalTime()} WHERE "Id" = {providerId}
                """, ct);
            db.AuditEntries.Add(new AuditEntry
            {
                Id = Guid.NewGuid(),
                ActorId = providerId,
                Action = SettingsChangedAction,
                FieldChanged = SettingsField,
                PreviousValue = previous.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                NewValue = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
                At = now.ToUniversalTime(),
            });
            await db.SaveChangesAsync(ct);
            return 1;
        }, ct);
}
