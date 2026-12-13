using Anamnys.Server.Data.Entities;
using Anamnys.Server.SafetyPlans;
using Anamnys.Tests.Retention;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Tests.SafetyPlans;

// design/specs/2026-12-12-safety-plan-design.md §3: draft lifecycle, revision copies the signed version, sign requirements,
// supersede, signed versions never change, archived patient, provider scoping. Scratch database from the bootstrap script.
[Collection(SharedAppHostCollection.Name)]
public class SafetyPlanServiceTests(SharedAppHostFixture fixture)
{
    // 2026-12-12 in São Paulo.
    internal static readonly DateTimeOffset Now = new(2026, 12, 12, 15, 0, 0, TimeSpan.Zero);
    internal static readonly DateOnly Today = new(2026, 12, 12);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static SaveSafetyPlanRequest Filled(string? reviewOn = "2027-01-15") =>
        new("Isolamento, insônia.", "Caminhar, ligar para a irmã.", [new("Irmã", "11999990000", "à noite"), new("CVV", "188", null)],
            "Medicamentos guardados pela família.", reviewOn);

    [Fact]
    public async Task CreateDraftAsync_PatientWithoutPlans_StartsVersionOneWithEmptySectionsAndTheSuggestedContacts()
    {
        // Arrange
        await using var s = await SafetyPlanScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var result = await SafetyPlanService.CreateDraftAsync(db, s.Provider, s.Patient, Now, Ct);

        // Assert
        result.Outcome.Should().Be(SafetyPlanOutcome.Ok);
        var plan = result.Plan!;
        (plan.Version, plan.Status).Should().Be((1, "draft"));
        (plan.WarningSigns, plan.CopingStrategies, plan.MeansRestriction).Should().Be(("", "", ""));
        plan.ReviewOn.Should().BeNull();
        plan.SignedAt.Should().BeNull();
        plan.ReviewOverdue.Should().BeFalse();
        plan.Contacts.Should().Equal(
            new SafetyPlanContact("CVV", "188", "Centro de Valorização da Vida, 24 horas"),
            new SafetyPlanContact("SAMU", "192", null),
            new SafetyPlanContact("CAPS de referência", null, null));
    }

    [Fact]
    public async Task CreateDraftAsync_DraftExists_IsDraftExists()
    {
        // Arrange
        await using var s = await SafetyPlanScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        await SafetyPlanService.CreateDraftAsync(db, s.Provider, s.Patient, Now, Ct);

        // Act
        var result = await SafetyPlanService.CreateDraftAsync(db, s.Provider, s.Patient, Now, Ct);

        // Assert
        result.Outcome.Should().Be(SafetyPlanOutcome.DraftExists);
        (await s.PlansAsync(Ct)).Should().ContainSingle();
    }

    [Fact]
    public async Task CreateDraftAsync_AfterASignedVersion_CopiesItsSectionsAndContacts_WithTheNextVersion()
    {
        // Arrange
        await using var s = await SafetyPlanScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        var signed = await s.SignedAsync(db, Filled(), Ct);

        // Act
        var result = await SafetyPlanService.CreateDraftAsync(db, s.Provider, s.Patient, Now.AddDays(1), Ct);

        // Assert
        result.Outcome.Should().Be(SafetyPlanOutcome.Ok);
        var draft = result.Plan!;
        (draft.Version, draft.Status).Should().Be((2, "draft"));
        draft.Id.Should().NotBe(signed.Id);
        (draft.WarningSigns, draft.CopingStrategies, draft.MeansRestriction, draft.ReviewOn)
            .Should().Be((signed.WarningSigns, signed.CopingStrategies, signed.MeansRestriction, signed.ReviewOn));
        draft.Contacts.Should().Equal(signed.Contacts);
        (draft.SignedAt, draft.SignedByName, draft.SignedByCrp).Should().Be((null, null, null));
    }

