using Anamnys.Server.SpeechMarkers;
using FluentAssertions;

namespace Anamnys.Tests.SpeechMarkers;

// design/specs/2026-12-04-speech-markers-design.md §3: energy VAD over 16 kHz samples, 30 ms frames, threshold from the
// recording's own noise floor (20th percentile of frame energy plus a margin), 300 ms hangover. Synthetic PCM only.
public class VoiceActivityTests
{
    private const int Rate = 16000;
    private const int Frame = VoiceActivity.FrameMs;

    // One stretch of the synthetic recording: a 220 Hz tone of the given amplitude over uniform noise of the given amplitude.
    // Bursty: the tone is on for the first 900 ms of every second of the stretch (speech-like: 90 % voiced, a dip each second).
    private sealed record Part(int Ms, float Tone, float Noise, bool Bursty = false);

    private static float[] Pcm(params Part[] parts)
    {
        var random = new Random(47);
        var samples = new List<float>();
        foreach (var part in parts)
        {
            var count = (int)((long)part.Ms * Rate / 1000);
            for (var i = 0; i < count; i++)
            {
                var on = !part.Bursty || i * 1000L / Rate % 1000 < 900;
                var tone = on ? part.Tone * MathF.Sin(2 * MathF.PI * 220 * samples.Count / Rate) : 0f;
                var noise = part.Noise * (float)(random.NextDouble() * 2 - 1);
                samples.Add(tone + noise);
            }
        }
        return [.. samples];
    }

    private static Part Silence(int ms) => new(ms, 0f, 0.0005f);

    private static Part Tone(int ms, float amplitude = 0.3f) => new(ms, amplitude, 0.0005f);

    [Fact]
    public void Detect_ToneBetweenSilences_ReturnsOneIntervalEndingAfterTheHangover()
    {
        // Arrange
        var samples = Pcm(Silence(2000), Tone(3000), Silence(3000));

        // Act
        var speech = VoiceActivity.Detect(samples);

        // Assert
        speech.Should().ContainSingle();
        speech[0].StartMs.Should().BeCloseTo(2000, Frame);
        speech[0].EndMs.Should().BeCloseTo(5000 + VoiceActivity.HangoverMs, Frame);
    }

    [Fact]
    public void Detect_GapShorterThanTheHangover_MergesAndALongerGap_Splits()
    {
        // Arrange: 200 ms of silence (inside the 300 ms hangover), then 600 ms (beyond it).
        var samples = Pcm(Tone(1000), Silence(200), Tone(1000), Silence(600), Tone(1000), Silence(1000));

        // Act
        var speech = VoiceActivity.Detect(samples);

        // Assert
        speech.Should().HaveCount(2);
        speech[0].StartMs.Should().BeCloseTo(0, Frame);
        speech[0].EndMs.Should().BeCloseTo(2200 + VoiceActivity.HangoverMs, Frame);
        speech[1].StartMs.Should().BeCloseTo(2800, Frame);
        speech[1].EndMs.Should().BeCloseTo(3800 + VoiceActivity.HangoverMs, Frame);
    }

    [Fact]
    public void Detect_SpeechUntilNearTheEnd_HangoverStopsAtTheEndOfTheAudio()
    {
        // Arrange
        var samples = Pcm(Silence(1000), Tone(1000), Silence(100));

        // Act
        var speech = VoiceActivity.Detect(samples);

        // Assert
        speech.Should().ContainSingle();
        speech[0].EndMs.Should().Be(2100);
    }

    [Fact]
    public void Detect_DigitalSilence_ReturnsNoSpeech()
    {
        // Arrange
        var samples = new float[3 * Rate];

        // Act
        var speech = VoiceActivity.Detect(samples);

        // Assert
        speech.Should().BeEmpty();
    }

    [Fact]
    public void Detect_LoudSteadyNoise_ThresholdFollowsTheRecordingsNoiseFloor()
    {
        // Arrange: background noise far above any fixed minimum, the tone well above the noise.
        var samples = Pcm(new Part(3000, 0f, 0.02f), new Part(1000, 0.3f, 0.02f), new Part(3000, 0f, 0.02f));

        // Act
        var speech = VoiceActivity.Detect(samples);

        // Assert
        speech.Should().ContainSingle();
        speech[0].StartMs.Should().BeCloseTo(3000, Frame);
        speech[0].EndMs.Should().BeCloseTo(4000 + VoiceActivity.HangoverMs, Frame);
    }

    [Fact]
    public void Detect_QuietToneOverNearSilence_IsSpeech()
    {
        // Arrange
        var samples = Pcm(Silence(2000), Tone(1000, 0.01f), Silence(2000));

        // Act
        var speech = VoiceActivity.Detect(samples);

        // Assert
        speech.Should().ContainSingle();
        speech[0].StartMs.Should().BeCloseTo(2000, Frame);
    }

