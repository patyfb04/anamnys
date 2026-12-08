using Anamnys.Server.LiveSession;
using Anamnys.Server.SpeechMarkers;
using FluentAssertions;

namespace Anamnys.Tests.SpeechMarkers;

// design/specs/2026-12-04-speech-markers-design.md §3: measures from the VAD intervals, the Whisper segments (words counted on
// the original transcript) and the optional activity timeline (100 ms slots, bit 0 provider, bit 1 patient).
public class SpeechMeasuresTests
{
    private const int SixMinutes = 360_000;
    private const byte Provider = ActivitySlots.Provider;
    private const byte Patient = ActivitySlots.Patient;
    private const byte Both = ActivitySlots.Provider | ActivitySlots.Patient;

    private static List<SpeechInterval> Speech(params (int Start, int End)[] intervals) =>
        intervals.Select(i => new SpeechInterval(i.Start, i.End)).ToList();

    // Six-second segments from start to end; words alternate between the given counts.
    private static List<WordSegment> Segments(int start, int end, params int[] words)
    {
        var segments = new List<WordSegment>();
        for (var (at, i) = (start, 0); at < end; at += 6000, i++)
        {
            segments.Add(new WordSegment(at, Math.Min(at + 6000, end), words[i % words.Length]));
        }
        return segments;
    }

    // A server-side timeline: each stretch [fromMs, toMs) gets the side bits plus the covered flag.
    private static byte[] Timeline(params (int FromMs, int ToMs, byte Bits)[] stretches)
    {
        var timeline = new byte[stretches.Max(s => s.ToMs) / ActivitySlots.SlotMs];
        foreach (var (from, to, bits) in stretches)
        {
            for (var slot = from / ActivitySlots.SlotMs; slot < to / ActivitySlots.SlotMs; slot++)
            {
                timeline[slot] = (byte)(bits | ActivitySlots.Covered);
            }
        }
        return timeline;
    }

    private static decimal? Value(SpeechMeasurement measurement, string kind) =>
        measurement.Measures.SingleOrDefault(m => m.Kind == kind)?.Value;

    [Theory]
    [InlineData(299_999, true)]
    [InlineData(300_000, false)]
    public void Compute_LessThanFiveMinutesOfSpeech_IsTooShortWithNoMeasures(int speechMs, bool tooShort)
    {
        // Arrange: the speech in two intervals with a long pause between them.
        var speech = Speech((0, 100_000), (120_000, 120_000 + speechMs - 100_000));

        // Act
        var measurement = SpeechMeasures.Compute(speech, Segments(0, 120_000 + speechMs - 100_000, 10), null, 8);

        // Assert
        measurement.TooShort.Should().Be(tooShort);
        if (tooShort)
        {
            measurement.Measures.Should().BeEmpty();
        }
        else
        {
            measurement.Measures.Should().NotBeEmpty();
        }
    }

    [Theory]
    [InlineData(8, 2, 20.0)]
    [InlineData(3, 3, 28.0)]
    public void Compute_Pauses_CountTheSilencesBetweenSpeechAtOrAboveTheThreshold(int thresholdSeconds, int count, double seconds)
    {
        // Arrange: 30 s of silence before the first word (not a pause), then gaps of 7.999 s, 8 s and 12 s, then silence to the end.
        var speech = Speech(
            (30_000, 130_000), (137_999, 237_999), (245_999, 345_999), (357_999, 400_000));

        // Act
        var measurement = SpeechMeasures.Compute(speech, Segments(30_000, 400_000, 10), null, thresholdSeconds);

        // Assert
        Value(measurement, SpeechMarkerKinds.LongPauseCount).Should().Be(count);
        Value(measurement, SpeechMarkerKinds.LongPauseSeconds).Should().Be((decimal)seconds);
    }

