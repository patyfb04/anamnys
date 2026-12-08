using Anamnys.Server.LiveSession;

namespace Anamnys.Server.SpeechMarkers;

// A stretch of speech in the recorded audio, in milliseconds from its start [StartMs, EndMs). EndMs includes the hangover;
// VoicedEndMs is where the last voiced audio ends (without the hangover), which is where a pause starts. Built by hand (tests),
// VoicedEndMs defaults to EndMs.
public sealed record SpeechInterval(int StartMs, int EndMs)
{
    public int VoicedEndMs { get; init; } = EndMs;

    public int Length => EndMs - StartMs;
}

// Energy voice-activity detection over the 16 kHz samples (design/specs/2026-12-04-speech-markers-design.md §3).
// - 30 ms frames of mean energy.
// - Noise floor by minimum statistics: the frames are split into 1 s windows, each window gives its lowest frame energy, and
//   the floor is the 20th percentile of those minima. Conversation has an inter-word dip in almost every second, so the
//   floor stays at the background even when most frames are voiced (a plain percentile of all frames would be speech).
// - A frame is active when its energy is above the floor raised by a 10 dB margin, never below an absolute -50 dBFS (so
//   near-digital silence with breaths and clicks is not speech).
// - Speech needs at least 2 consecutive active frames (60 ms): an isolated click does not break a pause.
// - The edges of each run are refined to the millisecond (1 ms blocks above the same threshold), so a measured silence is
//   the real silence and not a whole number of frames.
// - Runs closer than the 300 ms hangover are joined; each interval's EndMs is held 300 ms past its voiced end, clamped to
//   the audio length.
// Only the interval list leaves this class: the samples are read, never copied.
public static class VoiceActivity
{
    public const int FrameMs = 30;
    public const int WindowMs = 1000;
    public const int HangoverMs = 300;
    public const int MinActiveFrames = 2;
    public const double FloorPercentile = 0.20;
    public const double MarginDb = 10;
    public const double MinEnergy = 1e-5;

    public static IReadOnlyList<SpeechInterval> Detect(ReadOnlySpan<float> samples, int sampleRate = LiveSessionRules.SampleRate)
    {
        var frameSize = sampleRate * FrameMs / 1000;
        var frames = samples.Length / frameSize;
        if (frames == 0)
        {
            return [];
        }
        var energies = new double[frames];
        for (var f = 0; f < frames; f++)
        {
            energies[f] = Energy(samples.Slice(f * frameSize, frameSize));
        }
        var threshold = Math.Max(Floor(energies) * Math.Pow(10, MarginDb / 10), MinEnergy);
        var blockSize = sampleRate / 1000;
        var audioMs = (int)((long)samples.Length * 1000 / sampleRate);

        var intervals = new List<SpeechInterval>();
        int? start = null;
        var voicedEnd = 0;
        var f0 = 0;
        while (f0 < frames)
        {
            if (energies[f0] <= threshold)
            {
                f0++;
                continue;
            }
            var f1 = f0;
            while (f1 + 1 < frames && energies[f1 + 1] > threshold)
            {
                f1++;
            }
            if (f1 - f0 + 1 >= MinActiveFrames)
            {
                var runStart = RefineStart(samples, f0, frameSize, blockSize, threshold);
                var runEnd = RefineEnd(samples, f1, frameSize, blockSize, threshold);
                if (start is not null && runStart - voicedEnd > HangoverMs)
                {
                    intervals.Add(Interval(start.Value, voicedEnd, audioMs));
                    start = null;
                }
                start ??= runStart;
                voicedEnd = runEnd;
            }
            f0 = f1 + 1;
        }
        if (start is not null)
        {
            intervals.Add(Interval(start.Value, voicedEnd, audioMs));
        }
        return intervals;
    }

    private static SpeechInterval Interval(int start, int voicedEnd, int audioMs) =>
        new(start, Math.Min(voicedEnd + HangoverMs, audioMs)) { VoicedEndMs = voicedEnd };

    // The 20th percentile of the per-window minimum frame energies (1 s windows; a last, shorter window counts too).
    private static double Floor(double[] energies)
    {
        var windowFrames = WindowMs / FrameMs;
        var minima = new double[(energies.Length + windowFrames - 1) / windowFrames];
        for (var w = 0; w < minima.Length; w++)
        {
            var min = double.MaxValue;
            for (var f = w * windowFrames; f < Math.Min((w + 1) * windowFrames, energies.Length); f++)
            {
                min = Math.Min(min, energies[f]);
            }
            minima[w] = min;
        }
        Array.Sort(minima);
        return minima[(int)(FloorPercentile * (minima.Length - 1))];
    }

    // The first millisecond of the frame whose 1 ms block is above the threshold.
    private static int RefineStart(ReadOnlySpan<float> samples, int frame, int frameSize, int blockSize, double threshold)
    {
        for (var b = 0; b < FrameMs; b++)
        {
            if (Energy(samples.Slice(frame * frameSize + b * blockSize, blockSize)) > threshold)
            {
                return frame * FrameMs + b;
            }
        }
        return frame * FrameMs;
    }

    // The end of the frame's last 1 ms block above the threshold.
    private static int RefineEnd(ReadOnlySpan<float> samples, int frame, int frameSize, int blockSize, double threshold)
    {
        for (var b = FrameMs - 1; b >= 0; b--)
        {
            if (Energy(samples.Slice(frame * frameSize + b * blockSize, blockSize)) > threshold)
            {
                return frame * FrameMs + b + 1;
            }
        }
        return (frame + 1) * FrameMs;
    }

    private static double Energy(ReadOnlySpan<float> block)
    {
        var sum = 0.0;
        foreach (var x in block)
        {
            sum += (double)x * x;
        }
        return sum / block.Length;
    }
}
