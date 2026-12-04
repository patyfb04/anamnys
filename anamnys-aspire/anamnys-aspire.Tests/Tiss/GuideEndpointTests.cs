using System.Text.Json;
using Anamnys.Server.Tiss;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static Anamnys.Tests.Tiss.TissScene;

namespace Anamnys.Tests.Tiss;

// design/specs/2026-11-28-tiss-guides-design.md §3 "Guides": list with filters, detail, edit only while draft (with the
// patient/plan/insurer coherence), "ready" validates the required fields, back to draft only while not in a batch.
[Collection(SharedAppHostCollection.Name)]
public class GuideEndpointTests(SharedAppHostFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ListAndDetail_FiltersAndShapes_AreProviderScoped()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var second = await s.AddInsurerAsync(s.Provider, "Amil", Ct);
        var secondPlan = await s.AddPlanAsync(s.Provider, s.Patient, second, false, Ct, card: "55");
        var draft = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, serviceDate: new DateOnly(2026, 11, 3), number: "1");
        var ready = await s.AddGuideAsync(s.Provider, s.Patient, secondPlan, second, Ct, status: "ready", serviceDate: new DateOnly(2026, 11, 5), number: "2");
        var otherPlan = await s.AddPlanAsync(s.OtherProvider, s.OtherPatient, s.OtherInsurer, true, Ct);
        var foreign = await s.AddGuideAsync(s.OtherProvider, s.OtherPatient, otherPlan, s.OtherInsurer, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var all = await TissHttp.ExecuteAsync(http => GuideEndpoints.ListAsync(http, db, s.Provider, null, null, null, null, Ct));
        var drafts = await TissHttp.ExecuteAsync(http => GuideEndpoints.ListAsync(http, db, s.Provider, "draft", null, null, null, Ct));
        var byInsurer = await TissHttp.ExecuteAsync(http => GuideEndpoints.ListAsync(http, db, s.Provider, null, second, null, null, Ct));
        var byPeriod = await TissHttp.ExecuteAsync(http => GuideEndpoints.ListAsync(http, db, s.Provider, null, null, "2026-11-01", "2026-11-04", Ct));
        var badStatus = await TissHttp.ExecuteAsync(http => GuideEndpoints.ListAsync(http, db, s.Provider, "paid?", null, null, null, Ct));
        var badDate = await TissHttp.ExecuteAsync(http => GuideEndpoints.ListAsync(http, db, s.Provider, null, null, "ontem", null, Ct));
        var detail = await TissHttp.ExecuteAsync(http => GuideEndpoints.GetAsync(http, db, s.Provider, draft, Ct));
        var foreignDetail = await TissHttp.ExecuteAsync(http => GuideEndpoints.GetAsync(http, db, s.Provider, foreign, Ct));

        // Assert
        all.CacheControl.Should().Be("no-store");
        all.Json.EnumerateArray().Select(g => g.GetProperty("id").GetGuid()).Should().Equal(ready, draft);
        all.Json[0].EnumerateObject().Select(p => p.Name).Should().Equal(
            "id", "guideNumber", "status", "noteId", "patientId", "patientName", "insurerId", "insurerName", "procedureCode",
            "procedureDescription", "serviceDate", "durationMinutes", "quantity", "unitValue", "totalValue", "batchId", "readyAt", "createdAt", "warnings", "pendingWarnings", "returnedAt", "denials", "paidAmount");
        drafts.Json.EnumerateArray().Select(g => g.GetProperty("id").GetGuid()).Should().Equal(draft);
        byInsurer.Json.EnumerateArray().Select(g => g.GetProperty("id").GetGuid()).Should().Equal(ready);
        byPeriod.Json.EnumerateArray().Select(g => g.GetProperty("id").GetGuid()).Should().Equal(draft);
        badStatus.Code.Should().Be("invalid_status");
        badDate.Code.Should().Be("invalid_range");
        detail.CacheControl.Should().Be("no-store");
        detail.Json.EnumerateObject().Select(p => p.Name).Should().Equal(
            "id", "guideNumber", "status", "noteId", "sessionId", "patientId", "patientName", "patientPlanId", "plan", "insurerId",
            "insurerName", "procedureCode", "procedureDescription", "serviceDate", "durationMinutes", "quantity", "unitValue",
            "totalValue", "cid10", "authorizationNumber", "authorizationDate", "authorizationId", "authorizationBalance", "batchId", "readyAt", "submittedAt", "createdAt", "suggestedUnitValue",
            "missingFields", "warnings", "pendingWarnings", "returnedAt", "denials", "paidAmount");
        detail.Json.GetProperty("patientName").GetString().Should().Be("Ana Silva");
        detail.Json.GetProperty("plan").GetProperty("cardNumber").GetString().Should().Be("0001234567890");
        detail.Json.GetProperty("procedureDescription").GetString().Should().Be("Sessão de psicoterapia individual por psicólogo");
        detail.Json.GetProperty("serviceDate").GetString().Should().Be("2026-11-03");
        detail.Json.GetProperty("totalValue").GetDecimal().Should().Be(150m);
        detail.Json.GetProperty("missingFields").GetArrayLength().Should().Be(0);
        foreignDetail.Status.Should().Be(StatusCodes.Status404NotFound);
    }

    [Fact]
    public async Task Update_Draft_SavesCoherentFieldsAndAudits()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var second = await s.AddInsurerAsync(s.Provider, "Amil", Ct);
        var secondPlan = await s.AddPlanAsync(s.Provider, s.Patient, second, false, Ct, card: "55");
        await s.AddPriceAsync(s.Provider, second, "50001183", 90m, new DateOnly(2026, 1, 1), Ct);
        var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, value: null);
        await using var db = s.CreateDbContext();
        var body = new GuideUpdateRequest(secondPlan, "50001183", new DateOnly(2026, 11, 9), 45, 2, 95.5m, " f41.1 ", " 123ABC ", new DateOnly(2026, 11, 2));

        // Act
        var saved = await TissHttp.ExecuteAsync(http => GuideEndpoints.UpdateAsync(http, db, s.Provider, guide, body, Now, Ct));
        var foreign = await TissHttp.ExecuteAsync(http => GuideEndpoints.UpdateAsync(http, db, s.OtherProvider, guide, body, Now, Ct));

        // Assert
        saved.Status.Should().Be(StatusCodes.Status200OK);
        saved.CacheControl.Should().Be("no-store");
        saved.Json.GetProperty("insurerId").GetGuid().Should().Be(second);
        saved.Json.GetProperty("patientPlanId").GetGuid().Should().Be(secondPlan);
        saved.Json.GetProperty("cid10").GetString().Should().Be("F41.1");
        saved.Json.GetProperty("authorizationNumber").GetString().Should().Be("123ABC");
        saved.Json.GetProperty("authorizationDate").GetString().Should().Be("2026-11-02");
        saved.Json.GetProperty("totalValue").GetDecimal().Should().Be(191m);
        saved.Json.GetProperty("suggestedUnitValue").GetDecimal().Should().Be(90m);
        foreign.Status.Should().Be(StatusCodes.Status404NotFound);
        var row = await db.TissGuides.AsNoTracking().SingleAsync(g => g.Id == guide, Ct);
        (row.InsurerId, row.PatientPlanId, row.ProcedureCode, row.DurationMinutes, row.Quantity, row.UnitValue)
            .Should().Be((second, secondPlan, "50001183", 45, 2, 95.5m));
        var audit = (await s.AuditAsync("tiss_guide_changed", Ct)).Should().ContainSingle().Subject;
        audit.Should().StartWith($"edited  {guide}");
        audit.Should().NotContain("F41").And.NotContain("95.5").And.NotContain("123ABC");
    }

    [Fact]
    public async Task Update_Incoherent_Invalid_OrNotDraft_IsRefused()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var sibling = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);
        var siblingPlan = await s.AddPlanAsync(s.Provider, sibling, s.Insurer, true, Ct, card: "77");
        var otherPlan = await s.AddPlanAsync(s.OtherProvider, s.OtherPatient, s.OtherInsurer, true, Ct);
        var archived = await s.AddInsurerAsync(s.Provider, "Arquivada", Ct);
        var archivedPlan = await s.AddPlanAsync(s.Provider, s.Patient, archived, false, Ct, card: "88");
        await s.Db.ExecuteAsync("""UPDATE "Insurers" SET "ArchivedAt" = now() WHERE "Id" = @i""", Ct, ("i", archived));
        var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct);
        var ready = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: "ready");
        await s.Db.ExecuteAsync("""UPDATE "TussProcedures" SET "Active" = false WHERE "Code" = '50001248'""", Ct);
        await using var db = s.CreateDbContext();
        var body = new GuideUpdateRequest(plan, "50000470", Today, 50, 1, 150m, null, null);

        async Task<Answer> Put(GuideUpdateRequest b, Guid id) =>
            await TissHttp.ExecuteAsync(http => GuideEndpoints.UpdateAsync(http, db, s.Provider, id, b, Now, Ct));

        // Act
        var siblingAnswer = await Put(body with { PatientPlanId = siblingPlan }, guide);
        var foreignPlan = await Put(body with { PatientPlanId = otherPlan }, guide);
        var archivedAnswer = await Put(body with { PatientPlanId = archivedPlan }, guide);
        var inactive = await Put(body with { ProcedureCode = "50001248" }, guide);
        var unknown = await Put(body with { ProcedureCode = "12345678" }, guide);
        var otherProfession = await Put(body with { ProcedureCode = "50000144" }, guide);
        var future = await Put(body with { ServiceDate = Today.AddDays(1) }, guide);
        var cid = await Put(body with { Cid10 = "F4" }, guide);
        var futureAuthorization = await Put(body with { AuthorizationNumber = "S1", AuthorizationDate = Today.AddDays(1) }, guide);
        var auth = await Put(body with { AuthorizationNumber = new string('9', 21) }, guide);
        var quantity = await Put(body with { Quantity = 0 }, guide);
        var value = await Put(body with { UnitValue = -1m }, guide);
        var duration = await Put(body with { DurationMinutes = 0 }, guide);
        var notDraft = await Put(body, ready);

        // Assert
        siblingAnswer.Code.Should().Be("invalid_plan");
        foreignPlan.Code.Should().Be("invalid_plan");
        archivedAnswer.Status.Should().Be(StatusCodes.Status409Conflict);
        archivedAnswer.Code.Should().Be("insurer_archived");
        inactive.Code.Should().Be("invalid_procedure");
        unknown.Code.Should().Be("invalid_procedure");
        otherProfession.Code.Should().Be("invalid_procedure");
        otherProfession.Status.Should().Be(StatusCodes.Status400BadRequest);
        future.Code.Should().Be("invalid_service_date");
        cid.Code.Should().Be("invalid_cid10");
        futureAuthorization.Code.Should().Be("invalid_authorization_date");
        auth.Code.Should().Be("invalid_authorization_number");
        quantity.Code.Should().Be("invalid_quantity");
        value.Code.Should().Be("invalid_value");
        duration.Code.Should().Be("invalid_duration");
        notDraft.Status.Should().Be(StatusCodes.Status409Conflict);
        notDraft.Code.Should().Be("not_draft");
        (await s.AuditAsync("tiss_guide_changed", Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task Ready_MissingFields_Is422WithTheList_CompleteGuideBecomesReady()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var bare = await s.AddInsurerAsync(s.Provider, "Sem código", Ct, providerCode: null);
        var barePlan = await s.AddPlanAsync(s.Provider, s.Patient, bare, false, Ct, card: "5");
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var incomplete = await s.AddGuideAsync(s.Provider, s.Patient, barePlan, bare, Ct, procedure: null, value: null);
        var complete = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var missing = await TissHttp.ExecuteAsync(http => GuideEndpoints.ReadyAsync(http, db, s.Provider, incomplete, Now, Ct));
        var ok = await TissHttp.ExecuteAsync(http => GuideEndpoints.ReadyAsync(http, db, s.Provider, complete, Now, Ct));
        var again = await TissHttp.ExecuteAsync(http => GuideEndpoints.ReadyAsync(http, db, s.Provider, complete, Now, Ct));
        var foreign = await TissHttp.ExecuteAsync(http => GuideEndpoints.ReadyAsync(http, db, s.OtherProvider, complete, Now, Ct));

        // Assert
        missing.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        missing.Code.Should().Be("missing_fields");
        missing.Json.GetProperty("missingFields").EnumerateArray().Select(e => e.GetString())
            .Should().Equal("insurer_code", "procedure", "value");
        ok.Status.Should().Be(StatusCodes.Status200OK);
        ok.Json.GetProperty("status").GetString().Should().Be("ready");
        ok.Json.GetProperty("readyAt").GetDateTimeOffset().Should().Be(Now);
        again.Code.Should().Be("not_draft");
        foreign.Status.Should().Be(StatusCodes.Status404NotFound);
        (await s.AuditAsync("tiss_guide_changed", Ct)).Should().Equal($"ready  {complete}");
    }

    [Fact]
    public async Task Ready_SnapshotsTheCard_LaterPlanEditsOnlyReachDrafts()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct, card: "111");
        var ready = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct);
        var draft = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct);
        await using var db = s.CreateDbContext();
        (await TissHttp.ExecuteAsync(http => GuideEndpoints.ReadyAsync(http, db, s.Provider, ready, Now, Ct))).Status.Should().Be(StatusCodes.Status200OK);

        // Act
        var edit = await TissHttp.ExecuteAsync(http => PatientPlanEndpoints.UpdateAsync(http, db, s.Provider, s.Patient, plan,
            new PlanRequest(s.Insurer, "222", null, null, true), Now, Ct));
        var readyDetail = await TissHttp.ExecuteAsync(http => GuideEndpoints.GetAsync(http, db, s.Provider, ready, Ct));
        var draftDetail = await TissHttp.ExecuteAsync(http => GuideEndpoints.GetAsync(http, db, s.Provider, draft, Ct));
        var back = await TissHttp.ExecuteAsync(http => GuideEndpoints.BackToDraftAsync(http, db, s.Provider, ready, Now, Ct));

        // Assert
        edit.Status.Should().Be(StatusCodes.Status200OK);
        readyDetail.Json.GetProperty("plan").GetProperty("cardNumber").GetString().Should().Be("111");
        draftDetail.Json.GetProperty("plan").GetProperty("cardNumber").GetString().Should().Be("222");
        back.Json.GetProperty("plan").GetProperty("cardNumber").GetString().Should().Be("222");
        (await db.TissGuides.AsNoTracking().Where(g => g.Id == ready).Select(g => g.CardNumber).SingleAsync(Ct)).Should().BeNull();
    }

    [Fact]
    public async Task Ready_PsychologyCodeOnACrefitoProvider_IsAMissingProcedureProfession()
    {
        // Arrange: the provider switched council after the draft got a psychology code.
        await using var s = await CreateAsync(fixture, Ct, councilType: "CREFITO");
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => GuideEndpoints.ReadyAsync(http, db, s.Provider, guide, Now, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        answer.Json.GetProperty("missingFields").EnumerateArray().Select(e => e.GetString()).Should().Contain("procedure_profession");
    }

    [Fact]
    public async Task Ready_ExpiredPlanOrArchivedInsurer_AreMissingFields()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        await s.Db.ExecuteAsync("""UPDATE "PatientPlans" SET "ValidUntil" = @d WHERE "Id" = @p""", Ct, ("d", Today.AddDays(-5)), ("p", plan));
        await s.Db.ExecuteAsync("""UPDATE "Insurers" SET "ArchivedAt" = now() WHERE "Id" = @i""", Ct, ("i", s.Insurer));
        var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, serviceDate: Today.AddDays(-1));
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => GuideEndpoints.ReadyAsync(http, db, s.Provider, guide, Now, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        answer.Json.GetProperty("missingFields").EnumerateArray().Select(e => e.GetString()).Should().Equal("plan_expired", "insurer_archived");
    }

    [Fact]
    public async Task BackToDraft_BatchedWhileWaitingForTheRow_Is409()
    {
        // Arrange: another transaction puts the ready guide into a batch and holds its row.
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var batch = await s.AddBatchAsync(s.Provider, s.Insurer, Ct);
        var ready = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: "ready");
        await using var other = await s.Db.OpenAsync(Ct);
        await using var tx = await other.BeginTransactionAsync(Ct);
        await using (var batching = new Npgsql.NpgsqlCommand("""UPDATE "TissGuides" SET "BatchId" = @b WHERE "Id" = @g""", other, tx))
        {
            batching.Parameters.AddWithValue("b", batch);
            batching.Parameters.AddWithValue("g", ready);
            await batching.ExecuteNonQueryAsync(Ct);
        }
        await using var db = s.CreateDbContext();

        // Act
        var pending = TissHttp.ExecuteAsync(http => GuideEndpoints.BackToDraftAsync(http, db, s.Provider, ready, Now, Ct));
        await Task.Delay(500, Ct);
        var waited = !pending.IsCompleted;
        await tx.CommitAsync(Ct);
        var answer = await pending;

        // Assert
        waited.Should().BeTrue();
        answer.Status.Should().Be(StatusCodes.Status409Conflict);
        answer.Code.Should().Be("in_batch");
        (await db.TissGuides.AsNoTracking().Where(g => g.Id == ready).Select(g => g.Status).SingleAsync(Ct)).Should().Be("ready");
    }

    [Fact]
    public async Task Ready_ProviderWithoutCbo_ReportsCbo()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await s.Db.ExecuteAsync("""UPDATE "Providers" SET "CboCode" = NULL WHERE "Id" = @p""", Ct, ("p", s.Provider));
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => GuideEndpoints.ReadyAsync(http, db, s.Provider, guide, Now, Ct));

        // Assert
        answer.Json.GetProperty("missingFields").EnumerateArray().Select(e => e.GetString()).Should().Equal("cbo");
    }

    [Fact]
    public async Task BackToDraft_OnlyReadyGuideOutsideABatch()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var batch = await s.AddBatchAsync(s.Provider, s.Insurer, Ct);
        var ready = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: "ready");
        var inBatch = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: "ready", batch: batch);
        var draft = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var back = await TissHttp.ExecuteAsync(http => GuideEndpoints.BackToDraftAsync(http, db, s.Provider, ready, Now, Ct));
        var batched = await TissHttp.ExecuteAsync(http => GuideEndpoints.BackToDraftAsync(http, db, s.Provider, inBatch, Now, Ct));
        var notReady = await TissHttp.ExecuteAsync(http => GuideEndpoints.BackToDraftAsync(http, db, s.Provider, draft, Now, Ct));
        var foreign = await TissHttp.ExecuteAsync(http => GuideEndpoints.BackToDraftAsync(http, db, s.OtherProvider, ready, Now, Ct));

        // Assert
        back.Status.Should().Be(StatusCodes.Status200OK);
        back.Json.GetProperty("status").GetString().Should().Be("draft");
        back.Json.GetProperty("readyAt").ValueKind.Should().Be(JsonValueKind.Null);
        batched.Status.Should().Be(StatusCodes.Status409Conflict);
        batched.Code.Should().Be("in_batch");
        notReady.Code.Should().Be("not_ready");
        foreign.Status.Should().Be(StatusCodes.Status404NotFound);
        (await s.AuditAsync("tiss_guide_changed", Ct)).Should().Equal($"draft  {ready}");
    }
}