    [Fact]
    public void Compute_WithoutTimeline_WholeSessionRatesWithAttributionNoneAndNoShare()
    {
        // Arrange: six minutes of speech, segments of 10 and 20 words in turn (100 and 200 words per minute).
        var speech = Speech((0, SixMinutes));

        // Act
        var measurement = SpeechMeasures.Compute(speech, Segments(0, SixMinutes, 10, 20), null, 8);

        // Assert
        measurement.TooShort.Should().BeFalse();
        measurement.Attribution.Should().Be(SpeechAttribution.None);
        measurement.Measures.Select(m => m.Kind).Should().BeEquivalentTo(
            [SpeechMarkerKinds.LongPauseCount, SpeechMarkerKinds.LongPauseSeconds, SpeechMarkerKinds.SpeechRateWpm, SpeechMarkerKinds.SpeechRateVariation]);
        Value(measurement, SpeechMarkerKinds.SpeechRateWpm).Should().Be(150.0m);
        Value(measurement, SpeechMarkerKinds.SpeechRateVariation).Should().Be(0.333m);
        Value(measurement, SpeechMarkerKinds.LongPauseCount).Should().Be(0);
    }

    [Fact]
    public void Compute_RateUsesSpeechInsideTheSegmentsOnly()
    {
        // Arrange: a 2-minute silence inside the recording, covered by no segment, does not lower the rate.
        var speech = Speech((0, 180_000), (300_000, 480_000));
        var segments = Segments(0, 180_000, 15).Concat(Segments(300_000, 480_000, 15)).ToList();

        // Act
        var measurement = SpeechMeasures.Compute(speech, segments, null, 8);

        // Assert
        Value(measurement, SpeechMarkerKinds.SpeechRateWpm).Should().Be(150.0m);
        Value(measurement, SpeechMarkerKinds.SpeechRateVariation).Should().Be(0m);
        Value(measurement, SpeechMarkerKinds.LongPauseSeconds).Should().Be(120.0m);
    }

    [Fact]
    public void Compute_Variation_IgnoresSegmentsShorterThanThreeSeconds()
    {
        // Arrange: steady 6-second segments plus very fast 2.9-second ones.
        var speech = Speech((0, SixMinutes));
        var segments = Segments(0, 300_000, 15)
            .Concat(Enumerable.Range(0, 20).Select(i => new WordSegment(300_000 + i * 3000, 300_000 + i * 3000 + 2900, 30)))
            .ToList();

        // Act
        var measurement = SpeechMeasures.Compute(speech, segments, null, 8);

        // Assert
        Value(measurement, SpeechMarkerKinds.SpeechRateVariation).Should().Be(0m);
        Value(measurement, SpeechMarkerKinds.SpeechRateWpm).Should().BeGreaterThan(150m);
    }

    [Fact]
    public void Compute_WithAFullTimeline_ShareAndPatientRatesFromTheChannels()
    {
        // Arrange: the provider speaks for the first 2 minutes (30 words a segment), the patient for the next 4 (10 and 20).
        var speech = Speech((0, SixMinutes));
        var segments = Segments(0, 120_000, 30).Concat(Segments(120_000, SixMinutes, 10, 20)).ToList();
        var timeline = Timeline((0, 120_000, Provider), (120_000, SixMinutes, Patient));

        // Act
        var measurement = SpeechMeasures.Compute(speech, segments, timeline, 8);

        // Assert
        measurement.Attribution.Should().Be(SpeechAttribution.Channels);
        Value(measurement, SpeechMarkerKinds.PatientSpeechShare).Should().Be(0.667m);
        Value(measurement, SpeechMarkerKinds.SpeechRateWpm).Should().Be(150.0m);
        Value(measurement, SpeechMarkerKinds.SpeechRateVariation).Should().Be(0.333m);
    }

