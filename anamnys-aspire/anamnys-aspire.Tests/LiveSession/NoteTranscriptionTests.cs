using Anamnys.Server.Data;
using Anamnys.Server.Data.Entities;
using Anamnys.Server.LiveSession;
using Anamnys.Server.Pseudonymization;
using Anamnys.Tests.Patients;
using Anamnys.Tests.Pseudonymization;
using Anamnys.Tests.Retention;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Anamnys.Tests.LiveSession;

[Collection(SharedAppHostCollection.Name)]
public class NoteTranscriptionTests(SharedAppHostFixture fixture)
{
    private static readonly DateTimeOffset Now = new(2026, 10, 10, 14, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Process_WithText_WritesTranscriptReadyAndDestroysAudio()
    {
        await using var seed = await PatientSearchSeed.CreateAsync(fixture, Ct);
        var (db, job, bytes) = await QueuedJobAsync(seed);
        await using var _ = db;

        var outcome = await NoteTranscription.ProcessAsync(db, new FakeTranscriber(_ => "  Paciente relata melhora.  "),
            PseudonymizationKit.Step(clock: new FakeTimeProvider(Now.AddMinutes(2))), job,
            new FakeTimeProvider(Now.AddMinutes(2)), NullLogger.Instance, Ct);

        outcome.Should().Be(TranscriptionOutcome.Ready);
        var note = await db.Notes.AsNoTracking().SingleAsync(n => n.Id == job.NoteId, Ct);
        note.Status.Should().Be("ReadyForReview");
        note.RawTranscript.Should().Be("Paciente relata melhora.");
        note.UpdatedAt.Should().Be(Now.AddMinutes(2));
        bytes.Should().OnlyContain(b => b == 0);
    }

    [Fact]
    public async Task Process_WithBlankText_FailsNoSpeechAndDestroysAudio()
    {
        await using var seed = await PatientSearchSeed.CreateAsync(fixture, Ct);
        var (db, job, bytes) = await QueuedJobAsync(seed);
        await using var _ = db;

        var outcome = await NoteTranscription.ProcessAsync(db, new FakeTranscriber(_ => " \n "), PseudonymizationKit.Step(), job,
            new FakeTimeProvider(Now), NullLogger.Instance, Ct);

        outcome.Should().Be(TranscriptionOutcome.NoSpeech);
        var note = await db.Notes.AsNoTracking().SingleAsync(n => n.Id == job.NoteId, Ct);
        note.Status.Should().Be("Failed");
        note.FailureReason.Should().Be("no_speech");
        note.StructureStatus.Should().BeNull();
        note.RawTranscript.Should().BeNull();
        bytes.Should().OnlyContain(b => b == 0);
    }

    [Fact]
    public async Task Process_WhenTranscriberThrows_FailsTranscriptionErrorAndDestroysAudio()
    {
        await using var seed = await PatientSearchSeed.CreateAsync(fixture, Ct);
        var (db, job, bytes) = await QueuedJobAsync(seed);
        await using var _ = db;

        var outcome = await NoteTranscription.ProcessAsync(db, new FakeTranscriber(_ => throw new InvalidOperationException("boom")), PseudonymizationKit.Step(), job,
            new FakeTimeProvider(Now), NullLogger.Instance, Ct);

        outcome.Should().Be(TranscriptionOutcome.Error);
        var note = await db.Notes.AsNoTracking().SingleAsync(n => n.Id == job.NoteId, Ct);
        note.Status.Should().Be("Failed");
        note.FailureReason.Should().Be("transcription_error");
        note.StructureStatus.Should().BeNull();
        bytes.Should().OnlyContain(b => b == 0);
    }

    [Fact]
    public async Task Process_ZeroesDecodedSamplesAfterTranscribing()
    {
        await using var seed = await PatientSearchSeed.CreateAsync(fixture, Ct);
        var (db, job, _) = await QueuedJobAsync(seed);
        await using var _ = db;
        float[]? captured = null;

        await NoteTranscription.ProcessAsync(db, new FakeTranscriber(s => { captured = s; return "texto"; }), PseudonymizationKit.Step(), job,
            new FakeTimeProvider(Now), NullLogger.Instance, Ct);

        captured.Should().NotBeNull();
        captured!.Should().NotBeEmpty().And.OnlyContain(x => x == 0f);
    }

    [Fact]
    public async Task Process_WithSegmentsAndAReplacement_ResolvesEachMarkIntoATranscriptExcerpt()
    {
        // Arrange: a mark on the second sentence, one at its very start and one in silence.
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var (job, sessionStart) = await ScratchJobAsync(s);
        await using var db = s.CreateDbContext();
        var onName = await AddMarkAsync(db, job, 30000);
        var atStart = await AddMarkAsync(db, job, 1000);
        var silent = await AddMarkAsync(db, job, 120000);

        // Act
        var outcome = await NoteTranscription.ProcessAsync(db, SegmentedTranscriber(), NamingStep(), job,
            new FakeTimeProvider(Now.AddMinutes(2)), NullLogger.Instance, Ct);

        // Assert
        outcome.Should().Be(TranscriptionOutcome.Ready);
        var note = await db.Notes.AsNoTracking().SingleAsync(n => n.Id == job.NoteId, Ct);
        note.RawTranscript.Should().Be("Bom dia. [P1] ligou ontem.");
        var marks = await db.SessionMarks.AsNoTracking().Where(m => m.NoteId == job.NoteId).ToDictionaryAsync(m => m.Id, Ct);
        marks[silent].ExcerptRefId.Should().BeNull();
        var refs = await db.ExcerptRefs.AsNoTracking().Where(r => r.SourceId == job.NoteId).ToDictionaryAsync(r => r.Id, Ct);
        refs.Should().HaveCount(2);
        var quoted = new[] { (onName, "[P1] ligou ontem."), (atStart, "Bom dia.") };
        foreach (var (markId, quote) in quoted)
        {
            var reference = refs[marks[markId].ExcerptRefId!.Value];
            reference.SourceType.Should().Be("transcript");
            reference.Kind.Should().Be("exact");
            reference.SectionKey.Should().BeNull();
            reference.ProviderId.Should().Be(job.ProviderId);
            reference.DatedAt.Should().Be(sessionStart);
            reference.Quote.Should().Be(quote);
            note.RawTranscript![reference.OffsetStart!.Value..reference.OffsetEnd!.Value].Should().Be(quote);
        }
        refs.Values.Should().OnlyContain(r => !r.Quote!.Contains("Segredo") && !r.Quote.Contains("Joana"));
    }

    [Fact]
    public async Task Process_RunAgainForTheNote_ReplacesTheMarksReferences()
    {
        // Arrange: a first run resolved the mark; the note is processed again (one step: the patient's secret is read back with the same key).
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var (job, _) = await ScratchJobAsync(s);
        await using var db = s.CreateDbContext();
        var mark = await AddMarkAsync(db, job, 30000);
        var logger = new CapturingLogger<PseudonymizationStep>();
        var step = NamingStep(logger);
        await NoteTranscription.ProcessAsync(db, SegmentedTranscriber(), step, job, new FakeTimeProvider(Now), NullLogger.Instance, Ct);
        var first = (await db.SessionMarks.AsNoTracking().SingleAsync(m => m.Id == mark, Ct)).ExcerptRefId;
        await db.Notes.Where(n => n.Id == job.NoteId).ExecuteUpdateAsync(u => u.SetProperty(n => n.Status, "Processing"), Ct);
        var again = job with { Audio = new PcmAudio([1, 0, 2, 0], 4) };

        // Act
        await NoteTranscription.ProcessAsync(db, SegmentedTranscriber(), step, again, new FakeTimeProvider(Now), NullLogger.Instance, Ct);

        // Assert
        logger.Messages.Should().Equal(Enumerable.Repeat("Resolved 1 of 1 session marks for note " + job.NoteId, 2));
        var second = (await db.SessionMarks.AsNoTracking().SingleAsync(m => m.Id == mark, Ct)).ExcerptRefId;
        first.Should().NotBeNull();
        second.Should().NotBeNull();
        second!.Value.Should().NotBe(first!.Value);
        var refs = await db.ExcerptRefs.AsNoTracking().Where(r => r.SourceId == job.NoteId).ToListAsync(Ct);
        refs.Should().ContainSingle().Which.Id.Should().Be(second!.Value);
    }

    [Fact]
    public async Task Process_WhenTranscriptionOrPseudonymizationFails_LeavesTheMarksWithoutReferences()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var (job, _) = await ScratchJobAsync(s);
        var (otherJob, _) = await ScratchJobAsync(s);
        await using var db = s.CreateDbContext();
        await using var otherDb = s.CreateDbContext();
        await AddMarkAsync(db, job, 30000);
        await AddMarkAsync(otherDb, otherJob, 30000);

        // Act
        var transcription = await NoteTranscription.ProcessAsync(db, new FakeTranscriber(_ => throw new InvalidOperationException("boom")),
            NamingStep(), job, new FakeTimeProvider(Now), NullLogger.Instance, Ct);
        var pseudonymization = await NoteTranscription.ProcessAsync(otherDb, SegmentedTranscriber(),
            PseudonymizationKit.Step(new FakeThirdPartyDetector(fail: new FormatException())), otherJob, new FakeTimeProvider(Now),
            NullLogger.Instance, Ct);

        // Assert
        transcription.Should().Be(TranscriptionOutcome.Error);
        pseudonymization.Should().Be(TranscriptionOutcome.PseudonymizationFailed);
        var noteIds = new[] { job.NoteId, otherJob.NoteId };
        (await db.SessionMarks.AsNoTracking().Where(m => noteIds.Contains(m.NoteId)).ToListAsync(Ct))
            .Should().HaveCount(2).And.OnlyContain(m => m.ExcerptRefId == null);
        (await db.ExcerptRefs.AsNoTracking().AnyAsync(r => noteIds.Contains(r.SourceId), Ct)).Should().BeFalse();
    }

