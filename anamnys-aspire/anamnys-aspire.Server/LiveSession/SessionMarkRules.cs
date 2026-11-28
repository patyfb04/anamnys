namespace Anamnys.Server.LiveSession;

// design/specs/2026-11-27-instrumented-room-design.md §2 and §3.
public static class SessionMarkRules
{
    public const int MaxLabelLength = 80;
    public const int MaxMarksPerRecording = 50;
    public const int WindowBeforeMs = 20000;
    public const int WindowAfterMs = 5000;
    // One limit for every excerpt quote (chapter 25 §4).
    public const int MaxQuoteLength = Excerpts.ExcerptQueries.MaxQuoteLength;

    // Trimmed; empty becomes null; false when longer than the limit.
    public static bool TryNormalizeLabel(string? raw, out string? label)
    {
        label = string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
        return label is null || label.Length <= MaxLabelLength;
    }
}