    [Fact]
    public async Task UpdateDraftAsync_ValuesWithinTheLimits_SavesThemTrimmingTheContacts()
    {
        // Arrange
        await using var s = await SafetyPlanScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        await SafetyPlanService.CreateDraftAsync(db, s.Provider, s.Patient, Now, Ct);
        var full = new string('a', SaveSafetyPlanRequest.MaxSectionLength);
        var contacts = Enumerable.Range(1, SaveSafetyPlanRequest.MaxContacts).Select(i => new SafetyPlanContactInput($" Pessoa {i} ", " ", null)).ToList();

        // Act
        var result = await SafetyPlanService.UpdateDraftAsync(
            db, s.Provider, s.Patient, new SaveSafetyPlanRequest(full, full, contacts, full, "2027-01-15"), Now, Ct);

        // Assert
        result.Outcome.Should().Be(SafetyPlanOutcome.Ok);
        result.Plan!.WarningSigns.Should().HaveLength(SaveSafetyPlanRequest.MaxSectionLength);
        result.Plan.ReviewOn.Should().Be("2027-01-15");
        result.Plan.Contacts.Should().HaveCount(20).And.StartWith(new SafetyPlanContact("Pessoa 1", null, null));
        var stored = (await s.PlansAsync(Ct)).Single();
        stored.Contacts.Should().HaveCount(20);
        stored.ReviewOn.Should().Be(new DateOnly(2027, 1, 15));
        (await s.Db.CountAsync("""SELECT count(*) FROM "SafetyPlans" WHERE "Contacts" -> 0 ->> 'name' = 'Pessoa 1'""", Ct)).Should().Be(1);
    }

    [Fact]
    public async Task UpdateDraftAsync_OverTheLimits_IsInvalidWithTheFieldKeys_AndChangesNothing()
    {
        // Arrange
        await using var s = await SafetyPlanScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        await SafetyPlanService.CreateDraftAsync(db, s.Provider, s.Patient, Now, Ct);
        var over = new string('a', SaveSafetyPlanRequest.MaxSectionLength + 1);
        var tooMany = Enumerable.Range(1, SaveSafetyPlanRequest.MaxContacts + 1).Select(i => new SafetyPlanContactInput($"P{i}", null, null)).ToList();

        // Act
        var sections = await SafetyPlanService.UpdateDraftAsync(
            db, s.Provider, s.Patient, new SaveSafetyPlanRequest(over, over, [], over, "15/01/2027"), Now, Ct);
        var many = await SafetyPlanService.UpdateDraftAsync(db, s.Provider, s.Patient, Filled() with { Contacts = tooMany }, Now, Ct);
        var nameless = await SafetyPlanService.UpdateDraftAsync(
            db, s.Provider, s.Patient, Filled() with { Contacts = [new("CVV", "188", null), new("  ", "192", null)] }, Now, Ct);

        // Assert
        sections.Outcome.Should().Be(SafetyPlanOutcome.Invalid);
        sections.Errors!.Keys.Should().BeEquivalentTo("warningSigns", "copingStrategies", "meansRestriction", "reviewOn");
        many.Outcome.Should().Be(SafetyPlanOutcome.Invalid);
        many.Errors!.Keys.Should().BeEquivalentTo("contacts");
        nameless.Outcome.Should().Be(SafetyPlanOutcome.Invalid);
        nameless.Errors!.Keys.Should().BeEquivalentTo("contacts");
        var stored = (await s.PlansAsync(Ct)).Single();
        stored.WarningSigns.Should().BeEmpty();
        stored.Contacts.Should().HaveCount(3);
    }

    [Fact]
    public async Task UpdateSignAndDiscard_WithoutADraft_AreNoDraft()
    {
        // Arrange
        await using var s = await SafetyPlanScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var update = await SafetyPlanService.UpdateDraftAsync(db, s.Provider, s.Patient, Filled(), Now, Ct);
        var sign = await SafetyPlanService.SignAsync(db, s.Provider, s.Patient, Now, Ct);
        var discard = await SafetyPlanService.DiscardDraftAsync(db, s.Provider, s.Patient, Ct);

        // Assert
        new[] { update.Outcome, sign.Outcome, discard.Outcome }.Should().AllBeEquivalentTo(SafetyPlanOutcome.NoDraft);
    }

