using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Anamnys.Server.Analysis;
using Anamnys.Server.Data.Entities;
using Anamnys.Server.Documents;
using Anamnys.Server.Dossiers;
using Anamnys.Server.Exports;
using Anamnys.Server.Integrity;
using Anamnys.Server.Notes;
using Anamnys.Server.Sharing;
using Anamnys.Tests.Sharing;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using QuestPDF.Infrastructure;
using static Anamnys.Tests.Integrity.IntegrityTestData;

namespace Anamnys.Tests.Exports;

// F-28 proof (design/specs/2026-11-19-transcript-source-design.md §1 "Proof", §5): the signed note is the official record
// and the only thing that leaves; a marker stored in the transcript (Notes.RawTranscript) of a signed note never appears in
// the note PDF, the dossier ZIP, the account export ZIP, a shared document or record search results; and the types those
// outputs are built from have no transcript field.
[Collection(SharedAppHostCollection.Name)]
public class TranscriptNeverLeavesTests(SharedAppHostFixture fixture)
{
    // One word (letters and digits), so the record search can look for it.
    private const string Marker = "Transcrimarcador7q4z";
    private const string SectionWord = "ansiedade";
    private static readonly DateTimeOffset SignedAt = ShareScratch.Now.AddDays(-1);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    static TranscriptNeverLeavesTests() => QuestPDF.Settings.License = LicenseType.Community;