    // "  Bom dia." at 0–2 s, " Joana Segredo ligou ontem.  " at 25–30 s; ranges in the untrimmed text, as Whisper's are.
    private static FakeTranscriber SegmentedTranscriber() => FakeTranscriber.WithSegments(_ => new TranscriptionResult(
        "  Bom dia. Joana Segredo ligou ontem.  ", [new TranscriptSegment(0, 2000, 0, 10), new TranscriptSegment(25000, 30000, 10, 39)]));

    private static PseudonymizationStep NamingStep(CapturingLogger<PseudonymizationStep>? logger = null) =>
        PseudonymizationKit.Step(FakeThirdPartyDetector.Finding(("Joana Segredo", EntityKinds.Person)), logger: logger);

    // A live note in Processing on a scratch database (which carries the session-marks migration), in a session that
    // started 50 minutes ago; returns its job and that start.
    private static async Task<(TranscriptionJob Job, DateTimeOffset SessionStart)> ScratchJobAsync(RetentionScratch s)
    {
        var provider = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var recording = Guid.NewGuid();
        var note = await PseudonymizationScratch.ProcessingNoteAsync(s, provider, patient, Now, Ct, "VoiceLive", recording);
        var sessionStart = Now.AddMinutes(-50);
        var session = await s.AddSessionAsync(provider, patient, Now, Ct, actualStart: sessionStart);
        await s.ExecuteAsync("""UPDATE "Notes" SET "SessionId" = @s WHERE "Id" = @n""", Ct, ("s", session), ("n", note));
        var meta = new RecordingMeta(provider, patient, null, "DAP", "pt", sessionStart, "session", [RecordingSources.InPerson]);
        return (new TranscriptionJob(note, provider, "pt", new PcmAudio([1, 0, 2, 0], 4), recording, meta), sessionStart);
    }