    [Fact]
    public async Task SignAsync_EveryTextSectionEmpty_IsInvalidWithTheSectionsKey()
    {
        // Arrange
        await using var s = await SafetyPlanScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        await SafetyPlanService.CreateDraftAsync(db, s.Provider, s.Patient, Now, Ct);
        await SafetyPlanService.UpdateDraftAsync(db, s.Provider, s.Patient, new SaveSafetyPlanRequest(" ", "\n", [new("CVV", "188", null)], "", "2027-01-15"), Now, Ct);

        // Act
        var result = await SafetyPlanService.SignAsync(db, s.Provider, s.Patient, Now, Ct);

        // Assert
        result.Outcome.Should().Be(SafetyPlanOutcome.Invalid);
        result.Errors!.Keys.Should().BeEquivalentTo("sections");
        (await s.PlansAsync(Ct)).Single().Status.Should().Be("draft");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("2026-12-11")]
    public async Task SignAsync_NoReviewDateOrAPastOne_IsInvalidWithTheReviewOnKey(string? reviewOn)
    {
        // Arrange
        await using var s = await SafetyPlanScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        await SafetyPlanService.CreateDraftAsync(db, s.Provider, s.Patient, Now, Ct);
        await SafetyPlanService.UpdateDraftAsync(db, s.Provider, s.Patient, Filled(reviewOn), Now, Ct);

        // Act
        var result = await SafetyPlanService.SignAsync(db, s.Provider, s.Patient, Now, Ct);

        // Assert
        result.Outcome.Should().Be(SafetyPlanOutcome.Invalid);
        result.Errors!.Keys.Should().BeEquivalentTo("reviewOn");
    }

    [Fact]
    public async Task SignAsync_ReviewDateToday_SignsWithTheProfileNameAndCrp()
    {
        // Arrange: 02:00Z on the 13th is still the 12th in São Paulo.
        await using var s = await SafetyPlanScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        var lateEvening = new DateTimeOffset(2026, 12, 13, 2, 0, 0, TimeSpan.Zero);
        await SafetyPlanService.CreateDraftAsync(db, s.Provider, s.Patient, Now, Ct);
        await SafetyPlanService.UpdateDraftAsync(db, s.Provider, s.Patient, Filled("2026-12-12"), Now, Ct);

        // Act
        var result = await SafetyPlanService.SignAsync(db, s.Provider, s.Patient, lateEvening, Ct);

        // Assert
        result.Outcome.Should().Be(SafetyPlanOutcome.Ok);
        var plan = result.Plan!;
        plan.Status.Should().Be("signed");
        plan.SignedAt.Should().Be(lateEvening);
        (plan.SignedByName, plan.SignedByCrp).Should().Be(("Dra. Teste", "123456/06"));
        plan.ReviewOverdue.Should().BeFalse();
    }

    [Fact]
    public async Task SignAsync_WithASignedVersion_SupersedesItAndKeepsItsContent()
    {
        // Arrange
        await using var s = await SafetyPlanScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        var first = await s.SignedAsync(db, Filled(), Ct);
        var later = Now.AddDays(3);
        await SafetyPlanService.CreateDraftAsync(db, s.Provider, s.Patient, later, Ct);
        await SafetyPlanService.UpdateDraftAsync(db, s.Provider, s.Patient, Filled() with { WarningSigns = "Novo sinal." }, later, Ct);

        // Act
        var result = await SafetyPlanService.SignAsync(db, s.Provider, s.Patient, later, Ct);

        // Assert
        result.Outcome.Should().Be(SafetyPlanOutcome.Ok);
        (result.Plan!.Version, result.Plan.Status, result.Plan.WarningSigns).Should().Be((2, "signed", "Novo sinal."));
        var previous = (await s.PlansAsync(Ct)).Single(p => p.Id == first.Id);
        previous.Status.Should().Be("superseded");
        previous.SupersededAt.Should().Be(later);
        previous.SignedAt.Should().Be(first.SignedAt);
        previous.WarningSigns.Should().Be(first.WarningSigns);
    }

