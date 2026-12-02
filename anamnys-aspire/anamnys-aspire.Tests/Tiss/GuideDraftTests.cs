using Anamnys.Server.Notes;
using Anamnys.Server.Tiss;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using static Anamnys.Tests.Tiss.TissScene;

namespace Anamnys.Tests.Tiss;

// design/specs/2026-11-28-tiss-guides-design.md §3 "Draft guides": right after a note signing commits, a patient with a
// primary plan gets a draft guide (date and duration from the session, suggested procedure, price valid on the date). The
// step is idempotent and can never fail or roll back the signing.
[Collection(SharedAppHostCollection.Name)]
public class GuideDraftTests(SharedAppHostFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sign_PatientWithPrimaryPlan_CreatesADraftGuide()
    {
        // Arrange: the session started 22:30 on the 9th in São Paulo (01:30 UTC on the 10th) and lasted 50 minutes.
        await using var s = await CreateAsync(fixture, Ct);
        var secondary = await s.AddInsurerAsync(s.Provider, "Secundária", Ct);
        await s.AddPlanAsync(s.Provider, s.Patient, secondary, false, Ct, card: "9");
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        await s.AddPriceAsync(s.Provider, s.Insurer, "50000470", 100m, new DateOnly(2026, 1, 1), Ct);
        await s.AddPriceAsync(s.Provider, s.Insurer, "50000470", 130m, new DateOnly(2026, 11, 9), Ct);
        await s.AddPriceAsync(s.Provider, s.Insurer, "50000470", 999m, new DateOnly(2026, 11, 10), Ct);
        var start = new DateTimeOffset(2026, 11, 10, 1, 30, 0, TimeSpan.Zero);
        var note = await s.AddReadyNoteAsync(s.Patient, Ct, start, 50);

        // Act
        var outcome = await s.SignAsync(note, Ct);

        // Assert
        outcome.Should().Be(SignOutcome.Signed);
        await using var db = s.CreateDbContext();
        var guide = await db.TissGuides.AsNoTracking().SingleAsync(Ct);
        var session = await db.Notes.AsNoTracking().Where(n => n.Id == note).Select(n => n.SessionId).SingleAsync(Ct);
        guide.ProviderId.Should().Be(s.Provider);
        guide.NoteId.Should().Be(note);
        guide.SessionId.Should().Be(session);
        guide.PatientId.Should().Be(s.Patient);
        guide.PatientPlanId.Should().Be(plan);
        guide.InsurerId.Should().Be(s.Insurer);
        guide.Status.Should().Be("draft");
        guide.ServiceDate.Should().Be(new DateOnly(2026, 11, 9));
        guide.DurationMinutes.Should().Be(50);
        guide.ProcedureCode.Should().Be("50000470");
        guide.UnitValue.Should().Be(130m);
        guide.Quantity.Should().Be(1);
        guide.GuideNumber.Should().Be("1");
        guide.CreatedAt.Should().Be(Now);
        (await s.AuditAsync("tiss_guide_changed", Ct)).Should().Equal($"created  {guide.Id}");
    }

    [Fact]
    public async Task Sign_Physiotherapist_LeavesTheProcedureToTheProviderAndNumbersSequentially()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct, councilType: "CREFITO");
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "41");
        var note = await s.AddReadyNoteAsync(s.Patient, Ct);

        // Act
        var outcome = await s.SignAsync(note, Ct);

        // Assert
        outcome.Should().Be(SignOutcome.Signed);
        await using var db = s.CreateDbContext();
        var guide = await db.TissGuides.AsNoTracking().SingleAsync(g => g.NoteId == note, Ct);
        guide.ProcedureCode.Should().BeNull();
        guide.UnitValue.Should().BeNull();
        guide.DurationMinutes.Should().BeNull();
        guide.SessionId.Should().BeNull();
        guide.ServiceDate.Should().Be(Today);
        guide.GuideNumber.Should().Be("42");
    }

    [Fact]
    public async Task Sign_NoPrimaryPlanOrArchivedInsurer_CreatesNoGuide()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, false, Ct);
        var withoutPlan = await s.AddReadyNoteAsync(s.Patient, Ct);
        var other = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);
        var archived = await s.AddInsurerAsync(s.Provider, "Arquivada", Ct);
        await s.AddPlanAsync(s.Provider, other, archived, true, Ct);
        await s.Db.ExecuteAsync("""UPDATE "Insurers" SET "ArchivedAt" = now() WHERE "Id" = @i""", Ct, ("i", archived));
        var archivedNote = await s.AddReadyNoteAsync(other, Ct);

        // Act
        var first = await s.SignAsync(withoutPlan, Ct);
        var second = await s.SignAsync(archivedNote, Ct);

        // Assert
        first.Should().Be(SignOutcome.Signed);
        second.Should().Be(SignOutcome.Signed);
        (await s.Db.CountAsync("""SELECT count(*) FROM "TissGuides" """, Ct)).Should().Be(0);
    }

    [Fact]
    public async Task CreateForNote_RunAgain_DoesNotCreateASecondGuide()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var note = await s.AddReadyNoteAsync(s.Patient, Ct);
        (await s.SignAsync(note, Ct)).Should().Be(SignOutcome.Signed);
        await using var db = s.CreateDbContext();

        // Act
        var again = await GuideDrafts.CreateForNoteAsync(db, s.Provider, note, Now.AddDays(1), NullLogger.Instance, Ct);
        var foreign = await GuideDrafts.CreateForNoteAsync(db, s.OtherProvider, note, Now.AddDays(1), NullLogger.Instance, Ct);

        // Assert
        again.Should().BeNull();
        foreign.Should().BeNull();
        (await s.Db.CountAsync("""SELECT count(*) FROM "TissGuides" """, Ct)).Should().Be(1);
        (await s.AuditAsync("tiss_guide_changed", Ct)).Should().HaveCount(1);
    }

    [Fact]
    public async Task CreateEndpoint_SignedNoteWithoutGuide_CreatesItOnce_AndAnswersWhyOtherwise()
    {
        // Arrange: the plan is added after the signing, so the signing created no guide.
        await using var s = await CreateAsync(fixture, Ct);
        var note = await s.AddReadyNoteAsync(s.Patient, Ct);
        (await s.SignAsync(note, Ct)).Should().Be(SignOutcome.Signed);
        var bia = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);
        var noPlan = await s.AddReadyNoteAsync(bia, Ct);
        (await s.SignAsync(noPlan, Ct)).Should().Be(SignOutcome.Signed);
        var unsigned = await s.AddReadyNoteAsync(s.Patient, Ct);
        await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var created = await TissHttp.ExecuteAsync(http => GuideEndpoints.CreateForNoteAsync(http, db, s.Provider, note, Now, Ct));
        var again = await TissHttp.ExecuteAsync(http => GuideEndpoints.CreateForNoteAsync(http, db, s.Provider, note, Now, Ct));
        var withoutPlan = await TissHttp.ExecuteAsync(http => GuideEndpoints.CreateForNoteAsync(http, db, s.Provider, noPlan, Now, Ct));
        var notSigned = await TissHttp.ExecuteAsync(http => GuideEndpoints.CreateForNoteAsync(http, db, s.Provider, unsigned, Now, Ct));
        var foreign = await TissHttp.ExecuteAsync(http => GuideEndpoints.CreateForNoteAsync(http, db, s.OtherProvider, note, Now, Ct));

        // Assert
        created.Status.Should().Be(StatusCodes.Status201Created);
        created.CacheControl.Should().Be("no-store");
        created.Json.GetProperty("status").GetString().Should().Be("draft");
        created.Json.GetProperty("noteId").GetGuid().Should().Be(note);
        again.Status.Should().Be(StatusCodes.Status409Conflict);
        again.Code.Should().Be("exists");
        again.Json.GetProperty("guideId").GetGuid().Should().Be(created.Json.GetProperty("id").GetGuid());
        withoutPlan.Code.Should().Be("no_plan");
        notSigned.Code.Should().Be("not_signed");
        foreign.Status.Should().Be(StatusCodes.Status404NotFound);
        (await s.Db.CountAsync("""SELECT count(*) FROM "TissGuides" """, Ct)).Should().Be(1);
    }

    [Fact]
    public async Task CreateForNote_UnsignedNote_CreatesNothing()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var note = await s.AddReadyNoteAsync(s.Patient, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var guide = await GuideDrafts.CreateForNoteAsync(db, s.Provider, note, Now, NullLogger.Instance, Ct);

        // Assert
        guide.Should().BeNull();
    }

    [Fact]
    public async Task CreateEndpoint_DatabaseFailure_IsNotReportedAsNoPlan()
    {
        // Arrange: the patient has a primary plan, but the database refuses every guide insert.
        await using var s = await CreateAsync(fixture, Ct);
        var note = await s.AddReadyNoteAsync(s.Patient, Ct);
        (await s.SignAsync(note, Ct)).Should().Be(SignOutcome.Signed);
        await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        await s.Db.ExecuteAsync(
            """
            CREATE FUNCTION "refuse_guides"() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'no guides'; END $$;
            CREATE TRIGGER "TissGuides_refuse" BEFORE INSERT ON "TissGuides" FOR EACH ROW EXECUTE FUNCTION "refuse_guides"();
            """, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var act = () => TissHttp.ExecuteAsync(http => GuideEndpoints.CreateForNoteAsync(http, db, s.Provider, note, Now, Ct));

        // Assert: the failure surfaces (500), it is not a 409 no_plan.
        await act.Should().ThrowAsync<Exception>();
    }

    [Fact]
    public async Task Sign_DraftStepFails_SigningStillCommits()
    {
        // Arrange: the database refuses every guide insert.
        await using var s = await CreateAsync(fixture, Ct);
        await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        await s.Db.ExecuteAsync(
            """
            CREATE FUNCTION "refuse_guides"() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'no guides'; END $$;
            CREATE TRIGGER "TissGuides_refuse" BEFORE INSERT ON "TissGuides" FOR EACH ROW EXECUTE FUNCTION "refuse_guides"();
            """, Ct);
        var note = await s.AddReadyNoteAsync(s.Patient, Ct);

        // Act
        var outcome = await s.SignAsync(note, Ct);

        // Assert
        outcome.Should().Be(SignOutcome.Signed);
        await using var db = s.CreateDbContext();
        var signed = await db.Notes.AsNoTracking().SingleAsync(n => n.Id == note, Ct);
        signed.Status.Should().Be("Signed");
        signed.SignedAt.Should().Be(Now);
        (await db.AuditEntries.AsNoTracking().CountAsync(a => a.NoteId == note && a.Action == "signed", Ct)).Should().Be(1);
        (await db.IntegritySeals.AsNoTracking().CountAsync(x => x.SubjectId == note, Ct)).Should().Be(1);
        (await s.Db.CountAsync("""SELECT count(*) FROM "TissGuides" """, Ct)).Should().Be(0);
        (await s.AuditAsync("tiss_guide_changed", Ct)).Should().BeEmpty();
    }
}
