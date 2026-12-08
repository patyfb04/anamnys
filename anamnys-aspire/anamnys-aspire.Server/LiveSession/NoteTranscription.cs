using Anamnys.Server.Data;
using Anamnys.Server.Pseudonymization;
using Anamnys.Server.SpeechMarkers;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Server.LiveSession;

// Gone: the note left Processing during the pseudonymisation step (deleted or discarded); nothing to notify.
public enum TranscriptionOutcome { Ready, NoSpeech, Error, PseudonymizationFailed, Gone }

// One queued recording: transcribe, pseudonymise, write the note, and destroy the audio on every path
// (design/specs/2026-10-10-live-session-transcription-design.md §4.3 and §7; F-27: the transcript goes through the
// pseudonymisation step before it is written, design/specs/2026-11-17-pseudonymization-design.md §2).
// Delivery 2 adds the structuring step between the transcript and ReadyForReview.
// F-47a (design/specs/2026-12-04-speech-markers-design.md §6): for a session recording, the speech intervals are taken from
// the samples before they are zeroed and the words are counted on the original transcript; the markers are written after the
// destruction record, and their failure never fails the note. The activity timeline is cleared on every path.
public static class NoteTranscription
{
    public static async Task<TranscriptionOutcome> ProcessAsync(
        AnamnysDbContext db, ITranscriber transcriber, PseudonymizationStep pseudonymization, TranscriptionJob job, TimeProvider clock,
        ILogger logger, CancellationToken ct)
    {
        try
        {
            return await TranscribeAsync(db, transcriber, pseudonymization, job, clock, logger, ct);
        }
        finally
        {
            if (job.Activity is not null)
            {
                Array.Clear(job.Activity);
            }
        }
    }

    private static async Task<TranscriptionOutcome> TranscribeAsync(
        AnamnysDbContext db, ITranscriber transcriber, PseudonymizationStep pseudonymization, TranscriptionJob job, TimeProvider clock,
        ILogger logger, CancellationToken ct)
    {
        var samples = job.Audio.ToSamples();
        TranscriptionResult transcript;
        IReadOnlyList<SpeechInterval>? speech;
        try
        {
            transcript = (await transcriber.TranscribeAsync(samples, job.Language, ct)).Trimmed();
            speech = SpeechMarkerService.DetectSpeech(samples, job, logger);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Exception type only: messages from native code could echo input.
            logger.LogError("Transcription failed for note {NoteId}: {ExceptionType}", job.NoteId, e.GetType().Name);
            Array.Clear(samples);
            job.Audio.Destroy();
            // The record first: the note page stops polling once the note is Failed, and must then show the destruction.
            await RecordDestructionAsync(db, job, AudioDestruction.Failed, clock, logger, ct);
            await FailAsync(db, job.NoteId, "transcription_error", clock.GetUtcNow(), ct);
            return TranscriptionOutcome.Error;
        }
        finally
        {
            Array.Clear(samples);
            job.Audio.Destroy();
        }

        var text = transcript.Text;
        if (text.Length == 0)
        {
            await RecordDestructionAsync(db, job, AudioDestruction.Failed, clock, logger, ct);
            await FailAsync(db, job.NoteId, "no_speech", clock.GetUtcNow(), ct);
            return TranscriptionOutcome.NoSpeech;
        }
        // Counted before the text is handed to pseudonymisation: a replaced name must not change the counts.
        var words = speech is null ? null : SpeechMarkerService.CountWords(text, transcript.Segments, job.NoteId, logger);
        // The audio was transcribed whatever the step's outcome; the original text lives only in this call (and, on a
        // failure, in the step's in-memory hold). The step resolves the session marks with the segments (instrumented room §3).
        var outcome = await pseudonymization.RunAsync(db, job.NoteId, job.ProviderId, job.Meta.PatientId, text, ct,
            segments: transcript.Segments);
        db.ChangeTracker.Clear();
        await RecordDestructionAsync(db, job, AudioDestruction.Transcribed, clock, logger, ct);
        // The audio exists no longer: a pseudonymisation retry cannot measure, so a failed step still keeps the measures.
        if (speech is not null && words is not null && outcome != PseudonymizationOutcome.Gone)
        {
            await SpeechMarkerService.TryRecordAsync(db, job, speech, words, clock.GetUtcNow(), logger, ct);
        }
        return outcome switch
        {
            PseudonymizationOutcome.Done => TranscriptionOutcome.Ready,
            PseudonymizationOutcome.Failed => TranscriptionOutcome.PseudonymizationFailed,
            _ => TranscriptionOutcome.Gone,
        };
    }

    // F-26: the audio is already zeroed here; the record never throws but on shutdown.
    private static Task RecordDestructionAsync(
        AnamnysDbContext db, TranscriptionJob job, string outcome, TimeProvider clock, ILogger logger, CancellationToken ct) =>
        AudioDestruction.TryRecordAsync(db, job.RecordingId, job.Meta, job.NoteId, outcome, clock.GetUtcNow(), logger, ct);

    private static Task<int> FailAsync(AnamnysDbContext db, Guid noteId, string reason, DateTimeOffset now, CancellationToken ct) =>
        db.Notes
            .Where(n => n.Id == noteId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(n => n.Status, "Failed")
                .SetProperty(n => n.FailureReason, reason)
                .SetProperty(n => n.StructureStatus, (string?)null)
                .SetProperty(n => n.UpdatedAt, now), ct);
}