    [Fact]
    public async Task SignedAndSupersededVersions_UpdateAndDiscardOfTheNextDraft_LeaveThemUnchanged()
    {
        // Arrange: v1 superseded, v2 signed, v3 draft.
        await using var s = await SafetyPlanScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        await s.SignedAsync(db, Filled(), Ct);
        await s.SignedAsync(db, Filled() with { CopingStrategies = "Versão 2." }, Ct);
        await SafetyPlanService.CreateDraftAsync(db, s.Provider, s.Patient, Now, Ct);
        var before = (await s.PlansAsync(Ct)).Where(p => p.Status != "draft").ToList();

        // Act
        await SafetyPlanService.UpdateDraftAsync(db, s.Provider, s.Patient, new SaveSafetyPlanRequest("x", "y", [], "z", null), Now.AddDays(1), Ct);
        var discard = await SafetyPlanService.DiscardDraftAsync(db, s.Provider, s.Patient, Ct);

        // Assert
        discard.Outcome.Should().Be(SafetyPlanOutcome.Ok);
        var after = await s.PlansAsync(Ct);
        after.Should().HaveCount(2);
        after.Select(p => p.Status).Should().BeEquivalentTo("superseded", "signed");
        after.Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task ArchivedPatient_CreateUpdateAndSign_AreArchived_DiscardStillWorks()
    {
        // Arrange
        await using var s = await SafetyPlanScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        await SafetyPlanService.CreateDraftAsync(db, s.Provider, s.Patient, Now, Ct);
        await SafetyPlanService.UpdateDraftAsync(db, s.Provider, s.Patient, Filled(), Now, Ct);
        await s.Db.ExecuteAsync("""UPDATE "Patients" SET "ArchivedAt" = now() WHERE "Id" = @pa""", Ct, ("pa", s.Patient));

        // Act
        var update = await SafetyPlanService.UpdateDraftAsync(db, s.Provider, s.Patient, Filled(), Now, Ct);
        var sign = await SafetyPlanService.SignAsync(db, s.Provider, s.Patient, Now, Ct);
        var discard = await SafetyPlanService.DiscardDraftAsync(db, s.Provider, s.Patient, Ct);
        var create = await SafetyPlanService.CreateDraftAsync(db, s.Provider, s.Patient, Now, Ct);

        // Assert
        new[] { update.Outcome, sign.Outcome, create.Outcome }.Should().AllBeEquivalentTo(SafetyPlanOutcome.Archived);
        discard.Outcome.Should().Be(SafetyPlanOutcome.Ok);
        (await s.PlansAsync(Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task AnotherProvidersPatient_EveryCall_IsNotFound_AndNothingChanges()
    {
        // Arrange
        await using var s = await SafetyPlanScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        var signed = await s.SignedAsync(db, Filled(), Ct);
        await SafetyPlanService.CreateDraftAsync(db, s.Provider, s.Patient, Now, Ct);

        // Act
        var get = await SafetyPlanService.GetAsync(db, s.Stranger, s.Patient, Now, Ct);
        var version = await SafetyPlanService.GetVersionAsync(db, s.Stranger, s.Patient, signed.Id, Now, Ct);
        var pdf = await SafetyPlanService.PdfAsync(db, s.Stranger, s.Patient, signed.Id, Ct);
        var outcomes = new[]
        {
            (await SafetyPlanService.CreateDraftAsync(db, s.Stranger, s.Patient, Now, Ct)).Outcome,
            (await SafetyPlanService.UpdateDraftAsync(db, s.Stranger, s.Patient, Filled(), Now, Ct)).Outcome,
            (await SafetyPlanService.SignAsync(db, s.Stranger, s.Patient, Now, Ct)).Outcome,
            (await SafetyPlanService.DiscardDraftAsync(db, s.Stranger, s.Patient, Ct)).Outcome,
        };

        // Assert
        get.Should().BeNull();
        version.Should().BeNull();
        pdf.Should().BeNull();
        outcomes.Should().AllBeEquivalentTo(SafetyPlanOutcome.NotFound);
        (await s.PlansAsync(Ct)).Select(p => p.Status).Should().BeEquivalentTo("signed", "draft");
    }

    [Fact]
    public async Task GetAsync_SeveralVersions_AnswersCurrentDraftAndHistoryNewestFirst_WithReviewOverdue()
    {
        // Arrange: v1 and v2 superseded, v3 signed with review on 2027-01-15, v4 draft; read on 2027-01-20.
        await using var s = await SafetyPlanScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        var v1 = await s.SignedAsync(db, Filled(), Ct);
        var v2 = await s.SignedAsync(db, Filled(), Ct);
        var v3 = await s.SignedAsync(db, Filled(), Ct);
        await SafetyPlanService.CreateDraftAsync(db, s.Provider, s.Patient, Now, Ct);
        var readAt = new DateTimeOffset(2027, 1, 20, 15, 0, 0, TimeSpan.Zero);

        // Act
        var overview = await SafetyPlanService.GetAsync(db, s.Provider, s.Patient, readAt, Ct);
        var oldVersion = await SafetyPlanService.GetVersionAsync(db, s.Provider, s.Patient, v1.Id, readAt, Ct);
        var empty = await SafetyPlanService.GetAsync(db, s.Provider, await s.Db.AddPatientAsync(s.Provider, "Bia", Ct), readAt, Ct);

        // Assert
        overview!.Current!.Id.Should().Be(v3.Id);
        overview.Current.ReviewOverdue.Should().BeTrue();
        overview.Draft!.Version.Should().Be(4);
        overview.Draft.ReviewOverdue.Should().BeFalse();
        overview.History.Select(h => h.Id).Should().Equal(v2.Id, v1.Id);
        overview.History.Should().OnlyContain(h => h.SignedAt != null && h.SupersededAt != null);
        oldVersion!.Status.Should().Be("superseded");
        oldVersion.ReviewOverdue.Should().BeFalse();
        (empty!.Current, empty.Draft).Should().Be((null, null));
        empty.History.Should().BeEmpty();
    }

    [Fact]
    public async Task GetVersionAsync_VersionOfAnotherPatient_IsNull()
    {
        // Arrange
        await using var s = await SafetyPlanScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        var other = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);
        var signed = await s.SignedAsync(db, Filled(), Ct);

        // Act
        var version = await SafetyPlanService.GetVersionAsync(db, s.Provider, other, signed.Id, Now, Ct);
        var pdf = await SafetyPlanService.PdfAsync(db, s.Provider, other, signed.Id, Ct);

        // Assert
        version.Should().BeNull();
        pdf.Should().BeNull();
    }
}

// One provider with a CRP, one patient, and another provider (Stranger) on a scratch database from the bootstrap script.
internal sealed class SafetyPlanScene : IAsyncDisposable
{
    private SafetyPlanScene(RetentionScratch db, Guid provider, Guid patient, Guid stranger)
    {
        Db = db;
        Provider = provider;
        Patient = patient;
        Stranger = stranger;
    }

    public RetentionScratch Db { get; }
    public Guid Provider { get; }
    public Guid Patient { get; }
    public Guid Stranger { get; }

    public static async Task<SafetyPlanScene> CreateAsync(SharedAppHostFixture fixture, CancellationToken ct)
    {
        var db = await RetentionScratch.CreateAsync(fixture, ct);
        var provider = await db.AddProviderAsync(ct, withCrp: true);
        var stranger = await db.AddProviderAsync(ct, withCrp: true);
        var patient = await db.AddPatientAsync(provider, "Ana", ct);
        return new SafetyPlanScene(db, provider, patient, stranger);
    }

    public Anamnys.Server.Data.AnamnysDbContext CreateDbContext() => Db.CreateDbContext();

    // Creates (or reuses) the draft, saves the request and signs it at SafetyPlanServiceTests.Now.
    public async Task<SafetyPlanView> SignedAsync(Anamnys.Server.Data.AnamnysDbContext db, SaveSafetyPlanRequest request, CancellationToken ct)
    {
        await SafetyPlanService.CreateDraftAsync(db, Provider, Patient, SafetyPlanServiceTests.Now, ct);
        var saved = await SafetyPlanService.UpdateDraftAsync(db, Provider, Patient, request, SafetyPlanServiceTests.Now, ct);
        saved.Outcome.Should().Be(SafetyPlanOutcome.Ok);
        var signed = await SafetyPlanService.SignAsync(db, Provider, Patient, SafetyPlanServiceTests.Now, ct);
        signed.Outcome.Should().Be(SafetyPlanOutcome.Ok);
        return signed.Plan!;
    }

    public async Task<List<SafetyPlan>> PlansAsync(CancellationToken ct)
    {
        await using var db = Db.CreateDbContext();
        return await db.SafetyPlans.AsNoTracking().Where(p => p.PatientId == Patient).OrderBy(p => p.Version).ToListAsync(ct);
    }

    public ValueTask DisposeAsync() => Db.DisposeAsync();
}
