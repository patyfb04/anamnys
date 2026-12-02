using Anamnys.Server.Documents;
using Anamnys.Server.Notes;
using Anamnys.Server.Profile;
using Anamnys.Server.RecordingConsents;
using Anamnys.Tests.Integrity;
using Anamnys.Tests.Retention;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Tests.Profile;

// Signing with the generalised council (design/specs/2026-11-28-tiss-guides-design.md §3) on a scratch database with the
// new Providers columns: a psychologist signs exactly as before ("123456/06", printed "CRP 123456/06"), a
// physiotherapist signs with the CREFITO.
[Collection(SharedAppHostCollection.Name)]
public class CouncilSigningTests(SharedAppHostFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("CRP", "123456/06", "CRP 123456/06")]
    [InlineData("CREFITO", "CREFITO 123456/06", "CREFITO 123456/06")]
    public async Task SignNote_ByCouncil_StoresAndPrintsTheRegistration(string councilType, string stored, string printed)
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct, withCrp: true, councilType: councilType);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);

        // Act
        var noteId = await IntegrityTestData.SignedNoteAsync(s, provider, patient, IntegrityTestData.Now, Ct);

        // Assert
        await using var db = s.CreateDbContext();
        var note = await db.Notes.AsNoTracking().SingleAsync(n => n.Id == noteId, Ct);
        note.SignedByCrp.Should().Be(stored);
        var model = NotePdfModel.From(note, [], await db.Patients.AsNoTracking().SingleAsync(p => p.Id == patient, Ct),
            await db.Providers.AsNoTracking().SingleAsync(p => p.Id == provider, Ct), null);
        ProfessionalCouncil.Display(model.Crp).Should().Be(printed);
        (await db.AuditEntries.AsNoTracking().SingleAsync(a => a.NoteId == noteId && a.Action == "signed", Ct)).NewValue.Should().Be(stored);
    }

    [Fact]
    public async Task SignNote_ProviderWithoutCouncil_IsMissingCrp()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var noteId = await IntegrityTestData.AddReadyNoteAsync(s, provider, patient, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var outcome = await NoteEditing.SignAsync(db, provider, noteId, IntegrityTestData.Now, Ct);

        // Assert
        outcome.Should().Be(SignOutcome.MissingCrp);
    }

    [Theory]
    [InlineData("CRP", "123456/06")]
    [InlineData("CREFITO", "CREFITO 123456/06")]
    public async Task SignDocument_ByCouncil_StoresTheRegistration(string councilType, string stored)
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct, withCrp: true, councilType: councilType);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);

        // Act
        var documentId = await IntegrityTestData.SignedDocumentAsync(s, provider, patient, IntegrityTestData.Now, Ct);

        // Assert
        await using var db = s.CreateDbContext();
        var document = await db.ClinicalDocuments.AsNoTracking().SingleAsync(d => d.Id == documentId, Ct);
        document.SignedByCrp.Should().Be(stored);
        var detail = await ClinicalDocumentService.GetAsync(db, provider, documentId, Ct);
        detail!.ProviderHasCrp.Should().BeTrue();
    }

    [Theory]
    [InlineData("CRP", "Dra. Teste, psicólogo(a), CRP 123456/06.")]
    [InlineData("CREFITO", "Dra. Teste, fisioterapeuta, CREFITO 123456/06.")]
    public async Task ConsentTerm_ByCouncil_NamesTheProfessionAndTheRegistration(string councilType, string line)
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var providerId = await s.AddProviderAsync(Ct, withCrp: true, councilType: councilType);
        await using var db = s.CreateDbContext();
        var provider = await db.Providers.AsNoTracking().SingleAsync(p => p.Id == providerId, Ct);

        // Act
        var text = ConsentTerm.Render(ConsentTerm.CurrentVersion, new ConsentTermData(
            "Ana Silva", new DateOnly(1990, 1, 2), false, provider.Name, provider.CouncilType, provider.CouncilNumber, provider.CouncilState,
            provider.PracticeCity, null));

        // Assert
        text.Should().Contain($"Profissional: {line}");
    }
}