    private static async Task<Guid> AddMarkAsync(AnamnysDbContext db, TranscriptionJob job, int atMs)
    {
        var id = Guid.NewGuid();
        db.SessionMarks.Add(new SessionMark
        {
            Id = id, ProviderId = job.ProviderId, NoteId = job.NoteId, RecordingId = job.RecordingId, AtMs = atMs, CreatedAt = Now,
        });
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        return id;
    }

    // Finalizes a real recording so the note and session exist as in production; returns the
    // job's backing bytes so the test can check they were zeroed.
    private static async Task<(AnamnysDbContext Db, TranscriptionJob Job, byte[] Bytes)> QueuedJobAsync(PatientSearchSeed seed)
    {
        var patient = await seed.AddPatientAsync("Ana", "Silva", cancellationToken: Ct);
        var db = seed.CreateDbContext();
        var buffers = new RecordingBuffers(new FakeTimeProvider(Now));
        var queue = new TranscriptionQueue();
        var id = Guid.NewGuid();
        buffers.Begin(id, new RecordingMeta(seed.ProviderId, patient, null, "DAP", "pt", Now.AddMinutes(-10), "session", [RecordingSources.InPerson]));
        buffers.Append(id, seed.ProviderId, 0, [1, 0, 2, 0]);
        await LiveRecordings.FinalizeAsync(db, buffers, queue, seed.ProviderId, id, Now, Ct, NullLogger.Instance);
        queue.Reader.TryRead(out var read).Should().BeTrue();
        var queued = read.Should().BeOfType<TranscriptionJob>().Subject;
        var bytes = new byte[] { 1, 0, 2, 0 };
        queued.Audio.Destroy();
        return (db, queued with { Audio = new PcmAudio(bytes, bytes.Length) }, bytes);
    }
}
