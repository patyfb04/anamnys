using Anamnys.Server.Notes;
using Anamnys.Server.Tiss;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static Anamnys.Tests.Tiss.TissScene;

namespace Anamnys.Tests.Tiss;

// design/specs/2026-12-02-insurer-authorizations-design.md §1 "Link to guides", "Counting" and §3 "Guide link": a draft guide links by
// itself to the plan's authorization with the same code whose validity holds the service date and that still has balance (its senha
// and date come from it); the provider can change or remove the link on a draft (PUT authorizationId); the draft step never fails
// the signing nor loses the guide.
[Collection(SharedAppHostCollection.Name)]
public class AuthorizationGuideLinkTests(SharedAppHostFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Linked(Guid? AuthorizationId, string? Number, DateOnly? Date);

    private static async Task<Linked> GuideOfAsync(TissScene s, Guid note)
    {
        await using var db = s.CreateDbContext();
        var guide = await db.TissGuides.AsNoTracking().SingleAsync(g => g.NoteId == note, Ct);
        return new Linked(guide.AuthorizationId, guide.AuthorizationNumber, guide.AuthorizationDate);
    }

    [Fact]
    public async Task Sign_PlanHasAMatchingAuthorization_LinksTheDraftAndTakesItsNumberAndDate()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var authorization = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "SENHA-9", granted: Today.AddDays(-12));
        var note = await s.AddReadyNoteAsync(s.Patient, Ct);

        // Act
        var outcome = await s.SignAsync(note, Ct);

        // Assert
        outcome.Should().Be(SignOutcome.Signed);
        (await GuideOfAsync(s, note)).Should().Be(new Linked(authorization, "SENHA-9", Today.AddDays(-12)));
        var audit = await s.AuditAsync("tiss_guide_changed", Ct);
        await using var db = s.CreateDbContext();
        var guideId = await db.TissGuides.AsNoTracking().Where(g => g.NoteId == note).Select(g => g.Id).SingleAsync(Ct);
        audit.Should().BeEquivalentTo([$"created  {guideId}", $"edited  {guideId} authorizationId,authorizationNumber,authorizationDate"]);
        audit.Should().NotContain(a => a.Contains("SENHA-9"));
    }

    [Fact]
    public async Task Sign_ExhaustedOutOfValidityOrOtherCode_LeavesTheGuideUnlinkedAndTheNoteSigned()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var exhaustedPatient = await s.Db.AddPatientAsync(s.Provider, "Esgotada", Ct);
        var expiredPatient = await s.Db.AddPatientAsync(s.Provider, "Vencida", Ct);
        var otherCodePatient = await s.Db.AddPatientAsync(s.Provider, "Outro código", Ct);
        var exhaustedPlan = await s.AddPlanAsync(s.Provider, exhaustedPatient, s.Insurer, true, Ct);
        var expiredPlan = await s.AddPlanAsync(s.Provider, expiredPatient, s.Insurer, true, Ct);
        var otherCodePlan = await s.AddPlanAsync(s.Provider, otherCodePatient, s.Insurer, true, Ct);
        var exhausted = await s.AddAuthorizationAsync(s.Provider, exhaustedPatient, exhaustedPlan, s.Insurer, Ct, sessions: 1);
        await s.AddAuthorizationAsync(s.Provider, expiredPatient, expiredPlan, s.Insurer, Ct, until: Today.AddDays(-1));
        await s.AddAuthorizationAsync(s.Provider, otherCodePatient, otherCodePlan, s.Insurer, Ct, code: "50001183");
        var used = await s.AddGuideAsync(s.Provider, exhaustedPatient, exhaustedPlan, s.Insurer, Ct);
        await s.LinkGuideAsync(used, exhausted, Ct);
        var exhaustedNote = await s.AddReadyNoteAsync(exhaustedPatient, Ct);
        var expiredNote = await s.AddReadyNoteAsync(expiredPatient, Ct);
        var otherCodeNote = await s.AddReadyNoteAsync(otherCodePatient, Ct);

        // Act
        var outcomes = new[] { await s.SignAsync(exhaustedNote, Ct), await s.SignAsync(expiredNote, Ct), await s.SignAsync(otherCodeNote, Ct) };

        // Assert
        outcomes.Should().AllBeEquivalentTo(SignOutcome.Signed);
        foreach (var note in new[] { exhaustedNote, expiredNote, otherCodeNote })
        {
            (await GuideOfAsync(s, note)).Should().Be(new Linked(null, null, null));
        }
    }

    [Fact]
    public async Task Sign_SeveralAuthorizations_PicksTheOneEndingFirstThatStillHasBalance()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var exhausted = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "ESGOTADA", sessions: 1, until: Today.AddDays(10));
        var soon = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "PRIMEIRA", until: Today.AddDays(30));
        await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "SEGUNDA", until: Today.AddDays(60));
        var used = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: "submitted", batch: await s.AddBatchAsync(s.Provider, s.Insurer, Ct));
        await s.LinkGuideAsync(used, exhausted, Ct);
        var note = await s.AddReadyNoteAsync(s.Patient, Ct);

        // Act
        await s.SignAsync(note, Ct);

        // Assert
        (await GuideOfAsync(s, note)).Should().Be(new Linked(soon, "PRIMEIRA", Today.AddDays(-31)));
    }

    [Fact]
    public async Task Sign_TheLinkStepFails_TheNoteStaysSignedAndTheGuideIsKeptUnlinked()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct);
        await s.Db.ExecuteAsync(
            """
            CREATE FUNCTION "refuse_link"() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'no link'; END $$;
            CREATE TRIGGER "TissGuides_refuse_link" BEFORE UPDATE ON "TissGuides" FOR EACH ROW
              WHEN (NEW."AuthorizationId" IS NOT NULL) EXECUTE FUNCTION "refuse_link"();
            """, Ct);
        var note = await s.AddReadyNoteAsync(s.Patient, Ct);

        // Act
        var outcome = await s.SignAsync(note, Ct);

        // Assert
        outcome.Should().Be(SignOutcome.Signed);
        (await GuideOfAsync(s, note)).Should().Be(new Linked(null, null, null));
        (await s.Db.CountAsync("""SELECT count(*) FROM "Notes" WHERE "Id" = @n AND "SignedAt" IS NOT NULL""", Ct, ("n", note))).Should().Be(1);
    }

    [Fact]
    public async Task CreateForNote_ManualCreate_LinksToo_AndTheDetailShowsTheAuthorizationAndItsBalance()
    {
        // Arrange: the note was signed before the patient had a plan.
        await using var s = await CreateAsync(fixture, Ct);
        var note = await s.AddReadyNoteAsync(s.Patient, Ct);
        (await s.SignAsync(note, Ct)).Should().Be(SignOutcome.Signed);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var authorization = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, sessions: 5);
        await using var db = s.CreateDbContext();

        // Act
        var created = await TissHttp.ExecuteAsync(http => GuideEndpoints.CreateForNoteAsync(http, db, s.Provider, note, Now, Ct));

        // Assert
        created.Status.Should().Be(StatusCodes.Status201Created);
        created.Json.GetProperty("authorizationId").GetGuid().Should().Be(authorization);
        created.Json.GetProperty("authorizationNumber").GetString().Should().Be("SENHA1");
        created.Json.GetProperty("authorizationBalance").GetInt32().Should().Be(4);
        var names = created.Json.EnumerateObject().Select(p => p.Name).ToList();
        names.IndexOf("authorizationId").Should().Be(names.IndexOf("authorizationDate") + 1);
        names.IndexOf("authorizationBalance").Should().Be(names.IndexOf("authorizationId") + 1);
    }

    private static GuideUpdateRequest Put(Guid plan, Guid? authorization, DateOnly? serviceDate = null, string code = "50000470", string? number = null) =>
        new(plan, code, serviceDate ?? Today.AddDays(-1), 50, 1, 150m, null, number, number is null ? null : Today.AddDays(-5), authorization);

    [Fact]
    public async Task Put_LinkAndUnlink_FillsTheNumberAndDateFromTheAuthorizationAndKeepsThemOnUnlink()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var authorization = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "DA-AUTORIZACAO", sessions: 3, granted: Today.AddDays(-9));
        var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct);
        await using var db = s.CreateDbContext();
        async Task<Answer> Edit(GuideUpdateRequest b) =>
            await TissHttp.ExecuteAsync(http => GuideEndpoints.UpdateAsync(http, db, s.Provider, guide, b, Now, Ct));

        // Act
        var linked = await Edit(Put(plan, authorization, number: "DIGITADA"));
        var unlinked = await Edit(Put(plan, null, number: "DIGITADA"));

        // Assert
        linked.Status.Should().Be(StatusCodes.Status200OK);
        linked.Json.GetProperty("authorizationId").GetGuid().Should().Be(authorization);
        linked.Json.GetProperty("authorizationNumber").GetString().Should().Be("DA-AUTORIZACAO");
        linked.Json.GetProperty("authorizationDate").GetString().Should().Be(Today.AddDays(-9).ToString("yyyy-MM-dd"));
        linked.Json.GetProperty("authorizationBalance").GetInt32().Should().Be(2);
        unlinked.Status.Should().Be(StatusCodes.Status200OK);
        unlinked.Json.GetProperty("authorizationId").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        unlinked.Json.GetProperty("authorizationBalance").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        unlinked.Json.GetProperty("authorizationNumber").GetString().Should().Be("DIGITADA");
        var audit = await s.AuditAsync("tiss_guide_changed", Ct);
        audit.Should().HaveCount(2);
        audit.Should().OnlyContain(a => a == $"edited  {guide} authorizationId,authorizationNumber,authorizationDate");
    }

    [Fact]
    public async Task Put_InvalidLinks_AreRefusedWithTheirCodes()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var secondInsurer = await s.AddInsurerAsync(s.Provider, "SulAmérica", Ct);
        var secondPlan = await s.AddPlanAsync(s.Provider, s.Patient, secondInsurer, false, Ct, card: "2");
        var otherPlan = await s.AddPlanAsync(s.OtherProvider, s.OtherPatient, s.OtherInsurer, true, Ct);
        var good = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "BOA");
        var ofSecondPlan = await s.AddAuthorizationAsync(s.Provider, s.Patient, secondPlan, secondInsurer, Ct, number: "SEGUNDO");
        var otherCode = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "OUTRO", code: "50001183");
        var narrow = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "CURTA", from: Today.AddDays(-30), until: Today.AddDays(-10));
        var spent = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "GASTA", sessions: 1);
        var foreign = await s.AddAuthorizationAsync(s.OtherProvider, s.OtherPatient, otherPlan, s.OtherInsurer, Ct, number: "ALHEIA");
        var consumer = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: "ready", batch: await s.AddBatchAsync(s.Provider, s.Insurer, Ct));
        await s.LinkGuideAsync(consumer, spent, Ct);
        var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct);
        await using var db = s.CreateDbContext();
        async Task<Answer> Edit(GuideUpdateRequest b) =>
            await TissHttp.ExecuteAsync(http => GuideEndpoints.UpdateAsync(http, db, s.Provider, guide, b, Now, Ct));

        // Act
        var wrongPlan = await Edit(Put(plan, ofSecondPlan));
        var movedPlan = await Edit(Put(secondPlan, good));
        var wrongCode = await Edit(Put(plan, otherCode));
        var unknown = await Edit(Put(plan, Guid.NewGuid()));
        var foreignAuthorization = await Edit(Put(plan, foreign));
        var outOfValidity = await Edit(Put(plan, narrow));
        var beforeValidity = await Edit(Put(plan, good, serviceDate: Today.AddDays(-40)));
        var exhausted = await Edit(Put(plan, spent));

        // Assert
        foreach (var mismatch in new[] { wrongPlan, movedPlan, wrongCode, unknown, foreignAuthorization })
        {
            mismatch.Status.Should().Be(StatusCodes.Status400BadRequest);
            mismatch.Code.Should().Be("authorization_mismatch");
        }
        outOfValidity.Code.Should().Be("authorization_out_of_validity");
        beforeValidity.Code.Should().Be("authorization_out_of_validity");
        exhausted.Status.Should().Be(StatusCodes.Status400BadRequest);
        exhausted.Code.Should().Be("authorization_exhausted");
        (await s.Db.CountAsync("""SELECT count(*) FROM "TissGuides" WHERE "Id" = @g AND "AuthorizationId" IS NULL AND "AuthorizationNumber" IS NULL""", Ct, ("g", guide))).Should().Be(1);
        (await s.AuditAsync("tiss_guide_changed", Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task Put_GuideAlreadyOnAnExhaustedAuthorization_KeepsItsLinkWhenEdited()
    {
        // Arrange: the authorization has 1 session and this very guide used it.
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var authorization = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, sessions: 1);
        var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct);
        await s.LinkGuideAsync(guide, authorization, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => GuideEndpoints.UpdateAsync(http, db, s.Provider, guide, Put(plan, authorization), Now, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status200OK);
        answer.Json.GetProperty("authorizationBalance").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task Put_TwoGuidesTakeTheLastSessionAtOnce_OnlyOneIsLinked()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var authorization = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, sessions: 1);
        var guides = new List<Guid>();
        for (var i = 0; i < 4; i++)
        {
            guides.Add(await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct));
        }
        var contexts = guides.Select(_ => s.CreateDbContext()).ToList();

        // Act
        var answers = await Task.WhenAll(guides.Select((guide, i) => TissHttp.ExecuteAsync(
            http => GuideEndpoints.UpdateAsync(http, contexts[i], s.Provider, guide, Put(plan, authorization), Now, Ct))));

        // Assert
        foreach (var db in contexts)
        {
            await db.DisposeAsync();
        }
        answers.Count(a => a.Status == StatusCodes.Status200OK).Should().Be(1);
        answers.Where(a => a.Status != StatusCodes.Status200OK).Select(a => a.Code).Should().AllBeEquivalentTo("authorization_exhausted");
        (await s.Db.CountAsync("""SELECT count(*) FROM "TissGuides" WHERE "AuthorizationId" = @a""", Ct, ("a", authorization))).Should().Be(1);
    }

    [Fact]
    public async Task Detail_UnlinkedGuide_HasNullAuthorizationIdAndBalance()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => GuideEndpoints.GetAsync(http, db, s.Provider, guide, Ct));

        // Assert
        answer.Json.GetProperty("authorizationId").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        answer.Json.GetProperty("authorizationBalance").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
    }

    private static GuideUpdateRequest PutKeepingTheLink(Guid plan, DateOnly? serviceDate = null) =>
        new(plan, "50000470", serviceDate ?? Today.AddDays(-1), 50, 1, 150m, null, "DIGITADA", Today.AddDays(-5));

    [Fact]
    public async Task Put_AuthorizationIdAbsent_KeepsTheLinkAndItsNumber_AbsentWithAnOutOfValidityDateIsRefused()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var authorization = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "DA-AUTORIZACAO", sessions: 3, until: Today.AddDays(-1));
        var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, serviceDate: Today.AddDays(-5));
        await s.LinkGuideAsync(guide, authorization, Ct);
        await using var db = s.CreateDbContext();
        async Task<Answer> Edit(GuideUpdateRequest b) =>
            await TissHttp.ExecuteAsync(http => GuideEndpoints.UpdateAsync(http, db, s.Provider, guide, b, Now, Ct));

        // Act
        var kept = await Edit(PutKeepingTheLink(plan, Today.AddDays(-5)));
        var outside = await Edit(PutKeepingTheLink(plan, Today));

        // Assert
        kept.Status.Should().Be(StatusCodes.Status200OK);
        kept.Json.GetProperty("authorizationId").GetGuid().Should().Be(authorization);
        kept.Json.GetProperty("authorizationNumber").GetString().Should().Be("DA-AUTORIZACAO");
        kept.Json.GetProperty("authorizationBalance").GetInt32().Should().Be(2);
        outside.Code.Should().Be("authorization_out_of_validity");
    }

    [Fact]
    public void GuideUpdateRequest_Json_TellsAbsentFromNullFromAValue()
    {
        // Arrange
        var id = Guid.NewGuid();
        var web = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        GuideUpdateRequest Read(string extra) => System.Text.Json.JsonSerializer.Deserialize<GuideUpdateRequest>(
            "{ \"quantity\": 1" + extra + " }", web)!;

        // Act
        var absent = Read("");
        var nulled = Read(", \"authorizationId\": null");
        var valued = Read($", \"authorizationId\": \"{id}\"");

        // Assert
        absent.AuthorizationId.IsSet.Should().BeFalse();
        nulled.AuthorizationId.Should().Be(new OptionalGuid(true, null));
        valued.AuthorizationId.Should().Be(new OptionalGuid(true, id));
    }

    [Fact]
    public async Task Update_TheDatabaseBreaksADeadlock_AnswersA409ConflictNotA500()
    {
        // Arrange: every update of a guide raises a deadlock (40P01), as the database does for the loser.
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var authorization = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "A");
        var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct);
        await s.LinkGuideAsync(guide, authorization, Ct);
        await s.Db.ExecuteAsync(
            """
            CREATE FUNCTION "deadlock_guides"() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'dl' USING ERRCODE = '40P01'; END $$;
            CREATE TRIGGER "TissGuides_deadlock" BEFORE UPDATE ON "TissGuides" FOR EACH ROW EXECUTE FUNCTION "deadlock_guides"();
            """, Ct);
        await using var db = s.CreateDbContext();
        var request = new AuthorizationRequest(plan, "50000470", "NOVA", Today.AddDays(-31), 12, Today.AddDays(-30), Today.AddDays(60), null);

        // Act
        var guideEdit = await TissHttp.ExecuteAsync(http => GuideEndpoints.UpdateAsync(http, db, s.Provider, guide, PutKeepingTheLink(plan), Now, Ct));
        var authorizationEdit = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.UpdateAsync(http, db, s.Provider, s.Patient, authorization, request, Now, Ct));

        // Assert
        guideEdit.Status.Should().Be(StatusCodes.Status409Conflict);
        guideEdit.Code.Should().Be("conflict");
        authorizationEdit.Status.Should().Be(StatusCodes.Status409Conflict);
        authorizationEdit.Code.Should().Be("conflict");
    }

    [Fact]
    public async Task Update_GuideEditsAndAuthorizationEditsAtOnce_NeverDeadlock()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var authorization = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "A0", sessions: 20);
        var guides = new List<Guid>();
        for (var i = 0; i < 6; i++)
        {
            var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct);
            await s.LinkGuideAsync(guide, authorization, Ct);
            guides.Add(guide);
        }
        var contexts = Enumerable.Range(0, 12).Select(_ => s.CreateDbContext()).ToList();
        AuthorizationRequest Request(int n) => new(plan, "50000470", "A" + n, Today.AddDays(-31), 20, Today.AddDays(-30), Today.AddDays(60), null);

        // Act
        var tasks = new List<Task<Answer>>();
        for (var i = 0; i < 6; i++)
        {
            var (db, guide) = (contexts[i], guides[i]);
            tasks.Add(TissHttp.ExecuteAsync(http => GuideEndpoints.UpdateAsync(http, db, s.Provider, guide, PutKeepingTheLink(plan), Now, Ct)));
        }
        for (var i = 0; i < 6; i++)
        {
            var (db, n) = (contexts[6 + i], i + 1);
            tasks.Add(TissHttp.ExecuteAsync(http => AuthorizationEndpoints.UpdateAsync(http, db, s.Provider, s.Patient, authorization, Request(n), Now, Ct)));
        }
        var answers = await Task.WhenAll(tasks);

        // Assert
        foreach (var db in contexts)
        {
            await db.DisposeAsync();
        }
        answers.Select(a => a.Status).Should().AllBeEquivalentTo(StatusCodes.Status200OK);
    }
}
