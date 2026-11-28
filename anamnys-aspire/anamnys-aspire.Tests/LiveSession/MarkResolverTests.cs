using System.Text;
using Anamnys.Server.LiveSession;
using Anamnys.Server.Pseudonymization;
using FluentAssertions;

namespace Anamnys.Tests.LiveSession;

// A session mark → a transcript passage (design/specs/2026-11-27-instrumented-room-design.md §3): the segments overlapping
// [AtMs − 20 s, AtMs + 5 s], mapped through the pseudonymisation replacements to the stored text, trimmed to whole words,
// cut to 200 characters keeping the end nearest AtMs. Pure: no database.
public class MarkResolverTests
{
    [Fact]
    public void MapOffset_NoReplacements_IsUnchanged()
    {
        // Arrange
        TextReplacement[] replacements = [];

        // Act
        var mapped = MarkResolver.MapOffset(7, replacements);

        // Assert
        mapped.Should().Be(7);
    }

    [Fact]
    public void MapOffset_BeforeAReplacement_IsUnchanged()
    {
        // Arrange
        TextReplacement[] replacements = [new(10, 15, 4)];

        // Act
        var mapped = MarkResolver.MapOffset(5, replacements);

        // Assert
        mapped.Should().Be(5);
    }

    [Fact]
    public void MapOffset_InsideAReplacement_MapsToTheStartOfItsToken()
    {
        // Arrange
        TextReplacement[] replacements = [new(10, 15, 4)];

        // Act + Assert
        MarkResolver.MapOffset(10, replacements).Should().Be(10);
        MarkResolver.MapOffset(12, replacements).Should().Be(10);
        MarkResolver.MapOffset(14, replacements).Should().Be(10);
    }

    [Fact]
    public void MapOffset_AfterAReplacement_ShiftsByTheLengthDifference()
    {
        // Arrange: five characters became a four-character token.
        TextReplacement[] replacements = [new(10, 15, 4)];

        // Act + Assert
        MarkResolver.MapOffset(15, replacements).Should().Be(14);
        MarkResolver.MapOffset(20, replacements).Should().Be(19);
    }

    [Fact]
    public void MapOffset_SeveralReplacements_AccumulatesTheShifts()
    {
        // Arrange: −1 at [2, 7), then −6 at [10, 20), then +2 at [30, 32).
        TextReplacement[] replacements = [new(2, 7, 4), new(10, 20, 4), new(30, 32, 4)];

        // Act + Assert
        MarkResolver.MapOffset(1, replacements).Should().Be(1);
        MarkResolver.MapOffset(8, replacements).Should().Be(7);
        MarkResolver.MapOffset(15, replacements).Should().Be(9);
        MarkResolver.MapOffset(25, replacements).Should().Be(18);
        MarkResolver.MapOffset(31, replacements).Should().Be(23);
        MarkResolver.MapOffset(40, replacements).Should().Be(35);
    }

    [Fact]
    public void Resolve_WindowClampedAtZero_TakesTheSegmentsFromTheStart()
    {
        // Arrange: a mark at 3 s looks back to 0 (not −17 s) and ahead to 8 s.
        var (text, segments) = Transcript((0, 2000, "Bom dia."), (2000, 6000, "Estou melhor."), (9000, 12000, "Depois."));

        // Act
        var passage = MarkResolver.Resolve(3000, segments, [], text);

        // Assert
        passage.Should().Be(new ResolvedPassage(0, 22, "Bom dia. Estou melhor."));
    }

    [Fact]
    public void Resolve_SegmentsOutsideTheWindow_AreLeftOut()
    {
        // Arrange: window [20 s, 45 s].
        var (text, segments) = Transcript(
            (0, 10000, "Antes."), (25000, 30000, "Dentro um."), (44000, 46000, "Dentro dois."), (46000, 50000, "Depois."));

        // Act
        var passage = MarkResolver.Resolve(40000, segments, [], text);

        // Assert
        passage!.Quote.Should().Be("Dentro um. Dentro dois.");
        text[passage.Start..passage.End].Should().Be(passage.Quote);
    }

    [Fact]
    public void Resolve_MarkAtTheEndOfTheAudio_IsClampedToTheLastSegment()
    {
        // Arrange: the audio ends at 60 s; the window would run to 64 s.
        var (text, segments) = Transcript((0, 10000, "Antes."), (35000, 41000, "Quase."), (50000, 60000, "Fim."));

        // Act
        var passage = MarkResolver.Resolve(60000, segments, [], text);

        // Assert
        passage!.Quote.Should().Be("Quase. Fim.");
        passage.End.Should().Be(text.Length);
    }

    [Fact]
    public void Resolve_NoSegmentInTheWindow_IsNull()
    {
        // Arrange: silence around 60 s.
        var (text, segments) = Transcript((0, 10000, "Bom dia."), (90000, 95000, "Depois."));

        // Act + Assert
        MarkResolver.Resolve(60000, segments, [], text).Should().BeNull();
        MarkResolver.Resolve(60000, [], [], text).Should().BeNull();
    }