    private sealed record Scenario(ShareScratch Share, Guid Note) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Share.DisposeAsync();
    }

    // A provider, a patient, a signed and shared clinical document, and a signed note whose transcript holds the marker
    // (as written by the live session, before signing) while its sections hold an ordinary word.
    private async Task<Scenario> SeedAsync()
    {
        var share = await ShareScratch.CreateAsync(fixture, Ct);
        var note = await AddReadyNoteAsync(share.Db, share.Provider, share.Patient, Ct);
        await share.Db.ExecuteAsync(
            """
            UPDATE "Notes" SET "RawTranscript" = 'Paciente disse ' || @m || ' na sessão.' WHERE "Id" = @n;
            UPDATE "NoteSections" SET "Content" = 'Paciente relata ' || @w || ' no trabalho.' WHERE "NoteId" = @n AND "Key" = 'data';
            """, Ct, ("m", Marker), ("w", SectionWord), ("n", note));
        await using (var db = share.Db.CreateDbContext())
        {
            (await NoteEditing.SignAsync(db, share.Provider, note, SignedAt, Ct)).Should().Be(SignOutcome.Signed);
        }
        (await share.Db.CountAsync("""SELECT count(*) FROM "Notes" WHERE "Id" = @n AND "RawTranscript" LIKE '%' || @m || '%'""", Ct,
            ("n", note), ("m", Marker))).Should().Be(1, "the transcript must still hold the marker for the proof to mean anything");
        // The shared document is made from the marked note ("documento a partir da nota"): the closest path a transcript
        // could take into a share.
        await share.Db.ExecuteAsync("""UPDATE "ClinicalDocuments" SET "NoteId" = @n WHERE "Id" = @d""", Ct, ("n", note), ("d", share.Document));
        return new Scenario(share, note);
    }

    private static bool IsPdf(string name) => name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);

    // The text a reader sees, extracted with PdfPig (QuestPDF compresses the content streams and writes subset glyphs, so
    // the raw bytes say nothing). Spaces are not reliable in extracted text: compared without them.
    private static string PdfText(byte[] pdf)
    {
        using var document = UglyToad.PdfPig.PdfDocument.Open(pdf);
        return string.Concat(document.GetPages().Select(p => p.Text)).Replace(" ", "");
    }

    // A PDF by its extracted text, anything else by its bytes in the encodings a text file could use.
    private static void ShouldNotCarryMarker(byte[] bytes, string name)
    {
        if (IsPdf(name))
        {
            PdfText(bytes).Should().NotContainEquivalentOf(Marker, name);
            return;
        }
        Encoding.UTF8.GetString(bytes).Should().NotContainEquivalentOf(Marker, name);
        Encoding.Latin1.GetString(bytes).Should().NotContainEquivalentOf(Marker, name);
        Encoding.Unicode.GetString(bytes).Should().NotContainEquivalentOf(Marker, name);
    }

    private static async Task<Dictionary<string, byte[]>> EntriesAsync(MemoryStream zip)
    {
        zip.Position = 0;
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read);
        var entries = new Dictionary<string, byte[]>();
        foreach (var entry in archive.Entries)
        {
            await using var stream = entry.Open();
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, Ct);
            entries[entry.FullName] = buffer.ToArray();
        }
        return entries;
    }

    [Fact]
    public async Task NotePdf_DoesNotCarryTheTranscript()
    {
        // Arrange
        await using var s = await SeedAsync();
        await using var db = s.Share.Db.CreateDbContext();

        // Act: the real export path, with the transcript still on the note.
        var result = await NoteExport.ExportAsync(db, s.Share.Store, s.Share.Provider, s.Note, ShareScratch.Now, Ct);
        var note = await db.Notes.AsNoTracking().SingleAsync(n => n.Id == s.Note, Ct);

        // Assert: the stored PDF reads the section, never the transcript.
        result.Outcome.Should().Be(ExportOutcome.Ok);
        note.RawTranscript.Should().Contain(Marker);
        var text = PdfText(s.Share.Store.Objects[$"notes/{s.Share.Provider}/{s.Note}.pdf"]);
        text.Should().Contain(SectionWord);
        text.Should().NotContainEquivalentOf(Marker);
    }

    [Fact]
    public async Task DossierZip_DoesNotCarryTheTranscript()
    {
        // Arrange
        await using var s = await SeedAsync();
        await using var db = s.Share.Db.CreateDbContext();
        (await IntegrityAnchoring.AnchorAsync(db, s.Share.Provider, Tsa, Ct)).Should().NotBeNull();
        var request = new DossierRequest(Guid.NewGuid(), 1, s.Share.Provider, s.Share.Patient, "other", "Pedido", null, null, ShareScratch.Now);
        var inputs = new List<object>();
        using var zip = new MemoryStream();

        // Act
        await DossierBuilder.BuildAsync(db, s.Share.Store, Tsa, request, zip, inputs.Add, Ct);
        var entries = await EntriesAsync(zip);

        // Assert: the note is in the dossier (by its sections), the transcript is not.
        entries.Should().NotBeEmpty();
        entries.Where(e => IsPdf(e.Key)).Should().Contain(e => PdfText(e.Value).Contains(SectionWord), "the note's PDF is in the dossier");
        foreach (var (name, bytes) in entries)
        {
            ShouldNotCarryMarker(bytes, name);
        }
        JsonSerializer.Serialize(inputs).Should().NotContainEquivalentOf(Marker);
        JsonSerializer.Serialize(inputs.OfType<DossierPdfModel>().Single()).Should().NotContainEquivalentOf(Marker);
        var data = await DossierData.LoadAsync(db, Tsa, request, Ct);
        data.Notes.Should().ContainSingle(n => n.Id == s.Note);
        JsonSerializer.Serialize(data.SectionsByNote[s.Note].Select(x => x.Content)).Should().Contain(SectionWord).And.NotContainEquivalentOf(Marker);
        JsonSerializer.Serialize(data.Notes).Should().NotContainEquivalentOf(Marker);
    }

    [Fact]
    public async Task AccountExportZip_DoesNotCarryTheTranscript()
    {
        // Arrange
        await using var s = await SeedAsync();
        await using var db = s.Share.Db.CreateDbContext();
        var builder = new AccountExportBuilder(db, s.Share.Store, new FakeTimeProvider(ShareScratch.Now));
        using var zip = new MemoryStream();

        // Act
        await builder.BuildAsync(s.Share.Provider, zip, Ct);
        var entries = await EntriesAsync(zip);

        // Assert: the note's sections are exported (in the JSON and in the note's PDF), the transcript is not.
        entries.Where(e => !IsPdf(e.Key)).Should().Contain(e => Encoding.UTF8.GetString(e.Value).Contains(SectionWord));
        entries.Where(e => IsPdf(e.Key)).Should().Contain(e => PdfText(e.Value).Contains(SectionWord), "the note's PDF is in the export");
        foreach (var (name, bytes) in entries)
        {
            ShouldNotCarryMarker(bytes, name);
        }
    }

    [Fact]
    public async Task SharedDocument_DoesNotCarryTheTranscript()
    {
        // Arrange
        await using var s = await SeedAsync();
        var link = await s.Share.SharedAsync(Ct, download: true);

        // Act
        var opened = await s.Share.OpenAsync(link.Token, link.Password, Ct);

        // Assert: the document (made from the marked note) reads its own fields, never the note's transcript.
        opened.Outcome.Should().Be(PublicOpenOutcome.Opened);
        var text = PdfText(opened.Pdf!);
        text.Should().Contain("AnaSilva", "the document's own field (the patient's name) is read");
        text.Should().NotContainEquivalentOf(Marker);
        JsonSerializer.Serialize(opened with { Pdf = null }).Should().NotContainEquivalentOf(Marker);
    }

    [Fact]
    public async Task RecordSearch_DoesNotReadTheTranscript()
    {
        // Arrange
        await using var s = await SeedAsync();
        await using var db = s.Share.Db.CreateDbContext();

        // Act: the marker word is only in the transcript; the section word is in the signed note.
        var byMarker = await RecordSearchQuery.ExecuteAsync(db, s.Share.Provider, s.Share.Patient, Marker, null, null, Ct);
        var bySection = await RecordSearchQuery.ExecuteAsync(db, s.Share.Provider, s.Share.Patient, SectionWord, null, null, Ct);

        // Assert
        byMarker!.Total.Should().Be(0);
        byMarker.Passages.Should().BeEmpty();
        bySection!.Passages.Should().ContainSingle(p => p.NoteId == s.Note);
        JsonSerializer.Serialize(bySection).Should().NotContainEquivalentOf(Marker);
    }

    // The data and model types every export, dossier, share and search result is built from.
    private static readonly Type[] OutputRoots =
    [
        // Note PDF
        typeof(NotePdfModel), typeof(NotePdfSection),
        // Dossier
        typeof(DossierRequest), typeof(DossierData), typeof(DossierNote), typeof(DossierPdfModel), typeof(DossierManifest),
        typeof(DossierBuildResult), typeof(DossierReceiptModel),
        // Account export
        typeof(AccountData), typeof(ExportNote), typeof(PatientExport), typeof(PerfilJson), typeof(PacienteJson), typeof(NotaJson),
        typeof(TermPdfPlan), typeof(NotePdfPlan), typeof(DocumentPdfPlan),
        // Protected sharing (the rendered document and every contract of the share endpoints)
        typeof(DocumentPdfModel), typeof(DocumentWatermark), typeof(PublicOpenResult),
        .. typeof(PublicOpenResult).Assembly.GetTypes().Where(t => t.Namespace == typeof(PublicOpenResult).Namespace && IsRecord(t)),
        // Record search
        typeof(RecordSearchRequest), typeof(RecordSearchResult), typeof(RecordSearchPassage),
    ];

    [Fact]
    public void OutputTypes_HaveNoTranscriptProperty()
    {
        // Act
        var (visited, offending) = Walk(OutputRoots);
        var (_, control) = Walk([typeof(Note)]);

        // Assert: the walk is real (it reaches nested types and would catch the note entity's RawTranscript).
        visited.Should().Contain([typeof(DossierNote), typeof(NotaJson), typeof(SecaoJson), typeof(RecordSearchPassage), typeof(DocumentPdfSection)]);
        control.Should().Contain(p => p.EndsWith(".RawTranscript", StringComparison.Ordinal));
        offending.Should().BeEmpty();
    }

    private static bool IsRecord(Type t) => t.GetMethod("<Clone>$") is not null;

    // Every public instance property of the roots and of the server types they reach (through generics, arrays and
    // collections); offending lists Type.Property for each name containing "Transcript".
    private static (HashSet<Type> Visited, List<string> Offending) Walk(IEnumerable<Type> roots)
    {
        var server = typeof(NotePdfModel).Assembly;
        var visited = new HashSet<Type>();
        var offending = new List<string>();
        var queue = new Queue<Type>(roots);
        while (queue.TryDequeue(out var type))
        {
            if (type.IsGenericType)
            {
                foreach (var argument in type.GetGenericArguments())
                {
                    queue.Enqueue(argument);
                }
            }
            if (type.HasElementType)
            {
                queue.Enqueue(type.GetElementType()!);
            }
            if (type.Assembly != server || !visited.Add(type))
            {
                continue;
            }
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.Name.Contains("Transcript", StringComparison.OrdinalIgnoreCase))
                {
                    offending.Add($"{type.Name}.{property.Name}");
                }
                queue.Enqueue(property.PropertyType);
            }
        }
        return (visited, offending);
    }
}
