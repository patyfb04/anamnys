using Anamnys.Server.Tiss;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static Anamnys.Tests.Tiss.TissScene;

namespace Anamnys.Tests.Tiss;

// design/specs/2026-11-28-tiss-guides-design.md §3 "Patient plans": provider-scoped, one primary per patient, delete refused
// while guides use the plan, no new plan at an archived insurer. The audit carries ids only, never the card number.
[Collection(SharedAppHostCollection.Name)]
public class PatientPlanEndpointTests(SharedAppHostFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Plans_CreateListUpdate_KeepOnePrimaryAndAnswerTheirShapes()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var second = await s.AddInsurerAsync(s.Provider, "SulAmérica", Ct);
        await using var db = s.CreateDbContext();
        var body = new PlanRequest(s.Insurer, " 0001234567890 ", "Básico", new DateOnly(2027, 12, 31), true);

        // Act
        var first = await TissHttp.ExecuteAsync(http => PatientPlanEndpoints.CreateAsync(http, db, s.Provider, s.Patient, body, Now, Ct));
        var firstId = first.Json.GetProperty("id").GetGuid();
        var other = await TissHttp.ExecuteAsync(http => PatientPlanEndpoints.CreateAsync(http, db, s.Provider, s.Patient,
            body with { InsurerId = second, CardNumber = "999", PlanName = null, ValidUntil = null }, Now, Ct));
        var otherId = other.Json.GetProperty("id").GetGuid();
        var updated = await TissHttp.ExecuteAsync(http => PatientPlanEndpoints.UpdateAsync(http, db, s.Provider, s.Patient, firstId,
            body with { IsPrimary = false, PlanName = "Plus" }, Now, Ct));
        var list = await TissHttp.ExecuteAsync(http => PatientPlanEndpoints.ListAsync(http, db, s.Provider, s.Patient, Ct));

        // Assert
        first.Status.Should().Be(StatusCodes.Status201Created);
        first.CacheControl.Should().Be("no-store");
        first.Json.EnumerateObject().Select(p => p.Name).Should().Equal(
            "id", "insurerId", "insurerName", "insurerArchived", "cardNumber", "planName", "validUntil", "isPrimary", "createdAt", "guideCount");
        first.Json.GetProperty("cardNumber").GetString().Should().Be("0001234567890");
        first.Json.GetProperty("createdAt").GetDateTimeOffset().Should().Be(Now);
        other.Status.Should().Be(StatusCodes.Status201Created);
        updated.Status.Should().Be(StatusCodes.Status200OK);
        updated.Json.GetProperty("planName").GetString().Should().Be("Plus");
        var rows = list.Json.EnumerateArray().ToList();
        rows.Select(r => r.GetProperty("id").GetGuid()).Should().Equal(otherId, firstId);
        rows.Select(r => r.GetProperty("isPrimary").GetBoolean()).Should().Equal(true, false);
        var audit = await s.AuditAsync("patient_plan_changed", Ct);
        audit.Should().BeEquivalentTo(
            $"created  {firstId}", $"created  {otherId}", $"updated  {firstId}");
        audit.Should().NotContain(a => a.Contains("0001234567890"));
    }

    [Fact]
    public async Task Plans_ConcurrentPrimaries_BothSucceedAndOneStaysPrimary()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var second = await s.AddInsurerAsync(s.Provider, "SulAmérica", Ct);
        var contexts = Enumerable.Range(0, 6).Select(_ => s.CreateDbContext()).ToList();

        // Act
        var answers = await Task.WhenAll(contexts.Select((db, i) => TissHttp.ExecuteAsync(http => PatientPlanEndpoints.CreateAsync(
            http, db, s.Provider, s.Patient, new PlanRequest(i % 2 == 0 ? s.Insurer : second, $"{i}", null, null, true), Now, Ct))));

        // Assert
        foreach (var db in contexts)
        {
            await db.DisposeAsync();
        }
        answers.Select(a => a.Status).Should().AllBeEquivalentTo(StatusCodes.Status201Created);
        (await s.Db.CountAsync("""SELECT count(*) FROM "PatientPlans" WHERE "IsPrimary" """, Ct)).Should().Be(1);
        (await s.Db.CountAsync("""SELECT count(*) FROM "PatientPlans" """, Ct)).Should().Be(6);
    }

    [Fact]
    public async Task Plans_UniqueViolationOnPrimary_Is409PrimaryConflict()
    {
        // Arrange: the database raises the unique violation the lock normally prevents (a writer that bypassed it).
        await using var s = await CreateAsync(fixture, Ct);
        var existing = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, false, Ct);
        await s.Db.ExecuteAsync(
            """
            CREATE FUNCTION "refuse_plans"() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'dup' USING ERRCODE = '23505'; END $$;
            CREATE TRIGGER "PatientPlans_refuse" BEFORE INSERT OR UPDATE ON "PatientPlans" FOR EACH ROW EXECUTE FUNCTION "refuse_plans"();
            """, Ct);
        await using var db = s.CreateDbContext();
        var body = new PlanRequest(s.Insurer, "123", null, null, true);

        // Act
        var created = await TissHttp.ExecuteAsync(http => PatientPlanEndpoints.CreateAsync(http, db, s.Provider, s.Patient, body, Now, Ct));
        var updated = await TissHttp.ExecuteAsync(http => PatientPlanEndpoints.UpdateAsync(http, db, s.Provider, s.Patient, existing, body, Now, Ct));

        // Assert
        created.Status.Should().Be(StatusCodes.Status409Conflict);
        created.Code.Should().Be("primary_conflict");
        updated.Status.Should().Be(StatusCodes.Status409Conflict);
        updated.Code.Should().Be("primary_conflict");
    }

    [Fact]
    public async Task Plans_InvalidOrForeign_AreRefused()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var archived = await s.AddInsurerAsync(s.Provider, "Arquivada", Ct);
        await s.Db.ExecuteAsync("""UPDATE "Insurers" SET "ArchivedAt" = now() WHERE "Id" = @i""", Ct, ("i", archived));
        await using var db = s.CreateDbContext();
        var body = new PlanRequest(s.Insurer, "123", null, null, false);

        // Act
        var foreignPatient = await TissHttp.ExecuteAsync(http => PatientPlanEndpoints.CreateAsync(http, db, s.Provider, s.OtherPatient, body, Now, Ct));
        var foreignList = await TissHttp.ExecuteAsync(http => PatientPlanEndpoints.ListAsync(http, db, s.OtherProvider, s.Patient, Ct));
        var foreignInsurer = await TissHttp.ExecuteAsync(http => PatientPlanEndpoints.CreateAsync(http, db, s.Provider, s.Patient,
            body with { InsurerId = s.OtherInsurer }, Now, Ct));
        var archivedInsurer = await TissHttp.ExecuteAsync(http => PatientPlanEndpoints.CreateAsync(http, db, s.Provider, s.Patient,
            body with { InsurerId = archived }, Now, Ct));
        var longCard = await TissHttp.ExecuteAsync(http => PatientPlanEndpoints.CreateAsync(http, db, s.Provider, s.Patient,
            body with { CardNumber = new string('1', 21) }, Now, Ct));
        var noCard = await TissHttp.ExecuteAsync(http => PatientPlanEndpoints.CreateAsync(http, db, s.Provider, s.Patient,
            body with { CardNumber = "  " }, Now, Ct));
        var wrongPatient = await TissHttp.ExecuteAsync(http => PatientPlanEndpoints.UpdateAsync(http, db, s.Provider, Guid.NewGuid(), plan, body, Now, Ct));
        var foreignDelete = await TissHttp.ExecuteAsync(http => PatientPlanEndpoints.DeleteAsync(http, db, s.OtherProvider, s.Patient, plan, Now, Ct));

        // Assert
        foreignPatient.Status.Should().Be(StatusCodes.Status404NotFound);
        foreignList.Status.Should().Be(StatusCodes.Status404NotFound);
        foreignInsurer.Status.Should().Be(StatusCodes.Status400BadRequest);
        foreignInsurer.Code.Should().Be("invalid_insurer");
        archivedInsurer.Status.Should().Be(StatusCodes.Status409Conflict);
        archivedInsurer.Code.Should().Be("insurer_archived");
        longCard.Code.Should().Be("invalid_card");
        noCard.Code.Should().Be("invalid_card");
        wrongPatient.Status.Should().Be(StatusCodes.Status404NotFound);
        foreignDelete.Status.Should().Be(StatusCodes.Status404NotFound);
        (await s.Db.CountAsync("""SELECT count(*) FROM "PatientPlans" """, Ct)).Should().Be(1);
    }

    [Fact]
    public async Task Delete_PlanWithGuides_Is409_UnusedPlanIsDeleted()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var used = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var unused = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, false, Ct, card: "2");
        await s.AddGuideAsync(s.Provider, s.Patient, used, s.Insurer, Ct);
        var nova = await s.AddInsurerAsync(s.Provider, "Nova", Ct);
        await using var db = s.CreateDbContext();

        // Act
        var inUse = await TissHttp.ExecuteAsync(http => PatientPlanEndpoints.DeleteAsync(http, db, s.Provider, s.Patient, used, Now, Ct));
        var changeInsurer = await TissHttp.ExecuteAsync(http => PatientPlanEndpoints.UpdateAsync(http, db, s.Provider, s.Patient, used,
            new PlanRequest(nova, "1", null, null, true), Now, Ct));
        var deleted = await TissHttp.ExecuteAsync(http => PatientPlanEndpoints.DeleteAsync(http, db, s.Provider, s.Patient, unused, Now, Ct));

        // Assert
        inUse.Status.Should().Be(StatusCodes.Status409Conflict);
        inUse.Code.Should().Be("plan_in_use");
        changeInsurer.Status.Should().Be(StatusCodes.Status409Conflict);
        changeInsurer.Code.Should().Be("plan_in_use");
        deleted.Status.Should().Be(StatusCodes.Status204NoContent);
        (await db.PatientPlans.AsNoTracking().Select(p => p.Id).ToListAsync(Ct)).Should().Equal(used);
        (await s.AuditAsync("patient_plan_changed", Ct)).Should().Equal($"deleted  {unused}");
    }
}
