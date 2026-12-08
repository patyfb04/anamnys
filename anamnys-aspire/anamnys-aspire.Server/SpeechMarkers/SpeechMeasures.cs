using Anamnys.Server.LiveSession;

namespace Anamnys.Server.SpeechMarkers;

// A Whisper segment reduced to numbers: its audio time and the words of its text range.
public sealed record WordSegment(int StartMs, int EndMs, int Words);

public sealed record SpeechMeasure(string Kind, decimal Value);

// TooShort: less than five minutes of speech, no measures. Attribution: channels when the activity timeline covers at least
// 70 % of the speech, otherwise none.
public sealed record SpeechMeasurement(bool TooShort, string Attribution, IReadOnlyList<SpeechMeasure> Measures);

// The measures of one recording (design/specs/2026-12-04-speech-markers-design.md §3), pure: VAD intervals + word segments +
// optional activity timeline (one byte per 100 ms slot: ActivitySlots bits, Covered set where the browser sent the slot).
// Pauses are the silences between two stretches of speech, from the voiced end of one (without the VAD hangover) to the start
// of the next (the silence before the first word and after the last is not a pause). A rate is the words of a set of segments per minute of VAD speech inside those segments; the variation is the
// coefficient of variation (population) of the per-segment rate, words per minute of the segment's span, over the
// segments of at least 3 s. With channels, a segment is the patient's (or the provider's) when that side alone is active in
// more than half of its span; the speaking time of a side is its active slots (alone or both) inside VAD speech.
public static class SpeechMeasures
{
    public const int MinSpeechMs = 5 * 60 * 1000;
    public const int MinVariationSegmentMs = 3000;
    public const double MinChannelCoverage = 0.70;

    public static SpeechMeasurement Compute(
        IReadOnlyList<SpeechInterval> speech, IReadOnlyList<WordSegment> segments, byte[]? timeline, int pauseSeconds)
    {
        var speechMs = speech.Sum(s => (long)s.Length);
        if (speechMs < MinSpeechMs)
        {
            return new SpeechMeasurement(true, SpeechAttribution.None, []);
        }

        var measures = new List<SpeechMeasure>();
        var thresholdMs = pauseSeconds * 1000L;
        var pauses = speech.Zip(speech.Skip(1), (a, b) => (long)b.StartMs - a.VoicedEndMs).Where(gap => gap >= thresholdMs).ToList();
        measures.Add(new SpeechMeasure(SpeechMarkerKinds.LongPauseCount, pauses.Count));
        measures.Add(new SpeechMeasure(SpeechMarkerKinds.LongPauseSeconds, Math.Round(pauses.Sum() / 1000m, 1)));

        var shares = timeline is null ? default : Shares(speech, timeline);
        var channels = timeline is not null && shares.Covered >= MinChannelCoverage * speechMs;
        IReadOnlyList<WordSegment> rated = segments;
        if (channels)
        {
            if (shares.Patient + shares.Provider > 0)
            {
                measures.Add(new SpeechMeasure(SpeechMarkerKinds.PatientSpeechShare,
                    Math.Round((decimal)shares.Patient / (shares.Patient + shares.Provider), 3)));
            }
            rated = segments.Where(s => SideOf(s, timeline!) == ActivitySlots.Patient).ToList();
        }

        var ratedSpeechMs = rated.Sum(s => SpeechWithin(speech, s.StartMs, s.EndMs));
        if (ratedSpeechMs > 0)
        {
            measures.Add(new SpeechMeasure(SpeechMarkerKinds.SpeechRateWpm,
                Math.Round(rated.Sum(s => (decimal)s.Words) * 60_000m / ratedSpeechMs, 1)));
        }
        var rates = rated.Where(s => s.EndMs - s.StartMs >= MinVariationSegmentMs)
            .Select(s => s.Words * 60_000.0 / (s.EndMs - s.StartMs))
            .ToList();
        if (rates.Count >= 2 && rates.Average() > 0)
        {
            var mean = rates.Average();
            var deviation = Math.Sqrt(rates.Sum(r => (r - mean) * (r - mean)) / rates.Count);
            measures.Add(new SpeechMeasure(SpeechMarkerKinds.SpeechRateVariation, Math.Round((decimal)(deviation / mean), 3)));
        }

        return new SpeechMeasurement(false, channels ? SpeechAttribution.Channels : SpeechAttribution.None, measures);
    }

