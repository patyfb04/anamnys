using Anamnys.Server.Pseudonymization;

namespace Anamnys.Server.LiveSession;

// [Start, End) of the stored (pseudonymised) transcript and the text there.
public sealed record ResolvedPassage(int Start, int End, string Quote);

// A session mark → the transcript passage around it (design/specs/2026-11-27-instrumented-room-design.md §3). The
// segments' ranges are in the raw transcript; the replacements map them to the stored one. Positions only: the raw text
// is never needed here.
public static class MarkResolver
{
    // An offset inside a replaced range maps to the start of its token.
    public static int MapOffset(int rawOffset, IReadOnlyList<TextReplacement> replacements) =>
        Map(rawOffset, replacements, toTokenEnd: false);

    // Window [atMs − 20 s, atMs + 5 s] clamped to the audio; the overlapping segments' range mapped to the stored text,
    // trimmed to whole words, cut to 200 characters keeping the end nearest atMs. Null when no segment overlaps the
    // window (silence) or the mapped text is blank.
    public static ResolvedPassage? Resolve(int atMs, IReadOnlyList<TranscriptSegment> segments,
        IReadOnlyList<TextReplacement> replacements, string storedText)
    {
        if (segments.Count == 0)
        {
            return null;
        }
        var audioEnd = segments.Max(s => s.EndMs);
        var windowStart = Math.Max(0, atMs - SessionMarkRules.WindowBeforeMs);
        var windowEnd = Math.Min(audioEnd, atMs + SessionMarkRules.WindowAfterMs);
        var overlapping = segments.Where(s => s.StartMs < windowEnd && s.EndMs > windowStart).ToList();
        if (overlapping.Count == 0)
        {
            return null;
        }

        // A range end inside a replacement keeps the whole token (its start already maps to the token's start).
        var start = Math.Clamp(MapOffset(overlapping.Min(s => s.TextStart), replacements), 0, storedText.Length);
        var end = Math.Clamp(Map(overlapping.Max(s => s.TextEnd), replacements, toTokenEnd: true), start, storedText.Length);
        (start, end) = TrimToWords(storedText, start, end);
        if (end - start > SessionMarkRules.MaxQuoteLength)
        {
            var spokenFrom = Math.Max(windowStart, overlapping.Min(s => s.StartMs));
            var spokenTo = Math.Min(windowEnd, overlapping.Max(s => s.EndMs));
            var keepTail = atMs - spokenFrom >= spokenTo - atMs;
            var (cutStart, cutEnd) = keepTail
                ? TrimToWords(storedText, end - SessionMarkRules.MaxQuoteLength, end)
                : TrimToWords(storedText, start, start + SessionMarkRules.MaxQuoteLength);
            // One word longer than a quote: cut it as it is, never through a surrogate pair.
            (start, end) = cutEnd > cutStart
                ? (cutStart, cutEnd)
                : keepTail
                    ? (AfterSurrogate(storedText, end - SessionMarkRules.MaxQuoteLength), end)
                    : (start, BeforeSurrogate(storedText, start + SessionMarkRules.MaxQuoteLength));
        }
        if (end <= start || string.IsNullOrWhiteSpace(storedText[start..end]))
        {
            return null;
        }
        return new ResolvedPassage(start, end, storedText[start..end]);
    }

    private static int Map(int rawOffset, IReadOnlyList<TextReplacement> replacements, bool toTokenEnd)
    {
        var shift = 0;
        foreach (var r in replacements)
        {
            if (rawOffset < r.InputStart || (toTokenEnd && rawOffset == r.InputStart))
            {
                break;
            }
            if (rawOffset < r.InputEnd)
            {
                return r.InputStart + shift + (toTokenEnd ? r.OutputLength : 0);
            }
            shift += r.OutputLength - (r.InputEnd - r.InputStart);
        }
        return rawOffset + shift;
    }

    // Drops surrounding whitespace and any word cut at either edge.
    private static (int Start, int End) TrimToWords(string text, int start, int end)
    {
        if (start > 0 && !char.IsWhiteSpace(text[start - 1]))
        {
            while (start < end && !char.IsWhiteSpace(text[start]))
            {
                start++;
            }
        }
        if (end < text.Length && !char.IsWhiteSpace(text[end]))
        {
            while (end > start && !char.IsWhiteSpace(text[end - 1]))
            {
                end--;
            }
        }
        while (start < end && char.IsWhiteSpace(text[start]))
        {
            start++;
        }
        while (end > start && char.IsWhiteSpace(text[end - 1]))
        {
            end--;
        }
        return (start, end);
    }

    private static int AfterSurrogate(string text, int at) =>
        at > 0 && at < text.Length && char.IsLowSurrogate(text[at]) && char.IsHighSurrogate(text[at - 1]) ? at + 1 : at;

    private static int BeforeSurrogate(string text, int at) =>
        at > 0 && at < text.Length && char.IsLowSurrogate(text[at]) && char.IsHighSurrogate(text[at - 1]) ? at - 1 : at;
}
