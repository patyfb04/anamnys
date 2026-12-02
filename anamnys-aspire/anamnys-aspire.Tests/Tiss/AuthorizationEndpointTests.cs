using System.Net;
using System.Net.Http.Json;
using Anamnys.Server.Tiss;
using Anamnys.Tests.Auth;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static Anamnys.Tests.Tiss.TissScene;

namespace Anamnys.Tests.Tiss;

// design/specs/2026-12-02-insurer-authorizations-design.md §3 "Endpoints": provider-scoped (401 without a session, another
// provider's or a discarded patient 404), no-store, audited authorization_changed with the id only, performed and balance computed
// from the linked guides (any status), 409 in_use while guides are linked, and the calendar forecast.
[Collection(SharedAppHostCollection.Name)]
public class AuthorizationEndpointTests(SharedAppHostFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string AnyId = "00000000-0000-0000-0000-000000000001";

    private static AuthorizationRequest Body(Guid plan, string number = "SENHA1") => new(
        plan, "50000470", number, Today.AddDays(-31), 12, Today.AddDays(-30), Today.AddDays(60), "Renovação");

    [Theory]
    [InlineData("GET", "authorizations")]
    [InlineData("GET", "patients/" + AnyId + "/authorizations")]
    [InlineData("GET", "patients/" + AnyId + "/authorizations/forecast?from=2026-11-01&to=2026-11-30")]
    [InlineData("POST", "patients/" + AnyId + "/authorizations")]
    [InlineData("PUT", "patients/" + AnyId + "/authorizations/" + AnyId)]
    [InlineData("DELETE", "patients/" + AnyId + "/authorizations/" + AnyId)]
    public async Task Route_WithoutSession_Returns401(string method, string path)
    {
        // Arrange
        using var client = new HttpClient { BaseAddress = TissHttp.ProviderBaseAddress };
        await BrowserSession.WaitForDevServerAsync(client, "/provider/", Ct);
        using var request = new HttpRequestMessage(new HttpMethod(method), "/api/phi/" + path);
        if (method is "POST" or "PUT")
        {
            request.Content = JsonContent.Create(new { });
        }

        // Act
        using var response = await client.SendAsync(request, Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Create_ValidRequest_AnswersItsShapeAndAuditsTheIdOnly()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var created = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.CreateAsync(
            http, db, s.Provider, s.Patient, Body(plan, " SENHA-77 "), Now, Ct));
        var id = created.Json.GetProperty("id").GetGuid();
        var list = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.ListAsync(http, db, s.Provider, s.Patient, Now, Ct));

        // Assert
        created.Status.Should().Be(StatusCodes.Status201Created);
        created.CacheControl.Should().Be("no-store");
        created.Json.EnumerateObject().Select(p => p.Name).Should().Equal(
            "id", "patientPlanId", "insurerName", "procedureCode", "number", "authorizationDate", "sessionsAuthorized", "performed", "balance",
            "validFrom", "validUntil", "status", "note", "patientId", "patientName", "planName", "insurerId", "procedureDescription");
        created.Json.GetProperty("patientPlanId").GetGuid().Should().Be(plan);
        created.Json.GetProperty("insurerName").GetString().Should().Be("Unimed");
        created.Json.GetProperty("insurerId").GetGuid().Should().Be(s.Insurer);
        created.Json.GetProperty("number").GetString().Should().Be("SENHA-77");
        created.Json.GetProperty("authorizationDate").GetString().Should().Be(Today.AddDays(-31).ToString("yyyy-MM-dd"));
        created.Json.GetProperty("sessionsAuthorized").GetInt32().Should().Be(12);
        created.Json.GetProperty("performed").GetInt32().Should().Be(0);
        created.Json.GetProperty("balance").GetInt32().Should().Be(12);
        created.Json.GetProperty("status").GetString().Should().Be("ativa");
        created.Json.GetProperty("note").GetString().Should().Be("Renovação");
        created.Json.GetProperty("procedureDescription").GetString().Should().Be("Sessão de psicoterapia individual por psicólogo");
        list.CacheControl.Should().Be("no-store");
        list.Json.EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).Should().Equal(id);
        var audit = await s.AuditAsync("authorization_changed", Ct);
        audit.Should().Equal($"created  {id}");
        audit.Should().NotContain(a => a.Contains("SENHA"));
    }

    [Fact]
    public async Task Create_InvalidOrForeign_IsRefused()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var otherPlan = await s.AddPlanAsync(s.OtherProvider, s.OtherPatient, s.OtherInsurer, true, Ct);
        var siblingPatient = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);
        var siblingPlan = await s.AddPlanAsync(s.Provider, siblingPatient, s.Insurer, true, Ct);
        await using var db = s.CreateDbContext();
        var body = Body(plan);
        async Task<Answer> Post(AuthorizationRequest? b, Guid? patient = null, Guid? provider = null) =>
            await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.CreateAsync(http, db, provider ?? s.Provider, patient ?? s.Patient, b, Now, Ct));

        // Act
        var noBody = await Post(null);
        var noPlan = await Post(body with { PatientPlanId = null });
        var foreignPlan = await Post(body with { PatientPlanId = otherPlan });
        var otherPatientsPlan = await Post(body with { PatientPlanId = siblingPlan });
        var unknownCode = await Post(body with { ProcedureCode = "12345678" });
        var otherProfession = await Post(body with { ProcedureCode = "50000144" });
        var noCode = await Post(body with { ProcedureCode = " " });
        var blankNumber = await Post(body with { Number = "  " });
        var longNumber = await Post(body with { Number = new string('9', 21) });
        var noDate = await Post(body with { AuthorizationDate = null });
        var futureDate = await Post(body with { AuthorizationDate = Today.AddDays(1) });
        var zeroSessions = await Post(body with { SessionsAuthorized = 0 });
        var hugeSessions = await Post(body with { SessionsAuthorized = 1000 });
        var noValidity = await Post(body with { ValidFrom = null });
        var backwards = await Post(body with { ValidFrom = Today.AddDays(5), ValidUntil = Today.AddDays(4) });
        var longNote = await Post(body with { Note = new string('n', 201) });
        var foreignPatient = await Post(body, provider: s.OtherProvider);
        var unknownPatient = await Post(body, patient: Guid.NewGuid());
        var first = await Post(body);
        var duplicate = await Post(body with { Note = null });

        // Assert
        foreach (var refused in new[] { noBody, noPlan, foreignPlan, otherPatientsPlan })
        {
            refused.Status.Should().Be(StatusCodes.Status400BadRequest);
            refused.Code.Should().Be("invalid_plan");
        }
        unknownCode.Code.Should().Be("invalid_procedure");
        otherProfession.Code.Should().Be("invalid_procedure");
        noCode.Code.Should().Be("invalid_procedure");
        blankNumber.Code.Should().Be("invalid_number");
        longNumber.Code.Should().Be("invalid_number");
        noDate.Code.Should().Be("invalid_authorization_date");
        futureDate.Code.Should().Be("invalid_authorization_date");
        zeroSessions.Code.Should().Be("invalid_sessions");
        hugeSessions.Code.Should().Be("invalid_sessions");
        noValidity.Code.Should().Be("invalid_validity");
        backwards.Code.Should().Be("invalid_validity");
        longNote.Code.Should().Be("invalid_note");
        foreignPatient.Status.Should().Be(StatusCodes.Status404NotFound);
        unknownPatient.Status.Should().Be(StatusCodes.Status404NotFound);
        first.Status.Should().Be(StatusCodes.Status201Created);
        duplicate.Status.Should().Be(StatusCodes.Status409Conflict);
        duplicate.Code.Should().Be("duplicate_number");
        (await s.AuditAsync("authorization_changed", Ct)).Should().HaveCount(1);
        (await s.Db.CountAsync("""SELECT count(*) FROM "InsurerAuthorizations" """, Ct)).Should().Be(1);
    }

    [Fact]
    public async Task Create_PhysiotherapyCodeOnACrefitoProvider_IsAccepted_PsychologyCodeIsNot()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct, councilType: "CREFITO");
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var physio = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.CreateAsync(
            http, db, s.Provider, s.Patient, Body(plan) with { ProcedureCode = "50000144" }, Now, Ct));
        var psychology = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.CreateAsync(
            http, db, s.Provider, s.Patient, Body(plan, "OUTRA"), Now, Ct));

        // Assert
        physio.Status.Should().Be(StatusCodes.Status201Created);
        psychology.Code.Should().Be("invalid_procedure");
    }

    [Fact]
    public async Task List_PerPatientAndAll_AreScopedFilteredAndComputeStatusFromLinkedGuides()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var secondInsurer = await s.AddInsurerAsync(s.Provider, "SulAmérica", Ct);
        var secondPlan = await s.AddPlanAsync(s.Provider, s.Patient, secondInsurer, false, Ct, card: "2");
        var otherPlan = await s.AddPlanAsync(s.OtherProvider, s.OtherPatient, s.OtherInsurer, true, Ct);
        var active = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "ATIVA", sessions: 12);
        var lowBalance = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "ESGOTADA", sessions: 12, until: Today.AddDays(90));
        var expiring = await s.AddAuthorizationAsync(s.Provider, s.Patient, secondPlan, secondInsurer, Ct, number: "VENCE", sessions: 12, until: Today.AddDays(15));
        var closed = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "FIM", sessions: 12, until: Today.AddDays(-1));
        await s.AddAuthorizationAsync(s.OtherProvider, s.OtherPatient, otherPlan, s.OtherInsurer, Ct, number: "ALHEIA");
        foreach (var (status, batch) in new[] { ("draft", false), ("ready", true), ("submitted", true) })
        {
            var guideBatch = batch ? await s.AddBatchAsync(s.Provider, s.Insurer, Ct) : (Guid?)null;
            for (var i = 0; i < 4; i++)
            {
                var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: status, batch: guideBatch);
                await s.LinkGuideAsync(guide, lowBalance, Ct);
            }
        }
        // 12 guides linked of 12 authorized, spread over three statuses: balance 0.
        await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var perPatient = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.ListAsync(http, db, s.Provider, s.Patient, Now, Ct));
        var all = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.ListAllAsync(http, db, s.Provider, null, null, Now, Ct));
        var alerts = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.ListAllAsync(http, db, s.Provider, "alerta", null, Now, Ct));
        var closedOnly = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.ListAllAsync(http, db, s.Provider, "encerrada", null, Now, Ct));
        var byInsurer = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.ListAllAsync(http, db, s.Provider, null, secondInsurer, Now, Ct));
        var badStatus = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.ListAllAsync(http, db, s.Provider, "x", null, Now, Ct));
        var foreign = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.ListAsync(http, db, s.OtherProvider, s.Patient, Now, Ct));
        var otherAll = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.ListAllAsync(http, db, s.OtherProvider, null, null, Now, Ct));
        await s.Db.MarkDiscardedAsync(s.Patient, Now, Ct);
        var afterDiscard = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.ListAllAsync(http, db, s.Provider, null, null, Now, Ct));

        // Assert
        (string Number, int Performed, int Balance, string Status) Row(System.Text.Json.JsonElement e) => (
            e.GetProperty("number").GetString()!, e.GetProperty("performed").GetInt32(), e.GetProperty("balance").GetInt32(),
            e.GetProperty("status").GetString()!);
        perPatient.Json.EnumerateArray().Select(Row).Should().Equal(
            ("ESGOTADA", 12, 0, "encerrada"), ("ATIVA", 0, 12, "ativa"), ("VENCE", 0, 12, "alerta"), ("FIM", 0, 12, "encerrada"));
        all.Json.EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).Should().BeEquivalentTo([active, lowBalance, expiring, closed]);
        alerts.Json.EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).Should().Equal(expiring);
        closedOnly.Json.EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).Should().BeEquivalentTo([lowBalance, closed]);
        byInsurer.Json.EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).Should().Equal(expiring);
        badStatus.Status.Should().Be(StatusCodes.Status400BadRequest);
        badStatus.Code.Should().Be("invalid_status");
        foreign.Status.Should().Be(StatusCodes.Status404NotFound);
        otherAll.Json.EnumerateArray().Select(r => r.GetProperty("number").GetString()).Should().Equal("ALHEIA");
        afterDiscard.Json.GetArrayLength().Should().Be(0);
        all.CacheControl.Should().Be("no-store");
    }

    [Fact]
    public async Task Status_TwelveSessionsTenGuidesFifteenDaysLeft_IsAlertaThroughTheList()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var authorization = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, sessions: 12, until: Today.AddDays(15));
        for (var i = 0; i < 10; i++)
        {
            var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct);
            await s.LinkGuideAsync(guide, authorization, Ct);
        }
        await using var db = s.CreateDbContext();

        // Act
        var list = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.ListAsync(http, db, s.Provider, s.Patient, Now, Ct));

        // Assert
        var row = list.Json.EnumerateArray().Single();
        row.GetProperty("performed").GetInt32().Should().Be(10);
        row.GetProperty("balance").GetInt32().Should().Be(2);
        row.GetProperty("status").GetString().Should().Be("alerta");
    }

    [Fact]
    public async Task Update_ValidEdit_ChangesTheRowAndOnlyDraftGuidesFollowTheNumber()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var authorization = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "ANTIGA");
        var draft = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct);
        var batch = await s.AddBatchAsync(s.Provider, s.Insurer, Ct);
        var ready = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: "ready", batch: batch);
        await s.LinkGuideAsync(draft, authorization, Ct);
        await s.LinkGuideAsync(ready, authorization, Ct);
        await s.Db.ExecuteAsync("""UPDATE "TissGuides" SET "AuthorizationNumber" = 'ANTIGA', "AuthorizationDate" = @d""", Ct, ("d", Today.AddDays(-31)));
        await using var db = s.CreateDbContext();
        var body = Body(plan, "NOVA") with { SessionsAuthorized = 20, ValidUntil = Today.AddDays(90), Note = null, AuthorizationDate = Today.AddDays(-20) };

        // Act
        var answer = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.UpdateAsync(http, db, s.Provider, s.Patient, authorization, body, Now, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status200OK);
        answer.CacheControl.Should().Be("no-store");
        answer.Json.GetProperty("number").GetString().Should().Be("NOVA");
        answer.Json.GetProperty("sessionsAuthorized").GetInt32().Should().Be(20);
        answer.Json.GetProperty("performed").GetInt32().Should().Be(2);
        answer.Json.GetProperty("balance").GetInt32().Should().Be(18);
        answer.Json.GetProperty("note").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        var guides = await s.Db.CountAsync(
            """SELECT count(*) FROM "TissGuides" WHERE "Id" = @g AND "AuthorizationNumber" = 'NOVA' AND "AuthorizationDate" = @d""", Ct,
            ("g", draft), ("d", Today.AddDays(-20)));
        guides.Should().Be(1);
        (await s.Db.CountAsync("""SELECT count(*) FROM "TissGuides" WHERE "Id" = @g AND "AuthorizationNumber" = 'ANTIGA'""", Ct, ("g", ready))).Should().Be(1);
        (await s.AuditAsync("authorization_changed", Ct)).Should().Equal($"updated  {authorization}");
    }

    [Fact]
    public async Task Update_RefusalsAndForeign_AreAnswered()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var secondInsurer = await s.AddInsurerAsync(s.Provider, "SulAmérica", Ct);
        var secondPlan = await s.AddPlanAsync(s.Provider, s.Patient, secondInsurer, false, Ct, card: "2");
        var authorization = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "A", sessions: 12);
        await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "B", sessions: 12);
        var emptyAuthorization = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "C", sessions: 12);
        for (var i = 0; i < 3; i++)
        {
            var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, serviceDate: Today.AddDays(-2));
            await s.LinkGuideAsync(guide, authorization, Ct);
        }
        await using var db = s.CreateDbContext();
        async Task<Answer> Put(Guid id, AuthorizationRequest b, Guid? provider = null, Guid? patient = null) =>
            await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.UpdateAsync(http, db, provider ?? s.Provider, patient ?? s.Patient, id, b, Now, Ct));
        var body = Body(plan, "A");

        // Act
        var below = await Put(authorization, body with { SessionsAuthorized = 2 });
        var changePlan = await Put(authorization, body with { PatientPlanId = secondPlan });
        var changeCode = await Put(authorization, body with { ProcedureCode = "50001183" });
        var excludes = await Put(authorization, body with { ValidFrom = Today.AddDays(-1) });
        var duplicate = await Put(authorization, body with { Number = "B" });
        var invalid = await Put(authorization, body with { SessionsAuthorized = 0 });
        var foreign = await Put(authorization, body, provider: s.OtherProvider, patient: s.OtherPatient);
        var wrongPatient = await Put(authorization, body, patient: s.OtherPatient);
        var unknown = await Put(Guid.NewGuid(), body);
        var exactlyPerformed = await Put(authorization, body with { SessionsAuthorized = 3 });
        var movedFree = await Put(emptyAuthorization, Body(secondPlan, "C") with { ProcedureCode = "50001183" });

        // Assert
        below.Status.Should().Be(StatusCodes.Status400BadRequest);
        below.Code.Should().Be("invalid_sessions");
        changePlan.Status.Should().Be(StatusCodes.Status409Conflict);
        changePlan.Code.Should().Be("in_use");
        changeCode.Code.Should().Be("in_use");
        excludes.Code.Should().Be("invalid_validity");
        duplicate.Status.Should().Be(StatusCodes.Status409Conflict);
        duplicate.Code.Should().Be("duplicate_number");
        invalid.Code.Should().Be("invalid_sessions");
        foreign.Status.Should().Be(StatusCodes.Status404NotFound);
        wrongPatient.Status.Should().Be(StatusCodes.Status404NotFound);
        unknown.Status.Should().Be(StatusCodes.Status404NotFound);
        exactlyPerformed.Status.Should().Be(StatusCodes.Status200OK);
        exactlyPerformed.Json.GetProperty("balance").GetInt32().Should().Be(0);
        exactlyPerformed.Json.GetProperty("status").GetString().Should().Be("encerrada");
        movedFree.Status.Should().Be(StatusCodes.Status200OK);
        movedFree.Json.GetProperty("patientPlanId").GetGuid().Should().Be(secondPlan);
        movedFree.Json.GetProperty("insurerName").GetString().Should().Be("SulAmérica");
        (await s.AuditAsync("authorization_changed", Ct)).Should().BeEquivalentTo([$"updated  {authorization}", $"updated  {emptyAuthorization}"]);
    }

    [Fact]
    public async Task Delete_FreeAuthorization_Removes_ButOneWithLinkedGuidesIs409InUse()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var free = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "LIVRE");
        var used = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "USADA");
        var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct);
        await s.LinkGuideAsync(guide, used, Ct);
        await s.Db.ExecuteAsync("""
            INSERT INTO "Notifications" ("ProviderId","Kind","SubjectType","SubjectId","Channel","ScheduledFor","SentAt","DeliveryStatus","DedupeKey")
            VALUES (@p, 'authorization_closed', 'insurer_authorization', @a, 'in_app', now(), now(), 'sent', @k)
            """, Ct, ("p", s.Provider), ("a", free), ("k", $"authorization_closed:{free}"));
        await using var db = s.CreateDbContext();

        // Act
        var foreign = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.DeleteAsync(http, db, s.OtherProvider, s.OtherPatient, free, Now, Ct));
        var wrongPatient = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.DeleteAsync(http, db, s.Provider, s.OtherPatient, free, Now, Ct));
        var inUse = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.DeleteAsync(http, db, s.Provider, s.Patient, used, Now, Ct));
        var removed = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.DeleteAsync(http, db, s.Provider, s.Patient, free, Now, Ct));
        var again = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.DeleteAsync(http, db, s.Provider, s.Patient, free, Now, Ct));

        // Assert
        foreign.Status.Should().Be(StatusCodes.Status404NotFound);
        wrongPatient.Status.Should().Be(StatusCodes.Status404NotFound);
        inUse.Status.Should().Be(StatusCodes.Status409Conflict);
        inUse.Code.Should().Be("in_use");
        removed.Status.Should().Be(StatusCodes.Status204NoContent);
        removed.CacheControl.Should().Be("no-store");
        again.Status.Should().Be(StatusCodes.Status404NotFound);
        (await s.Db.CountAsync("""SELECT count(*) FROM "InsurerAuthorizations" """, Ct)).Should().Be(1);
        (await s.Db.CountAsync("""SELECT count(*) FROM "Notifications" WHERE "SubjectType" = 'insurer_authorization' """, Ct)).Should().Be(0);
        (await s.AuditAsync("authorization_changed", Ct)).Should().Equal($"deleted  {free}");
    }

    [Fact]
    public async Task PatientPlan_WithAuthorizations_CannotBeDeletedNorChangeInsurer()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var secondInsurer = await s.AddInsurerAsync(s.Provider, "SulAmérica", Ct);
        await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var delete = await TissHttp.ExecuteAsync(http => PatientPlanEndpoints.DeleteAsync(http, db, s.Provider, s.Patient, plan, Now, Ct));
        var move = await TissHttp.ExecuteAsync(http => PatientPlanEndpoints.UpdateAsync(
            http, db, s.Provider, s.Patient, plan, new PlanRequest(secondInsurer, "1", null, null, true), Now, Ct));

        // Assert
        delete.Code.Should().Be("plan_in_use");
        move.Code.Should().Be("plan_in_use");
    }

    private static async Task<(Guid Plan, Guid Authorization)> SeedForecastAsync(TissScene s)
    {
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var authorization = await s.AddAuthorizationAsync(
            s.Provider, s.Patient, plan, s.Insurer, Ct, sessions: 3, from: new DateOnly(2026, 11, 1), until: new DateOnly(2026, 11, 30));
        var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct);
        await s.LinkGuideAsync(guide, authorization, Ct);
        return (plan, authorization);
    }

    [Fact]
    public async Task Forecast_UpcomingAppointmentsBeyondTheBalanceOrTheValidity_Warn()
    {
        // Arrange: balance 2 until 2026-11-30; appointments on the 12th, 17th and 24th, and one after the validity.
        await using var s = await CreateAsync(fixture, Ct);
        var (_, authorization) = await SeedForecastAsync(s);
        DateTimeOffset At(int month, int day) => new(2026, month, day, 17, 0, 0, TimeSpan.Zero);
        await s.Db.AddAppointmentAsync(s.Provider, s.Patient, At(11, 5), "attended", Ct);
        await s.Db.AddAppointmentAsync(s.Provider, s.Patient, At(11, 12), "scheduled", Ct);
        await s.Db.AddAppointmentAsync(s.Provider, s.Patient, At(11, 17), "confirmed", Ct);
        await s.Db.AddAppointmentAsync(s.Provider, s.Patient, At(11, 20), "cancelled", Ct);
        var third = await s.Db.AddAppointmentAsync(s.Provider, s.Patient, At(11, 24), "scheduled", Ct);
        var after = await s.Db.AddAppointmentAsync(s.Provider, s.Patient, At(12, 2), "scheduled", Ct);
        await using var db = s.CreateDbContext();

        // Act
        var all = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.ForecastAsync(http, db, s.Provider, s.Patient, "2026-11-01", "2026-12-31", Now, Ct));
        var narrow = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.ForecastAsync(http, db, s.Provider, s.Patient, "2026-11-12", "2026-11-17", Now, Ct));
        var onlyAfter = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.ForecastAsync(http, db, s.Provider, s.Patient, "2026-12-01", "2026-12-31", Now, Ct));

        // Assert
        all.Status.Should().Be(StatusCodes.Status200OK);
        all.CacheControl.Should().Be("no-store");
        all.Json.EnumerateObject().Select(p => p.Name).Should().Equal("warnings");
        var warnings = all.Json.GetProperty("warnings").EnumerateArray().ToList();
        warnings.Should().HaveCount(2);
        warnings[0].EnumerateObject().Select(p => p.Name).Should().Equal("code", "authorizationId", "appointmentId", "validUntil", "balance");
        warnings[0].GetProperty("code").GetString().Should().Be("over_balance");
        warnings[0].GetProperty("authorizationId").GetGuid().Should().Be(authorization);
        warnings[0].GetProperty("appointmentId").GetGuid().Should().Be(third);
        warnings[0].GetProperty("balance").GetInt32().Should().Be(2);
        warnings[0].GetProperty("validUntil").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        warnings[1].GetProperty("code").GetString().Should().Be("after_validity");
        warnings[1].GetProperty("authorizationId").GetGuid().Should().Be(authorization);
        warnings[1].GetProperty("appointmentId").GetGuid().Should().Be(after);
        warnings[1].GetProperty("validUntil").GetString().Should().Be("2026-11-30");
        warnings[1].GetProperty("balance").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        narrow.Json.GetProperty("warnings").GetArrayLength().Should().Be(0);
        onlyAfter.Json.GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("appointmentId").GetGuid()).Should().Equal(after);
    }

    [Fact]
    public async Task Forecast_NoAuthorizationsAReplacementCoversTheDateOrAnExpiredOne_DoNotWarn()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var bare = await s.Db.AddPatientAsync(s.Provider, "Sem", Ct);
        await s.Db.AddAppointmentAsync(s.Provider, bare, new DateTimeOffset(2026, 11, 21, 17, 0, 0, TimeSpan.Zero), "scheduled", Ct);
        await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "ANTIGA", sessions: 12,
            from: new DateOnly(2026, 6, 1), until: new DateOnly(2026, 9, 30));
        await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "CURTA", sessions: 12,
            from: new DateOnly(2026, 11, 1), until: new DateOnly(2026, 11, 15));
        await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "RENOVADA", sessions: 12,
            from: new DateOnly(2026, 11, 16), until: new DateOnly(2027, 2, 28));
        await s.Db.AddAppointmentAsync(s.Provider, s.Patient, new DateTimeOffset(2026, 11, 20, 17, 0, 0, TimeSpan.Zero), "scheduled", Ct);
        await using var db = s.CreateDbContext();

        // Act
        var none = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.ForecastAsync(http, db, s.Provider, bare, "2026-11-01", "2026-12-31", Now, Ct));
        var renewed = await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.ForecastAsync(http, db, s.Provider, s.Patient, "2026-11-01", "2026-12-31", Now, Ct));

        // Assert
        none.Json.GetProperty("warnings").GetArrayLength().Should().Be(0);
        renewed.Json.GetProperty("warnings").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Forecast_InvalidRangeForeignOrUnknownPatient_IsRefused()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        async Task<Answer> Get(string? from, string? to, Guid? provider = null) =>
            await TissHttp.ExecuteAsync(http => AuthorizationEndpoints.ForecastAsync(http, db, provider ?? s.Provider, s.Patient, from, to, Now, Ct));

        // Act
        var noRange = await Get(null, null);
        var backwards = await Get("2026-11-30", "2026-11-01");
        var malformed = await Get("30/11/2026", "2026-12-01");
        var foreign = await Get("2026-11-01", "2026-11-30", s.OtherProvider);

        // Assert
        noRange.Code.Should().Be("invalid_range");
        backwards.Code.Should().Be("invalid_range");
        malformed.Status.Should().Be(StatusCodes.Status400BadRequest);
        foreign.Status.Should().Be(StatusCodes.Status404NotFound);
    }
}
