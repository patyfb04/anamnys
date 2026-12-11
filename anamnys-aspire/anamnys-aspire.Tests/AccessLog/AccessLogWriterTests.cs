using Anamnys.Server.AccessLogs;
using Anamnys.Tests.Retention;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Tests.AccessLogs;

// design/specs/2026-12-06-phi-read-logging-design.md §3, §4, §9: one row per actor, patient, item and 15-minute window; a
// repeated read raises Count and LastAt. Scratch database from the bootstrap script.
[Collection(SharedAppHostCollection.Name)]
public class AccessLogWriterTests(SharedAppHostFixture fixture)
{
    private static readonly DateTimeOffset At = new(2026, 12, 6, 14, 2, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FirstRead_InsertsCountOne_WithTheWindowAndNoContent()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var note = Guid.NewGuid();
        await using var db = s.CreateDbContext();

        // Act
        await new AccessLogWriter(db).WriteAsync(new AccessRead(provider, patient, "note", note, At), Ct);

        // Assert
        var row = await db.AccessLogs.AsNoTracking().SingleAsync(Ct);
        row.ProviderId.Should().Be(provider);
        row.PatientId.Should().Be(patient);
        (row.ActorType, row.Actor).Should().Be(("provider", provider.ToString()));
        (row.Resource, row.Scope, row.ResourceId).Should().Be(("note", "note", note));
        row.Count.Should().Be(1);
        row.WindowStart.Should().Be(new DateTimeOffset(2026, 12, 6, 14, 0, 0, TimeSpan.Zero));
        row.At.Should().Be(At);
        row.LastAt.Should().Be(At);
        (row.TicketRef, row.AuthorizedAt).Should().Be((null, null));
    }

    [Fact]
    public async Task SecondReadInTheSameWindow_RaisesCountAndLastAt()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        await using var db = s.CreateDbContext();
        var writer = new AccessLogWriter(db);

        // Act
        await writer.WriteAsync(new AccessRead(provider, patient, "record", null, At), Ct);
        await writer.WriteAsync(new AccessRead(provider, patient, "record", null, At.AddMinutes(8)), Ct);

        // Assert
        var row = await db.AccessLogs.AsNoTracking().SingleAsync(Ct);
        row.Count.Should().Be(2);
        row.At.Should().Be(At);
        row.LastAt.Should().Be(At.AddMinutes(8));
    }

    [Fact]
    public async Task ReadInTheNextWindow_InsertsANewRow()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        await using var db = s.CreateDbContext();
        var writer = new AccessLogWriter(db);

        // Act
        await writer.WriteAsync(new AccessRead(provider, patient, "record", null, At), Ct);
        await writer.WriteAsync(new AccessRead(provider, patient, "record", null, At.AddMinutes(13)), Ct);

        // Assert
        var rows = await db.AccessLogs.AsNoTracking().OrderBy(r => r.WindowStart).ToListAsync(Ct);
        rows.Select(r => (r.WindowStart.UtcDateTime.Minute, r.Count)).Should().Equal((0, 1), (15, 1));
    }

    [Fact]
    public async Task DifferentResourceIdActorOrPatient_AreSeparateRows()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var other = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var second = await s.AddPatientAsync(provider, "Bia", Ct);
        var otherPatient = await s.AddPatientAsync(other, "Caio", Ct);
        await using var db = s.CreateDbContext();
        var writer = new AccessLogWriter(db);
        var (noteA, noteB) = (Guid.NewGuid(), Guid.NewGuid());

        // Act
        await writer.WriteAsync(new AccessRead(provider, patient, "note", noteA, At), Ct);
        await writer.WriteAsync(new AccessRead(provider, patient, "note", noteB, At), Ct);
        await writer.WriteAsync(new AccessRead(provider, patient, "transcript", noteA, At), Ct);
        await writer.WriteAsync(new AccessRead(provider, second, "note", noteA, At), Ct);
        await writer.WriteAsync(new AccessRead(other, otherPatient, "note", noteA, At), Ct);

        // Assert
        (await db.AccessLogs.AsNoTracking().CountAsync(Ct)).Should().Be(5);
        (await db.AccessLogs.AsNoTracking().AllAsync(r => r.Count == 1, Ct)).Should().BeTrue();
    }

    [Fact]
    public async Task ForeignOrDiscardedPatient_WritesNothing()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var stranger = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var discarded = await s.AddPatientAsync(provider, "Bia", Ct, discardedAt: At.AddDays(-1));
        await using var db = s.CreateDbContext();
        var writer = new AccessLogWriter(db);

        // Act
        await writer.WriteAsync(new AccessRead(stranger, patient, "record", null, At), Ct);
        await writer.WriteAsync(new AccessRead(provider, discarded, "record", null, At), Ct);
        await writer.WriteAsync(new AccessRead(provider, Guid.NewGuid(), "record", null, At), Ct);

        // Assert
        (await db.AccessLogs.AsNoTracking().CountAsync(Ct)).Should().Be(0);
    }

    [Fact]
    public async Task ReadLogTargets_ResolveTheSubjectsPatient_OnlyForItsProvider()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var stranger = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var note = await s.AddNoteAsync(provider, patient, At, Ct);
        var document = await s.AddSignedDocumentAsync(provider, patient, At, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var ofNote = await ReadLogTargets.PatientOfAsync(db, provider, ReadSubject.Note, note, Ct);
        var ofDocument = await ReadLogTargets.PatientOfAsync(db, provider, ReadSubject.Document, document, Ct);
        var foreign = await ReadLogTargets.PatientOfAsync(db, stranger, ReadSubject.Note, note, Ct);
        var unknown = await ReadLogTargets.PatientOfAsync(db, provider, ReadSubject.Dossier, Guid.NewGuid(), Ct);

        // Assert
        (ofNote, ofDocument).Should().Be((patient, patient));
        foreign.Should().BeNull();
        unknown.Should().BeNull();
    }

    [Fact]
    public async Task ReadLogTargets_EverySubjectQuery_Translates()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var results = new List<Guid?>();
        foreach (var subject in Enum.GetValues<ReadSubject>())
        {
            results.Add(await ReadLogTargets.PatientOfAsync(db, Guid.NewGuid(), subject, Guid.NewGuid(), Ct));
        }

        // Assert
        results.Should().OnlyContain(r => r == null);
    }
}
