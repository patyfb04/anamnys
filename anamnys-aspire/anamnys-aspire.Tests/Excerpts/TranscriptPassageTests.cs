using Anamnys.Server.Data.Entities;
using Anamnys.Server.Excerpts;
using Anamnys.Tests.Retention;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Tests.Excerpts;

[Collection(SharedAppHostCollection.Name)]
public class TranscriptPassageTests(SharedAppHostFixture fixture)
{
    private const string Transcript = "Bom dia. [P1] ligou ontem.";
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 14, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(RetentionScratch Scratch, Guid Provider, Guid Note, Guid Excerpt)> SeedAsync(bool purged = false)
    {
        var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var note = await s.AddNoteAsync(provider, patient, Now, Ct, signedAt: purged ? Now : null);
        await s.ExecuteAsync(
            """UPDATE "Notes" SET "RawTranscript" = @t, "TranscriptPurgedAt" = @purged WHERE "Id" = @n""", Ct,
            ("t", purged ? DBNull.Value : (object)Transcript), ("purged", purged ? (object)Now.ToUniversalTime() : DBNull.Value), ("n", note));
        await using var db = s.CreateDbContext();
        var excerpt = Guid.NewGuid();
        db.ExcerptRefs.Add(new ExcerptRef
        {
            Id = excerpt, ProviderId = provider, SourceType = "transcript", SourceId = note, Kind = "exact",
            OffsetStart = 9, OffsetEnd = 26, Quote = "[P1] ligou ontem.", DatedAt = Now,
        });
        await db.SaveChangesAsync(Ct);
        return (s, provider, note, excerpt);
    }

    [Fact]
    public async Task GetPassageAsync_TranscriptReference_ReturnsTheTranscriptAndTheRange()
    {
        // Arrange
        var (s, provider, note, excerpt) = await SeedAsync();
        await using var _ = s;
        await using var db = s.CreateDbContext();

        // Act
        var passage = await ExcerptService.GetPassageAsync(db, provider, excerpt, Ct);

        // Assert
        passage.Should().NotBeNull();
        passage!.SourceType.Should().Be("transcript");
        passage.NoteId.Should().Be(note);
        passage.Quote.Should().Be("[P1] ligou ontem.");
        passage.SectionText.Should().Be(Transcript);
        (passage.Start, passage.End).Should().Be((9, 26));
        passage.Purged.Should().BeFalse();
    }

    [Fact]
    public async Task GetPassageAsync_PurgedTranscript_ReturnsOnlyTheStoredQuote()
    {
        // Arrange
        var (s, provider, _, excerpt) = await SeedAsync(purged: true);
        await using var _ = s;
        await using var db = s.CreateDbContext();

        // Act
        var passage = await ExcerptService.GetPassageAsync(db, provider, excerpt, Ct);

        // Assert
        passage.Should().NotBeNull();
        passage!.Purged.Should().BeTrue();
        passage.Quote.Should().Be("[P1] ligou ontem.");
        passage.SectionText.Should().BeNull();
        passage.Start.Should().BeNull();
    }

    [Fact]
    public async Task GetPassageAsync_TranscriptOfAnotherProviderOrUnknownId_IsNull()
    {
        // Arrange
        var (s, _, _, excerpt) = await SeedAsync();
        await using var _ = s;
        await using var db = s.CreateDbContext();

        // Act
        var foreign = await ExcerptService.GetPassageAsync(db, Guid.NewGuid(), excerpt, Ct);
        var unknown = await ExcerptService.GetPassageAsync(db, Guid.NewGuid(), Guid.NewGuid(), Ct);

        // Assert
        foreign.Should().BeNull();
        unknown.Should().BeNull();
    }
}
