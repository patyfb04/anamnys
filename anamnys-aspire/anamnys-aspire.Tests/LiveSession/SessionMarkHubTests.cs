using System.Text.Json;
using Anamnys.Server.Data;
using Anamnys.Server.LiveSession;
using Anamnys.Tests.Auth;
using Anamnys.Tests.Retention;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Anamnys.Tests.LiveSession;

[Collection(SharedAppHostCollection.Name)]
public class SessionMarkHubTests(SharedAppHostFixture fixture)
{
    private static readonly Uri ProviderBaseAddress = new("http://localhost:5273/");
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 14, 0, 0, TimeSpan.Zero);
    private const int OneSecond = 32000;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (RecordingBuffers Buffers, Guid Provider, Guid Recording) OpenRecording(string mode = LiveRecordings.SessionMode)
    {
        var buffers = new RecordingBuffers(new FakeTimeProvider(Now));
        var provider = Guid.NewGuid();
        var recording = Guid.NewGuid();
        buffers.Begin(recording, LiveRecordings.NewMeta(provider, Guid.NewGuid(), null, "DAP", "pt", mode, RecordingSources.InPerson, Now));
        return (buffers, provider, recording);
    }

    [Fact]
    public void Take_AfterChunksPauseAndMoreChunks_AtMsCountsOnlyTheBufferedAudio()
    {
        // Arrange
        var (buffers, provider, recording) = OpenRecording();
        buffers.Append(recording, provider, 0, new byte[OneSecond]);
        buffers.Append(recording, provider, 1, new byte[OneSecond / 2]);

        // Act: a pause sends no chunks, however long it lasts
        var beforePause = SessionMarkService.Take(buffers, provider, recording, null, Now);
        var afterPause = SessionMarkService.Take(buffers, provider, recording, null, Now.AddMinutes(10));
        buffers.Append(recording, provider, 2, new byte[OneSecond / 2]);
        var resumed = SessionMarkService.Take(buffers, provider, recording, null, Now.AddMinutes(10));

        // Assert
        beforePause.Should().BeEquivalentTo(new { Status = "ok", AtMs = 1500 });
        beforePause.MarkId.Should().NotBeNull();
        afterPause.AtMs.Should().Be(1500);
        resumed.AtMs.Should().Be(2000);
        afterPause.MarkId!.Value.Should().NotBe(beforePause.MarkId!.Value);
    }

    [Fact]
    public void Take_FiftyOneMarks_RefusesTheLast()
    {
        // Arrange
        var (buffers, provider, recording) = OpenRecording();

        // Act
        var acks = Enumerable.Range(0, SessionMarkRules.MaxMarksPerRecording + 1)
            .Select(_ => SessionMarkService.Take(buffers, provider, recording, null, Now)).ToList();

        // Assert
        acks.Take(SessionMarkRules.MaxMarksPerRecording).Should().OnlyContain(a => a.Status == "ok");
        acks[^1].Should().BeEquivalentTo(new MarkAck("too_many_marks"));
    }

    [Theory]
    [InlineData(80, "ok")]
    [InlineData(81, "invalid_label")]
    public void Take_LabelLength_IsLimitedAfterTrimming(int length, string expected)
    {
        // Arrange
        var (buffers, provider, recording) = OpenRecording();

        // Act
        var ack = SessionMarkService.Take(buffers, provider, recording, "  " + new string('a', length) + "  ", Now);

        // Assert
        ack.Status.Should().Be(expected);
        ack.MarkId.HasValue.Should().Be(expected == "ok");
    }

    [Fact]
    public void Take_BlankLabel_IsStoredAsNull()
    {
        // Arrange
        var (buffers, provider, recording) = OpenRecording();

        // Act
        SessionMarkService.Take(buffers, provider, recording, "   ", Now);
        var other = SessionMarkService.Take(buffers, provider, recording, "  Raiva ", Now);

        // Assert
        var marks = buffers.Take(recording, provider)!.Marks;
        marks.Select(m => m.Label).Should().Equal(null, "Raiva");
        other.Status.Should().Be("ok");
    }

    [Fact]
    public void Take_ForeignProviderUnknownRecordingAndDictation_AreRefused()
    {
        // Arrange
        var (buffers, provider, recording) = OpenRecording();
        var (dictations, dictationProvider, dictation) = OpenRecording(LiveRecordings.DictationMode);

        // Act
        var foreign = SessionMarkService.Take(buffers, Guid.NewGuid(), recording, null, Now);
        var unknown = SessionMarkService.Take(buffers, provider, Guid.NewGuid(), null, Now);
        var dictated = SessionMarkService.Take(dictations, dictationProvider, dictation, null, Now);

        // Assert
        foreign.Status.Should().Be("not_found");
        unknown.Status.Should().Be("not_recording");
        dictated.Status.Should().Be("not_recording");
    }

    [Fact]
    public void Take_ForeignRecordingAndDictationWithBadLabel_AnswerNotFoundAndNotRecording()
    {
        // Arrange
        var (buffers, provider, recording) = OpenRecording();
        var (dictations, dictationProvider, dictation) = OpenRecording(LiveRecordings.DictationMode);
        var badLabel = new string('a', 81);

        // Act
        var foreign = SessionMarkService.Take(buffers, Guid.NewGuid(), recording, badLabel, Now);
        var dictated = SessionMarkService.Take(dictations, dictationProvider, dictation, badLabel, Now);
        var own = SessionMarkService.Take(buffers, provider, recording, badLabel, Now);

        // Assert
        foreign.Status.Should().Be("not_found");
        dictated.Status.Should().Be("not_recording");
        own.Status.Should().Be("invalid_label");
    }

    [Fact]
    public void Relabel_OwnPendingMark_KeepsIdAndAtMsAndNormalizesTheLabel()
    {
        // Arrange
        var (buffers, provider, recording) = OpenRecording();
        buffers.Append(recording, provider, 0, new byte[OneSecond]);
        var mark = SessionMarkService.Take(buffers, provider, recording, "primeiro", Now);

        // Act
        var relabelled = SessionMarkService.Relabel(buffers, provider, recording, mark.MarkId!.Value, "  segundo ", Now);
        var cleared = SessionMarkService.Relabel(buffers, provider, recording, mark.MarkId.Value, " ", Now);

        // Assert
        relabelled.Should().BeEquivalentTo(new { Status = "ok", MarkId = mark.MarkId, AtMs = 1000 });
        cleared.Status.Should().Be("ok");
        buffers.Take(recording, provider)!.Marks.Single().Label.Should().BeNull();
    }

    [Fact]
    public void Relabel_ForeignUnknownMarkAndInvalidLabel_AreRefusedAndChangeNothing()
    {
        // Arrange
        var (buffers, provider, recording) = OpenRecording();
        var mark = SessionMarkService.Take(buffers, provider, recording, "original", Now).MarkId!.Value;

        // Act
        var foreign = SessionMarkService.Relabel(buffers, Guid.NewGuid(), recording, mark, "x", Now);
        var unknownMark = SessionMarkService.Relabel(buffers, provider, recording, Guid.NewGuid(), "x", Now);
        var unknownRecording = SessionMarkService.Relabel(buffers, provider, Guid.NewGuid(), mark, "x", Now);
        var tooLong = SessionMarkService.Relabel(buffers, provider, recording, mark, new string('a', 81), Now);

        // Assert
        foreign.Status.Should().Be("not_found");
        unknownMark.Status.Should().Be("not_found");
        unknownRecording.Status.Should().Be("not_recording");
        tooLong.Status.Should().Be("invalid_label");
        buffers.Take(recording, provider)!.Marks.Single().Label.Should().Be("original");
    }

    [Fact]
    public void Relabel_ForeignRecordingWithBadLabelAndDictation_AnswerNotFoundAndNotRecording()
    {
        // Arrange
        var (buffers, provider, recording) = OpenRecording();
        var mark = SessionMarkService.Take(buffers, provider, recording, null, Now).MarkId!.Value;
        var (dictations, dictationProvider, dictation) = OpenRecording(LiveRecordings.DictationMode);

        // Act
        var foreign = SessionMarkService.Relabel(buffers, Guid.NewGuid(), recording, mark, new string('a', 81), Now);
        var dictated = SessionMarkService.Relabel(dictations, dictationProvider, dictation, Guid.NewGuid(), "x", Now);

        // Assert
        foreign.Status.Should().Be("not_found");
        dictated.Status.Should().Be("not_recording");
    }

    [Fact]
    public void Relabel_AfterTheRecordingWasTaken_IsNotRecording()
    {
        // Arrange
        var (buffers, provider, recording) = OpenRecording();
        var mark = SessionMarkService.Take(buffers, provider, recording, null, Now).MarkId!.Value;
        var taken = buffers.Take(recording, provider)!;

        // Act
        var ack = SessionMarkService.Relabel(buffers, provider, recording, mark, "tarde", Now);
        taken.Discard();

        // Assert
        ack.Status.Should().Be("not_recording");
        taken.Marks.Should().BeEmpty();
    }

    [Fact]
    public async Task Finalize_AfterRelabel_WritesTheLastLabelWithoutAuditingIt()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var buffers = new RecordingBuffers(new FakeTimeProvider(Now));
        var recording = Guid.NewGuid();
        buffers.Begin(recording, LiveRecordings.NewMeta(provider, patient, null, "DAP", "pt", LiveRecordings.SessionMode, RecordingSources.InPerson, Now.AddMinutes(-5)));
        var mark = SessionMarkService.Take(buffers, provider, recording, "primeiro", Now).MarkId!.Value;
        SessionMarkService.Relabel(buffers, provider, recording, mark, "Rotulo-Final", Now);
        await using var db = s.CreateDbContext();

        // Act
        var finalized = await LiveRecordings.FinalizeAsync(db, buffers, new TranscriptionQueue(), provider, recording, Now, Ct, NullLogger.Instance);

        // Assert
        (await db.SessionMarks.AsNoTracking().SingleAsync(m => m.NoteId == finalized.NoteId, Ct)).Label.Should().Be("Rotulo-Final");
        var audit = await db.AuditEntries.AsNoTracking().Where(a => a.NoteId == finalized.NoteId).ToListAsync(Ct);
        audit.Should().NotContain(a => a.Action == "session_mark_relabelled");
        audit.Should().OnlyContain(a => a.NewValue == null || !a.NewValue.Contains("Rotulo"));
    }

    [Fact]
    public void Take_PendingMarksCountTowardsTheLimitEvenAfterRelabels()
    {
        // Arrange
        var (buffers, provider, recording) = OpenRecording();
        var first = SessionMarkService.Take(buffers, provider, recording, null, Now).MarkId!.Value;
        for (var i = 1; i < SessionMarkRules.MaxMarksPerRecording; i++)
        {
            SessionMarkService.Take(buffers, provider, recording, null, Now);
        }
        SessionMarkService.Relabel(buffers, provider, recording, first, "x", Now);

        // Act
        var ack = SessionMarkService.Take(buffers, provider, recording, null, Now);

        // Assert
        ack.Status.Should().Be("too_many_marks");
    }

    [Fact]
    public async Task Take_AfterFinalize_IsNotRecordingAndTheMarksWentWithTheNote()
    {
        // Arrange: a scratch database carries the SessionMarks table.
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var buffers = new RecordingBuffers(new FakeTimeProvider(Now));
        var recording = Guid.NewGuid();
        buffers.Begin(recording, LiveRecordings.NewMeta(provider, patient, null, "DAP", "pt", LiveRecordings.SessionMode, RecordingSources.InPerson, Now.AddMinutes(-5)));
        buffers.Append(recording, provider, 0, new byte[OneSecond]);
        var first = SessionMarkService.Take(buffers, provider, recording, "Momento difícil", Now);
        buffers.Append(recording, provider, 1, new byte[OneSecond]);
        var second = SessionMarkService.Take(buffers, provider, recording, null, Now);
        await using var db = s.CreateDbContext();

        // Act
        var finalized = await LiveRecordings.FinalizeAsync(db, buffers, new TranscriptionQueue(), provider, recording, Now, Ct, NullLogger.Instance);
        var late = SessionMarkService.Take(buffers, provider, recording, null, Now);

        // Assert
        late.Status.Should().Be("not_recording");
        var marks = await db.SessionMarks.AsNoTracking().Where(m => m.NoteId == finalized.NoteId).OrderBy(m => m.AtMs).ToListAsync(Ct);
        marks.Select(m => (m.Id, m.AtMs, m.Label, m.ProviderId, m.RecordingId)).Should().Equal(
            (first.MarkId!.Value, 1000, "Momento difícil", provider, recording),
            (second.MarkId!.Value, 2000, null, provider, recording));
        var audit = await db.AuditEntries.AsNoTracking()
            .Where(a => a.NoteId == finalized.NoteId && a.Action == "session_mark_created").ToListAsync(Ct);
        audit.Select(a => a.NewValue).Should().BeEquivalentTo([first.MarkId.ToString(), second.MarkId.ToString()]);
        audit.Should().OnlyContain(a => a.ActorId == provider && a.PreviousValue == null && a.FieldChanged != null && !a.FieldChanged.Contains("Momento"));
    }

    [Fact]
    public async Task Mark_OverTheHub_ReturnsTheAckForUnknownRecordingAndLongLabel()
    {
        // Arrange
        using var session = await BrowserSession.LoginAsync(
            ProviderBaseAddress, "/provider/", "provider", "dev.provider@anamnys.local", "DevProvider!2026", Ct);
        await using var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(ProviderBaseAddress, "/hubs/transcription"), o =>
                o.Headers["Cookie"] = string.Join("; ", session.Jar.Select(kv => $"{kv.Key}={kv.Value}")))
            .Build();
        await hub.StartAsync(Ct);

        // Act
        var unknown = await hub.InvokeAsync<JsonElement>("Mark", Guid.NewGuid(), "x", Ct);
        var tooLong = await hub.InvokeAsync<JsonElement>("Mark", Guid.NewGuid(), new string('a', 81), Ct);

        // Assert
        unknown.GetProperty("status").GetString().Should().Be("not_recording");
        unknown.GetProperty("markId").ValueKind.Should().Be(JsonValueKind.Null);
        tooLong.GetProperty("status").GetString().Should().Be("not_recording");
    }
}