    [Theory]
    [InlineData(3000, 5000, 3000)]
    [InlineData(1000, 7000, 8000)]
    public void Detect_FloorIsTheTwentiethPercentileOfTheOneSecondMinima(int quietMs, int mediumMs, int expectedStartMs)
    {
        // Arrange: quiet, then a medium level, then a loud tone (20 % of the recording). With 3 s of quiet the 20th percentile
        // of the per-second minima is the quiet level and the medium level is speech; with 1 s it is the medium level, which
        // is then background.
        var samples = Pcm(new Part(quietMs, 0f, 0.0005f), new Part(mediumMs, 0f, 0.01f), new Part(2000, 0.3f, 0.0005f));

        // Act
        var speech = VoiceActivity.Detect(samples);

        // Assert
        speech.Should().ContainSingle();
        speech[0].StartMs.Should().BeCloseTo(expectedStartMs, Frame);
        speech[0].EndMs.Should().Be(quietMs + mediumMs + 2000);
    }

    [Fact]
    public void Detect_DenseSpeechAtTwoLevels12DbApart_BothSidesAreSpeech()
    {
        // Arrange: 90 % voiced (900 ms on, 100 ms dip each second), a loud side and a side 12 dB quieter in alternating 10 s
        // stretches, as a mixed room recording. A percentile of all frames would sit on the quiet side and lose it.
        var loud = 0.3f;
        var quiet = loud / 4;
        var samples = Pcm(
            new Part(10_000, loud, 0.0005f, Bursty: true), new Part(10_000, quiet, 0.0005f, Bursty: true),
            new Part(10_000, loud, 0.0005f, Bursty: true), new Part(10_000, quiet, 0.0005f, Bursty: true),
            new Part(10_000, loud, 0.0005f, Bursty: true), new Part(10_000, quiet, 0.0005f, Bursty: true));

        // Act
        var speech = VoiceActivity.Detect(samples);

        // Assert: one interval over the whole recording (the 100 ms dips are inside the hangover), quiet stretches included.
        speech.Should().ContainSingle();
        speech[0].StartMs.Should().Be(0);
        speech[0].VoicedEndMs.Should().Be(59_900);
    }

    [Fact]
    public void Detect_NearDigitalSilenceWithClicks_TheTenSecondPauseSurvives()
    {
        // Arrange: speech, 10 s of near-digital silence (-100 dBFS, as after browser noise suppression) holding a 30 ms click
        // at -50 dBFS every second (straddling two frames) and one frame-aligned 30 ms click at -40 dBFS, then speech again.
        var samples = Pcm(new Part(2900, 0.3f, 0.00001f, Bursty: true), new Part(10_000, 0f, 0.00001f),
            new Part(2900, 0.3f, 0.00001f, Bursty: true));
        var ms = Rate / 1000;
        for (var at = 3015; at < 12_900; at += 1000)
        {
            Array.Fill(samples, MathF.Sqrt(1e-5f), at * ms, 30 * ms);
        }
        Array.Fill(samples, MathF.Sqrt(1e-4f), 7_500 * ms, Frame * ms);

        // Act
        var speech = VoiceActivity.Detect(samples);

        // Assert
        speech.Should().HaveCount(2);
        speech[0].VoicedEndMs.Should().Be(2900);
        speech[1].StartMs.Should().Be(12_900);
    }

    [Theory]
    [InlineData(8000, 1)]
    [InlineData(7990, 0)]
    public void DetectThenCompute_SilenceAtTheThreshold_CountsAsALongPause(int silenceMs, int count)
    {
        // Arrange: dense speech, a silence of the given length, dense speech again (each side ends and starts voiced).
        var samples = Pcm(new Part(159_900, 0.3f, 0.0005f, Bursty: true), Silence(silenceMs),
            new Part(159_900, 0.3f, 0.0005f, Bursty: true));
        var end = 159_900 * 2 + silenceMs;
        var segments = Enumerable.Range(0, end / 6000).Select(i => new WordSegment(i * 6000, (i + 1) * 6000, 10)).ToList();

        // Act
        var measurement = SpeechMeasures.Compute(VoiceActivity.Detect(samples), segments, null, pauseSeconds: 8);

        // Assert
        measurement.TooShort.Should().BeFalse();
        measurement.Measures.Single(m => m.Kind == SpeechMarkerKinds.LongPauseCount).Value.Should().Be(count);
        measurement.Measures.Single(m => m.Kind == SpeechMarkerKinds.LongPauseSeconds).Value
            .Should().Be(count == 1 ? silenceMs / 1000m : 0m);
    }
}
