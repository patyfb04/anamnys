namespace Anamnys.Server.LiveSession;

// PCM samples in [-1, 1] at 16 kHz mono → plain text. In-process only (CLAUDE.md, HIPAA constraints).
public interface ITranscriber
{
    Task<TranscriptionResult> TranscribeAsync(float[] samples, string language, CancellationToken ct);
}

// One kept Whisper segment: its audio time and its character range [TextStart, TextEnd) in the transcript text
// (design/specs/2026-11-27-instrumented-room-design.md §3). Positions only.
public sealed record TranscriptSegment(int StartMs, int EndMs, int TextStart, int TextEnd);

// The text never appears in ToString (it is the raw, pre-pseudonymisation transcript).
public sealed record TranscriptionResult(string Text, IReadOnlyList<TranscriptSegment> Segments)
{
    // The text trimmed, each range moved by the leading trim and kept within the text; segments left empty are dropped.
    public TranscriptionResult Trimmed()
    {
        var lead = Text.Length - Text.TrimStart().Length;
        var text = Text.Trim();
        var segments = Segments
            .Select(s => s with
            {
                TextStart = Math.Clamp(s.TextStart - lead, 0, text.Length),
                TextEnd = Math.Clamp(s.TextEnd - lead, 0, text.Length),
            })
            .Where(s => s.TextEnd > s.TextStart)
            .ToList();
        return new TranscriptionResult(text, segments);
    }

    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"Length = {Text.Length}, Segments = {Segments.Count}");
        return true;
    }
}