    [Fact]
    public void Compute_BothSlots_CountForEachSideButTheirSegmentsForNeithersRate()
    {
        // Arrange: provider 2 min, patient 2 min, both 2 min; the patient's own segments run at 100 words per minute.
        var speech = Speech((0, SixMinutes));
        var segments = Segments(0, 120_000, 30).Concat(Segments(120_000, 240_000, 10)).Concat(Segments(240_000, SixMinutes, 50)).ToList();
        var timeline = Timeline((0, 120_000, Provider), (120_000, 240_000, Patient), (240_000, SixMinutes, Both));

        // Act
        var measurement = SpeechMeasures.Compute(speech, segments, timeline, 8);

        // Assert
        Value(measurement, SpeechMarkerKinds.PatientSpeechShare).Should().Be(0.5m);
        Value(measurement, SpeechMarkerKinds.SpeechRateWpm).Should().Be(100.0m);
    }

    [Fact]
    public void Compute_ASegmentSplitEvenlyBetweenTheSides_BelongsToNeither()
    {
        // Arrange: the patient segments are all at 100 words per minute; one 6-second segment is half provider, half patient.
        var speech = Speech((0, SixMinutes));
        var segments = Segments(0, SixMinutes, 10);
        segments[30] = segments[30] with { Words = 60 };
        var timeline = Timeline((0, 183_000, Provider), (183_000, SixMinutes, Patient));

        // Act
        var measurement = SpeechMeasures.Compute(speech, segments, timeline, 8);

        // Assert
        Value(measurement, SpeechMarkerKinds.SpeechRateWpm).Should().Be(100.0m);
    }

    [Theory]
    [InlineData(248_400, SpeechAttribution.None)]
    [InlineData(252_000, SpeechAttribution.Channels)]
    public void Compute_TimelineCoveringLessThanSeventyPercentOfTheSpeech_IsStoredWithoutAttribution(int coveredMs, string attribution)
    {
        // Arrange: a switch of source: only the first stretch was recorded with a channel source (69 % or 70 % of the speech).
        var speech = Speech((0, SixMinutes));
        var timeline = Timeline((0, coveredMs, Patient));

        // Act
        var measurement = SpeechMeasures.Compute(speech, Segments(0, SixMinutes, 10, 20), timeline, 8);

        // Assert
        measurement.Attribution.Should().Be(attribution);
        if (attribution == SpeechAttribution.None)
        {
            Value(measurement, SpeechMarkerKinds.PatientSpeechShare).Should().BeNull();
            Value(measurement, SpeechMarkerKinds.SpeechRateWpm).Should().Be(150.0m);
        }
        else
        {
            Value(measurement, SpeechMarkerKinds.PatientSpeechShare).Should().Be(1.0m);
        }
    }

    [Fact]
    public void Compute_SpeechOutsideTheSegments_CountsForTheShareButNotForTheRate()
    {
        // Arrange: no segment at all is attributable, so no rate is produced.
        var speech = Speech((0, SixMinutes));
        var timeline = Timeline((0, SixMinutes, Both));

        // Act
        var measurement = SpeechMeasures.Compute(speech, Segments(0, SixMinutes, 10), timeline, 8);

        // Assert
        Value(measurement, SpeechMarkerKinds.PatientSpeechShare).Should().Be(0.5m);
        Value(measurement, SpeechMarkerKinds.SpeechRateWpm).Should().BeNull();
        Value(measurement, SpeechMarkerKinds.SpeechRateVariation).Should().BeNull();
    }

    [Fact]
    public void CountWords_OnTheOriginalTranscript_CountsEachSegmentsRange()
    {
        // Arrange: ranges as Whisper gives them; a name of two words that pseudonymisation would turn into one token.
        const string text = "Bom dia. Joana Segredo ligou ontem — ... ";
        var segments = new[] { new TranscriptSegment(0, 2000, 0, 8), new TranscriptSegment(25000, 30000, 8, text.Length) };

        // Act
        var words = SpeechMeasures.CountWords(text, segments);

        // Assert
        words.Should().Equal(new WordSegment(0, 2000, 2), new WordSegment(25000, 30000, 4));
    }
}