    // The word count of each segment's range of the transcript (the original Whisper text, before pseudonymisation).
    public static IReadOnlyList<WordSegment> CountWords(string text, IReadOnlyList<TranscriptSegment> segments) =>
        segments
            .Select(s =>
            {
                var from = Math.Clamp(s.TextStart, 0, text.Length);
                var to = Math.Clamp(s.TextEnd, from, text.Length);
                return new WordSegment(s.StartMs, s.EndMs, CountWords(text.AsSpan(from, to - from)));
            })
            .ToList();

    // A word: a run of non-blank characters holding at least one letter or digit (punctuation alone is not a word).
    public static int CountWords(ReadOnlySpan<char> text)
    {
        var words = 0;
        var inToken = false;
        var hasLetter = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                words += inToken && hasLetter ? 1 : 0;
                inToken = hasLetter = false;
                continue;
            }
            inToken = true;
            hasLetter |= char.IsLetterOrDigit(c);
        }
        return words + (inToken && hasLetter ? 1 : 0);
    }

    // Milliseconds of VAD speech inside [start, end).
    private static long SpeechWithin(IReadOnlyList<SpeechInterval> speech, int start, int end)
    {
        var total = 0L;
        foreach (var s in speech)
        {
            if (s.StartMs >= end)
            {
                break;
            }
            total += Math.Max(0, Math.Min(end, s.EndMs) - Math.Max(start, s.StartMs));
        }
        return total;
    }

    private readonly record struct ShareTotals(long Covered, long Provider, long Patient);

    // Speech inside covered slots, and inside each side's active slots.
    private static ShareTotals Shares(IReadOnlyList<SpeechInterval> speech, byte[] timeline)
    {
        long covered = 0, provider = 0, patient = 0;
        foreach (var s in speech)
        {
            ForEachSlot(s.StartMs, s.EndMs, timeline, (bits, ms) =>
            {
                if ((bits & ActivitySlots.Covered) == 0)
                {
                    return;
                }
                covered += ms;
                provider += (bits & ActivitySlots.Provider) != 0 ? ms : 0;
                patient += (bits & ActivitySlots.Patient) != 0 ? ms : 0;
            });
        }
        return new ShareTotals(covered, provider, patient);
    }

    // Patient or Provider when that side alone is active (and covered) in more than half of the segment's span, else 0.
    private static int SideOf(WordSegment segment, byte[] timeline)
    {
        long provider = 0, patient = 0;
        ForEachSlot(segment.StartMs, segment.EndMs, timeline, (bits, ms) =>
        {
            if ((bits & ActivitySlots.Covered) == 0)
            {
                return;
            }
            switch (bits & (ActivitySlots.Provider | ActivitySlots.Patient))
            {
                case ActivitySlots.Provider:
                    provider += ms;
                    break;
                case ActivitySlots.Patient:
                    patient += ms;
                    break;
            }
        });
        var span = (long)segment.EndMs - segment.StartMs;
        return patient * 2 > span ? ActivitySlots.Patient : provider * 2 > span ? ActivitySlots.Provider : 0;
    }

    // Each slot overlapping [start, end) with the milliseconds of the overlap; slots past the timeline are uncovered (0).
    private static void ForEachSlot(int start, int end, byte[] timeline, Action<int, long> visit)
    {
        if (end <= start)
        {
            return;
        }
        for (var slot = start / ActivitySlots.SlotMs; slot * ActivitySlots.SlotMs < end; slot++)
        {
            var from = Math.Max(start, slot * ActivitySlots.SlotMs);
            var to = Math.Min(end, (slot + 1) * ActivitySlots.SlotMs);
            visit(slot < timeline.Length ? timeline[slot] : 0, to - from);
        }
    }
}
