using Anamnys.Server.LiveSession;
using Anamnys.Server.SpeechMarkers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;

namespace Anamnys.Tests.LiveSession;

public class RecordingBuffersTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 10, 13, 0, 0, TimeSpan.Zero);
    private static readonly Guid Provider = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();

    private static RecordingMeta Meta(Guid provider) => new(provider, Guid.NewGuid(), null, "DAP", "pt", Start, "session", [RecordingSources.InPerson]);

    [Fact]
    public void Append_InOrder_AcceptsAndTake_ReturnsAllBytes()
    {
        var buffers = new RecordingBuffers(new FakeTimeProvider(Start));
        var id = Guid.NewGuid();
        buffers.Begin(id, Meta(Provider)).Should().Be(BeginStatus.Opened);

        buffers.Append(id, Provider, 0, [1, 2]).Should().Be(new ChunkResult(ChunkStatus.Accepted, 0));
        buffers.Append(id, Provider, 1, [3, 4]).Should().Be(new ChunkResult(ChunkStatus.Accepted, 1));
        var taken = buffers.Take(id, Provider);

        taken.Should().NotBeNull();
        taken!.Audio.Length.Should().Be(4);
        taken.Audio.ToSamples().Should().HaveCount(2);
        buffers.Take(id, Provider).Should().BeNull();
    }

    [Fact]
    public void Append_RepeatedSeq_IsDuplicateAndNotAppended()
    {
        var buffers = new RecordingBuffers(new FakeTimeProvider(Start));
        var id = Guid.NewGuid();
        buffers.Begin(id, Meta(Provider));
        buffers.Append(id, Provider, 0, [1, 2]);

        buffers.Append(id, Provider, 0, [1, 2]).Should().Be(new ChunkResult(ChunkStatus.Duplicate, 0));

        buffers.Take(id, Provider)!.Audio.Length.Should().Be(2);
    }

    [Fact]
    public void Append_SkippedSeq_IsGap()
    {
        var buffers = new RecordingBuffers(new FakeTimeProvider(Start));
        var id = Guid.NewGuid();
        buffers.Begin(id, Meta(Provider));

        buffers.Append(id, Provider, 1, [1, 2]).Should().Be(new ChunkResult(ChunkStatus.Gap, -1));
    }

    [Fact]
    public void Append_UnknownRecording_IsExpired()
    {
        var buffers = new RecordingBuffers(new FakeTimeProvider(Start));

        buffers.Append(Guid.NewGuid(), Provider, 0, [1, 2]).Status.Should().Be(ChunkStatus.Expired);
    }

    [Fact]
    public void OtherProvider_CannotBeginAppendPeekOrTake()
    {
        var buffers = new RecordingBuffers(new FakeTimeProvider(Start));
        var id = Guid.NewGuid();
        buffers.Begin(id, Meta(Provider));

        buffers.Begin(id, Meta(Other)).Should().Be(BeginStatus.Forbidden);
        buffers.Append(id, Other, 0, [1, 2]).Status.Should().Be(ChunkStatus.Forbidden);
        buffers.Peek(id, Other).Should().BeNull();
        buffers.Take(id, Other).Should().BeNull();
        buffers.Take(id, Provider).Should().NotBeNull();
    }

    [Fact]
    public void Begin_AgainBySameProvider_ResumesAndKeepsAudio()
    {
        var buffers = new RecordingBuffers(new FakeTimeProvider(Start));
        var id = Guid.NewGuid();
        buffers.Begin(id, Meta(Provider));
        buffers.Append(id, Provider, 0, [1, 2]);

        buffers.Begin(id, Meta(Provider)).Should().Be(BeginStatus.Resumed);

        buffers.Append(id, Provider, 1, [3, 4]).Status.Should().Be(ChunkStatus.Accepted);
    }

    [Fact]
    public void Append_BeyondMaxAudio_IsTooLong()
    {
        var buffers = new RecordingBuffers(new FakeTimeProvider(Start), maxAudioBytes: 4);
        var id = Guid.NewGuid();
        buffers.Begin(id, Meta(Provider));
        buffers.Append(id, Provider, 0, [1, 2, 3, 4]);

        buffers.Append(id, Provider, 1, [5, 6]).Should().Be(new ChunkResult(ChunkStatus.TooLong, 0));
    }

    [Fact]
    public void SweepExpired_After10IdleMinutes_DiscardsAndZeroes()
    {
        var clock = new FakeTimeProvider(Start);
        var buffers = new RecordingBuffers(clock);
        var idle = Guid.NewGuid();
        var active = Guid.NewGuid();
        var idleMeta = Meta(Provider);
        buffers.Begin(idle, idleMeta);
        buffers.Append(idle, Provider, 0, [7, 8]);
        var idleBytes = buffers.BackingBytes(idle)!;
        buffers.Begin(active, Meta(Provider));
        clock.Advance(TimeSpan.FromMinutes(9));
        buffers.Append(active, Provider, 0, [1, 2]);
        clock.Advance(TimeSpan.FromMinutes(2));

        buffers.SweepExpired().Should().Equal((idle, idleMeta));

        idleBytes.Should().OnlyContain(b => b == 0);
        buffers.BackingBytes(idle).Should().BeNull();
        buffers.Peek(idle, Provider).Should().BeNull();
        buffers.Peek(active, Provider).Should().NotBeNull();
    }

    [Fact]
    public void AppendActivity_InOrderBatches_TakeHandsOverTheCoveredSlotsAndClearsTheLiveCopy()
    {
        // Arrange
        var buffers = new RecordingBuffers(new FakeTimeProvider(Start));
        var id = Guid.NewGuid();
        buffers.Begin(id, Meta(Provider));

        // Act
        var first = buffers.AppendActivity(id, Provider, 0, [1, 2, 3]);
        var jump = buffers.AppendActivity(id, Provider, 5, [0xFE]);
        var live = buffers.ActivityBytes(id)!;
        var taken = buffers.Take(id, Provider);

        // Assert
        first.Should().Be(ActivityStatus.Accepted);
        jump.Should().Be(ActivityStatus.Accepted);
        taken!.Activity.Should().Equal(0x81, 0x82, 0x83, 0x00, 0x00, 0x82);
        live.Should().OnlyContain(b => b == 0);
    }

    [Fact]
    public void AppendActivity_OverlappingOrEarlierBatch_IsAGapAndChangesNothing()
    {
        // Arrange
        var buffers = new RecordingBuffers(new FakeTimeProvider(Start));
        var id = Guid.NewGuid();
        buffers.Begin(id, Meta(Provider));
        buffers.AppendActivity(id, Provider, 10, [1, 1]);

        // Act
        var repeated = buffers.AppendActivity(id, Provider, 10, [2, 2]);
        var overlapping = buffers.AppendActivity(id, Provider, 11, [2]);
        var earlier = buffers.AppendActivity(id, Provider, 0, [2]);
        var next = buffers.AppendActivity(id, Provider, 12, [2]);

        // Assert
        new[] { repeated, overlapping, earlier }.Should().OnlyContain(s => s == ActivityStatus.Gap);
        next.Should().Be(ActivityStatus.Accepted);
        buffers.Take(id, Provider)!.Activity![10..].Should().Equal(0x81, 0x81, 0x82);
    }

    [Fact]
    public void AppendActivity_BeyondFourHours_IsTooLong()
    {
        // Arrange
        var buffers = new RecordingBuffers(new FakeTimeProvider(Start));
        var id = Guid.NewGuid();
        buffers.Begin(id, Meta(Provider));

        // Act
        var last = buffers.AppendActivity(id, Provider, ActivitySlots.MaxSlots - 1, [1]);
        var beyond = buffers.AppendActivity(id, Provider, ActivitySlots.MaxSlots, [1]);

        // Assert
        last.Should().Be(ActivityStatus.Accepted);
        beyond.Should().Be(ActivityStatus.TooLong);
    }

    [Fact]
    public void AppendActivity_OtherProviderOrUnknownRecording_IsForbiddenOrExpired()
    {
        // Arrange
        var buffers = new RecordingBuffers(new FakeTimeProvider(Start));
        var id = Guid.NewGuid();
        buffers.Begin(id, Meta(Provider));

        // Act
        var foreign = buffers.AppendActivity(id, Other, 0, [1]);
        var unknown = buffers.AppendActivity(Guid.NewGuid(), Provider, 0, [1]);

        // Assert
        foreign.Should().Be(ActivityStatus.Forbidden);
        unknown.Should().Be(ActivityStatus.Expired);
        buffers.ActivityBytes(id).Should().BeNull();
    }

    [Fact]
    public void SweepExpired_IdleRecordingWithATimeline_ClearsTheTimelineWithTheAudio()
    {
        // Arrange
        var clock = new FakeTimeProvider(Start);
        var buffers = new RecordingBuffers(clock);
        var id = Guid.NewGuid();
        buffers.Begin(id, Meta(Provider));
        buffers.AppendActivity(id, Provider, 0, [1, 2, 3]);
        var live = buffers.ActivityBytes(id)!;
        clock.Advance(TimeSpan.FromMinutes(11));

        // Act
        buffers.SweepExpired();

        // Assert
        live.Should().OnlyContain(b => b == 0);
        buffers.ActivityBytes(id).Should().BeNull();
    }

    [Fact]
    public void Discard_TakenRecordingWithATimeline_ClearsIt()
    {
        // Arrange
        var buffers = new RecordingBuffers(new FakeTimeProvider(Start));
        var id = Guid.NewGuid();
        buffers.Begin(id, Meta(Provider));
        buffers.AppendActivity(id, Provider, 0, [1, 2]);
        var taken = buffers.Take(id, Provider)!;

        // Act
        taken.Discard();

        // Assert
        taken.Activity.Should().OnlyContain(b => b == 0);
    }
}
