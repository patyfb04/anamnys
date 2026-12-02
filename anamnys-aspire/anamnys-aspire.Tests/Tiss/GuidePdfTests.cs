using System.IO.Compression;
using Anamnys.Server.Tiss;
using FluentAssertions;
using UglyToad.PdfPig;

namespace Anamnys.Tests.Tiss;

// design/specs/2026-11-28-tiss-guides-design.md §3 "Batches": one filled SP/SADT guide PDF per guide (portals that only accept
// typing, or printing), zipped per batch.
public class GuidePdfTests
{
    static GuidePdfTests() => QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

    [Fact]
    public void Render_PhysiotherapyGuide_IsAPdfWithTheGuideFields()
    {
        // Arrange
        var batch = TissSamples.Physiotherapy();

        // Act
        var pdf = GuidePdf.Render(batch, batch.Guides[0]);

        // Assert
        pdf.Should().NotBeEmpty();
        using var document = PdfDocument.Open(pdf);
        var text = string.Join(" ", document.GetPages().Select(p => p.Text));
        text.Should().Contain("SP/SADT");
        text.Should().Contain("41");
        text.Should().Contain("998877665544");
        text.Should().Contain("Bruno Costa");
        text.Should().Contain("654321");
        text.Should().Contain("FISIO-778");
        text.Should().Contain("CREFITO");
        text.Should().Contain("50000160");
        text.Should().Contain("AUT123");
        text.Should().Contain("175,00");
        text.Should().Contain("03/11/2026");
    }

    [Fact]
    public void Zip_Batch_HoldsOnePdfPerGuideNamedByNumber()
    {
        // Arrange
        var batch = TissSamples.Physiotherapy();

        // Act
        var zip = GuidePdf.Zip(batch);

        // Assert
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        archive.Entries.Select(e => e.FullName).Should().Equal("guia-41.pdf", "guia-42.pdf");
        foreach (var entry in archive.Entries)
        {
            using var stream = entry.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            using var document = PdfDocument.Open(buffer.ToArray());
            document.NumberOfPages.Should().BeGreaterThan(0);
        }
    }
}
