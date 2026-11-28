using System.Text;
using System.Text.RegularExpressions;
using Whisper.net;

namespace Anamnys.Server.LiveSession;

public sealed partial class WhisperTranscriber(Func<CancellationToken, Task<WhisperFactory>> factory) : ITranscriber
{
    public WhisperTranscriber(WhisperModelProvider models) : this(models.GetFactoryAsync) { }

    public async Task<TranscriptionResult> TranscribeAsync(float[] samples, string language, CancellationToken ct)
    {
        var whisper = await factory(ct);
        await using var processor = whisper.CreateBuilder().WithLanguage(language).Build();
        var segments = new List<(string, TimeSpan, TimeSpan)>();
        await foreach (var segment in processor.ProcessAsync(samples, ct))
        {
            segments.Add((segment.Text, segment.Start, segment.End));
        }
        return Clean(segments);
    }

    // Drops a segment only when all of it is a marker; dictated text such as
    // "Sertralina (50 mg) à noite." is kept verbatim.
    internal static string CleanSegments(IEnumerable<string> segments) =>
        Clean(segments.Select(s => (s, TimeSpan.Zero, TimeSpan.Zero))).Text;

    // The cleaned text plus, for each kept segment, its time and its character range in that text (spec §3 of
    // design/specs/2026-11-27-instrumented-room-design.md).
    internal static TranscriptionResult Clean(IEnumerable<(string Text, TimeSpan Start, TimeSpan End)> segments)
    {
        var text = new StringBuilder();
        var kept = new List<TranscriptSegment>();
        foreach (var (segment, start, end) in segments)
        {
            if (NonSpeech().IsMatch(segment))
            {
                continue;
            }
            var from = text.Length;
            text.Append(segment);
            kept.Add(new TranscriptSegment((int)start.TotalMilliseconds, (int)end.TotalMilliseconds, from, text.Length));
        }
        return new TranscriptionResult(text.ToString(), kept).Trimmed();
    }

    // Whisper's markers for silence or noise, e.g. "[BLANK_AUDIO]", "(música)".
    [GeneratedRegex(@"^\s*[\[(][^\])]*[\])]\s*$")]
    private static partial Regex NonSpeech();
}