    [Fact]
    public void Resolve_BlankMappedText_IsNull()
    {
        // Arrange: the only segment in the window covers the spaces between two sentences.
        const string text = "Bom dia.    Fim.";
        TranscriptSegment[] segments = [new(0, 1000, 0, 8), new(30000, 31000, 8, 12), new(90000, 91000, 12, 16)];

        // Act + Assert
        MarkResolver.Resolve(30000, segments, [], text).Should().BeNull();
    }

    [Fact]
    public void Resolve_RangeCutMidWord_IsTrimmedToWholeWords()
    {
        // Arrange: the segment's range starts inside "Paciente" and ends inside "insônia".
        const string text = "Paciente relata insônia há dias.";
        TranscriptSegment[] segments = [new(0, 5000, 3, 19)];

        // Act
        var passage = MarkResolver.Resolve(4000, segments, [], text);

        // Assert
        passage.Should().Be(new ResolvedPassage(9, 15, "relata"));
    }

    [Fact]
    public void Resolve_LongPassageWithTheMarkNearItsEnd_KeepsTheLast200Characters()
    {
        // Arrange: 20 s of speech, the mark at its end.
        var words = string.Join(' ', Enumerable.Range(1, 40).Select(i => $"palavra{i:00}"));
        var (text, segments) = Transcript((10000, 28000, words), (28000, 30000, "Agora isto."));

        // Act
        var passage = MarkResolver.Resolve(30000, segments, [], text);

        // Assert
        passage!.Quote.Length.Should().BeLessThanOrEqualTo(SessionMarkRules.MaxQuoteLength);
        passage.Quote.Should().EndWith("Agora isto.").And.StartWith("palavra");
        text[passage.Start - 1].Should().Be(' ');
        text[passage.Start..passage.End].Should().Be(passage.Quote);
    }

    [Fact]
    public void Resolve_LongPassageWithTheMarkNearItsStart_KeepsTheFirst200Characters()
    {
        // Arrange: a mark at 0.5 s, before a long stretch of speech.
        var words = string.Join(' ', Enumerable.Range(1, 40).Select(i => $"palavra{i:00}"));
        var (text, segments) = Transcript((0, 1000, "Começo."), (1000, 6000, words));

        // Act
        var passage = MarkResolver.Resolve(500, segments, [], text);

        // Assert
        passage!.Start.Should().Be(0);
        passage.Quote.Length.Should().BeLessThanOrEqualTo(SessionMarkRules.MaxQuoteLength);
        passage.Quote.Should().StartWith("Começo. palavra01").And.EndWith("palavra19");
        text[passage.End].Should().Be(' ');
        text[passage.Start..passage.End].Should().Be(passage.Quote);
    }

    [Fact]
    public void Resolve_ReplacementInsideTheWindow_QuotesTheTokenWithOffsetsIntoTheStoredText()
    {
        // Arrange: "Joana Segredo" (raw [9, 22)) became "[P1]" in the stored text.
        var (raw, segments) = Transcript((0, 2000, "Bom dia."), (25000, 30000, "Joana Segredo ligou ontem."));
        const string stored = "Bom dia. [P1] ligou ontem.";
        TextReplacement[] replacements = [new(9, 22, 4)];

        // Act
        var passage = MarkResolver.Resolve(30000, segments, replacements, stored);

        // Assert
        raw.Should().Be("Bom dia. Joana Segredo ligou ontem.");
        passage.Should().Be(new ResolvedPassage(9, stored.Length, "[P1] ligou ontem."));
        stored[passage!.Start..passage.End].Should().Be(passage.Quote);
    }

    [Fact]
    public void Resolve_SegmentBoundaryInsideAReplacement_KeepsTheWholeToken()
    {
        // Arrange: Whisper split "Joana | Segredo"; both halves became one token.
        const string raw = "Bom dia. Joana Segredo ligou.";
        const string stored = "Bom dia. [P1] ligou.";
        TranscriptSegment[] segments = [new(0, 3000, 0, 14), new(40000, 42000, 14, raw.Length)];
        TextReplacement[] replacements = [new(9, 22, 4)];

        // Act
        var first = MarkResolver.Resolve(2000, segments, replacements, stored);
        var second = MarkResolver.Resolve(42000, segments, replacements, stored);

        // Assert
        first.Should().Be(new ResolvedPassage(0, 13, "Bom dia. [P1]"));
        second.Should().Be(new ResolvedPassage(9, stored.Length, "[P1] ligou."));
    }

    // Joins the parts as Whisper's segments are joined (one space between), recording each one's range.
    internal static (string Text, List<TranscriptSegment> Segments) Transcript(params (int StartMs, int EndMs, string Text)[] parts)
    {
        var text = new StringBuilder();
        var segments = new List<TranscriptSegment>();
        foreach (var (startMs, endMs, part) in parts)
        {
            if (text.Length > 0)
            {
                text.Append(' ');
            }
            var start = text.Length;
            text.Append(part);
            segments.Add(new TranscriptSegment(startMs, endMs, start, text.Length));
        }
        return (text.ToString(), segments);
    }
}
