using System.Text.Json;
using Anamnys.Server.Tiss;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using static Anamnys.Tests.Tiss.TissScene;

namespace Anamnys.Tests.Tiss;

// design/specs/2026-12-03-denial-history-design.md §3: GET denial-reasons (search of the Table 38 catalog, active only, limited) and
// GET denials/report (top reasons with count, amounts and recovery rate; totals per insurer; denials with a pending appeal), period by
// the return date (a guide not yet returned counts by its submission date), provider-scoped, no-store.
[Collection(SharedAppHostCollection.Name)]
public class DenialReportTests(SharedAppHostFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(TissScene Scene, Guid Plan)> SceneAsync()
    {
        var s = await CreateAsync(fixture, Ct);
        return (s, await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct));
    }

    // A submitted-and-returned guide of 150 (status follows the denial total), returned on the given date.
    private static async Task<Guid> ReturnedAsync(
        TissScene s, Guid plan, Guid insurer, DateOnly returnedAt, string? procedure = "50000470", Guid? provider = null, Guid? patient = null)
    {
        var guide = await s.AddGuideAsync(provider ?? s.Provider, patient ?? s.Patient, plan, insurer, Ct, status: "submitted", procedure: procedure);
        await s.SetSubmittedAtAsync(guide, returnedAt.ToDateTime(new TimeOnly(12, 0)).AddDays(-3));
        await s.ReturnGuideAsync(guide, "paid", returnedAt);
        return guide;
    }

    [Fact]
    public async Task Reasons_SearchByCodeOrText_ActiveOnly_Limited_NoStore()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await s.Db.ExecuteAsync("""UPDATE "DenialReasons" SET "Active" = false WHERE "Code" = '1002'""", Ct);
        await using var db = s.CreateDbContext();

        // Act
        var byCode = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReasonsAsync(http, db, "1001", null, Ct));
        var byText = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReasonsAsync(http, db, "carteira", null, Ct));
        var byAccentlessText = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReasonsAsync(http, db, "NUMERO DA CARTEIRA", null, Ct));
        var inactive = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReasonsAsync(http, db, "1002", null, Ct));
        var limited = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReasonsAsync(http, db, "", 5, Ct));
        var defaultLimit = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReasonsAsync(http, db, null, null, Ct));
        var badLimit = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReasonsAsync(http, db, "1", 0, Ct));

        // Assert
        byCode.CacheControl.Should().Be("no-store");
        byCode.Json.EnumerateArray().Select(r => r.GetProperty("code").GetString()).Should().Contain("1001");
        byCode.Json[0].EnumerateObject().Select(p => p.Name).Should().Equal("code", "description");
        byText.Json.EnumerateArray().Select(r => r.GetProperty("code").GetString()).Should().Contain("1001");
        byAccentlessText.Json.EnumerateArray().Select(r => r.GetProperty("code").GetString()).Should().Contain("1001");
        inactive.Json.EnumerateArray().Select(r => r.GetProperty("code").GetString()).Should().NotContain("1002");
        limited.Json.GetArrayLength().Should().Be(5);
        defaultLimit.Json.GetArrayLength().Should().Be(20);
        badLimit.Status.Should().Be(StatusCodes.Status400BadRequest);
        badLimit.Code.Should().Be("invalid_limit");
    }

    [Fact]
    public async Task Report_ThreeDenialsOfOneReasonAndOneOfAnother_TopReasonsListsTheFrequentOneFirst()
    {
        // Arrange (the backlog check: the practice's most frequent denial reasons are listed with counts)
        var (s, plan) = await SceneAsync();
        await using var scene = s;
        foreach (var amount in new[] { 10m, 20m, 30m })
        {
            await s.AddDenialAsync(s.Provider, await ReturnedAsync(s, plan, s.Insurer, Today), "1001", amount);
        }
        await s.AddDenialAsync(s.Provider, await ReturnedAsync(s, plan, s.Insurer, Today), "1002", 100m);
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReportAsync(http, db, s.Provider, null, null, null, null, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status200OK);
        answer.CacheControl.Should().Be("no-store");
        answer.Json.EnumerateObject().Select(p => p.Name).Should().Equal("topReasons", "byInsurer", "pendingAppeals");
        var top = answer.Json.GetProperty("topReasons").EnumerateArray().ToList();
        top.Select(r => r.GetProperty("code").GetString()).Should().Equal("1001", "1002");
        top.Select(r => r.GetProperty("count").GetInt32()).Should().Equal(3, 1);
        top[0].EnumerateObject().Select(p => p.Name).Should().Equal("code", "description", "count", "amountDenied", "amountRecovered", "recoveryRate");
        top[0].GetProperty("description").GetString().Should().Be("NÚMERO DA CARTEIRA INVÁLIDO");
        top[0].GetProperty("amountDenied").GetDecimal().Should().Be(60m);
    }

    [Fact]
    public async Task Report_AmountsRecoveryRateAndInsurerTotals_AreComputedFromTheDenials()
    {
        // Arrange: Unimed has four guides of 150 (one still only submitted, one paid in full, two with denials); Amil one with a denial.
        var (s, plan) = await SceneAsync();
        await using var scene = s;
        var amil = await s.AddInsurerAsync(s.Provider, "Amil", Ct);
        var amilPlan = await s.AddPlanAsync(s.Provider, s.Patient, amil, false, Ct, card: "77");
        var g1 = await ReturnedAsync(s, plan, s.Insurer, Today);
        var g2 = await ReturnedAsync(s, plan, s.Insurer, Today);
        await ReturnedAsync(s, plan, s.Insurer, Today);
        var pendingGuide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: "submitted");
        await s.SetSubmittedAtAsync(pendingGuide, Now.AddDays(-1));
        await s.AddDenialAsync(s.Provider, g1, "1001", 100m, appeal: "recovered", recovered: 25m);
        await s.AddDenialAsync(s.Provider, g2, "1001", 120m, appeal: "kept");
        var g4 = await ReturnedAsync(s, amilPlan, amil, Today);
        await s.AddDenialAsync(s.Provider, g4, "1002", 50m);
        await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: "draft");
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReportAsync(http, db, s.Provider, null, null, null, null, Ct));

        // Assert
        var top = answer.Json.GetProperty("topReasons").EnumerateArray().ToDictionary(r => r.GetProperty("code").GetString()!);
        top["1001"].GetProperty("count").GetInt32().Should().Be(2);
        top["1001"].GetProperty("amountDenied").GetDecimal().Should().Be(220m);
        top["1001"].GetProperty("amountRecovered").GetDecimal().Should().Be(25m);
        top["1001"].GetProperty("recoveryRate").GetDecimal().Should().Be(11.36m);
        top["1002"].GetProperty("amountRecovered").GetDecimal().Should().Be(0m);
        top["1002"].GetProperty("recoveryRate").GetDecimal().Should().Be(0m);
        var insurers = answer.Json.GetProperty("byInsurer").EnumerateArray().ToList();
        insurers.Select(i => i.GetProperty("name").GetString()).Should().Equal("Unimed", "Amil");
        insurers[0].EnumerateObject().Select(p => p.Name).Should().Equal("insurerId", "name", "sentAmount", "deniedAmount", "deniedPercent");
        insurers[0].GetProperty("insurerId").GetGuid().Should().Be(s.Insurer);
        insurers[0].GetProperty("sentAmount").GetDecimal().Should().Be(600m);
        insurers[0].GetProperty("deniedAmount").GetDecimal().Should().Be(220m);
        insurers[0].GetProperty("deniedPercent").GetDecimal().Should().Be(36.67m);
        insurers[1].GetProperty("sentAmount").GetDecimal().Should().Be(150m);
        insurers[1].GetProperty("deniedAmount").GetDecimal().Should().Be(50m);
        insurers[1].GetProperty("deniedPercent").GetDecimal().Should().Be(33.33m);
    }

    [Fact]
    public async Task Report_PendingAppeals_ListsDenialsNotYetRecoveredOrKept_OldestFirst()
    {
        // Arrange
        var (s, plan) = await SceneAsync();
        await using var scene = s;
        var older = await ReturnedAsync(s, plan, s.Insurer, Today.AddDays(-20));
        var newer = await ReturnedAsync(s, plan, s.Insurer, Today.AddDays(-2));
        var none = await s.AddDenialAsync(s.Provider, newer, "1001", 40m);
        var sent = await s.AddDenialAsync(s.Provider, older, "1002", 30m, appeal: "sent", sentAt: Today.AddDays(-10));
        await s.AddDenialAsync(s.Provider, older, "1009", 20m, appeal: "recovered", recovered: 20m);
        await s.AddDenialAsync(s.Provider, newer, "1009", 10m, appeal: "kept");
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReportAsync(http, db, s.Provider, null, null, null, null, Ct));

        // Assert
        var pending = answer.Json.GetProperty("pendingAppeals").EnumerateArray().ToList();
        pending.Select(p => p.GetProperty("denialId").GetGuid()).Should().Equal(sent, none);
        pending[0].EnumerateObject().Select(p => p.Name).Should().Equal(
            "denialId", "guideId", "guideNumber", "patientId", "patientName", "insurerId", "insurerName", "serviceDate", "returnedAt", "reasonCode",
            "reasonDescription", "amount", "appealStatus", "appealSentAt");
        pending[0].GetProperty("patientName").GetString().Should().Be("Ana Silva");
        pending[0].GetProperty("appealStatus").GetString().Should().Be("sent");
        pending[0].GetProperty("appealSentAt").GetString().Should().Be(Today.AddDays(-10).ToString("yyyy-MM-dd"));
        pending[1].GetProperty("appealSentAt").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Report_FiltersByPeriodInsurerAndProcedure_AndIsProviderScoped()
    {
        // Arrange
        var (s, plan) = await SceneAsync();
        await using var scene = s;
        var amil = await s.AddInsurerAsync(s.Provider, "Amil", Ct);
        var amilPlan = await s.AddPlanAsync(s.Provider, s.Patient, amil, false, Ct, card: "77");
        var october = await ReturnedAsync(s, plan, s.Insurer, new DateOnly(2026, 10, 15));
        var november = await ReturnedAsync(s, plan, s.Insurer, new DateOnly(2026, 11, 5), procedure: "50001221");
        var otherInsurer = await ReturnedAsync(s, amilPlan, amil, new DateOnly(2026, 11, 6));
        await s.AddDenialAsync(s.Provider, october, "1001", 10m);
        await s.AddDenialAsync(s.Provider, november, "1002", 20m);
        await s.AddDenialAsync(s.Provider, otherInsurer, "1009", 30m);
        var foreignPlan = await s.AddPlanAsync(s.OtherProvider, s.OtherPatient, s.OtherInsurer, true, Ct);
        var foreign = await ReturnedAsync(s, foreignPlan, s.OtherInsurer, new DateOnly(2026, 11, 6), provider: s.OtherProvider, patient: s.OtherPatient);
        await s.AddDenialAsync(s.OtherProvider, foreign, "1016", 99m);
        await using var db = s.CreateDbContext();

        // Act
        var all = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReportAsync(http, db, s.Provider, null, null, null, null, Ct));
        var period = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReportAsync(http, db, s.Provider, "2026-11-01", "2026-11-30", null, null, Ct));
        var byInsurer = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReportAsync(http, db, s.Provider, null, null, amil, null, Ct));
        var byProcedure = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReportAsync(http, db, s.Provider, null, null, null, "50001221", Ct));
        var badDate = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReportAsync(http, db, s.Provider, "ontem", null, null, null, Ct));
        var reversed = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReportAsync(http, db, s.Provider, "2026-11-30", "2026-11-01", null, null, Ct));
        var theirs = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReportAsync(http, db, s.OtherProvider, null, null, null, null, Ct));

        // Assert
        Codes(all).Should().BeEquivalentTo("1001", "1002", "1009");
        Codes(period).Should().BeEquivalentTo("1002", "1009");
        Codes(byInsurer).Should().BeEquivalentTo("1009");
        Codes(byProcedure).Should().BeEquivalentTo("1002");
        period.Json.GetProperty("byInsurer").EnumerateArray().Sum(i => i.GetProperty("sentAmount").GetDecimal()).Should().Be(300m);
        badDate.Code.Should().Be("invalid_range");
        reversed.Code.Should().Be("invalid_range");
        Codes(theirs).Should().Equal("1016");
    }

    private static IEnumerable<string?> Codes(Answer answer) =>
        answer.Json.GetProperty("topReasons").EnumerateArray().Select(r => r.GetProperty("code").GetString());

    [Fact]
    public async Task Report_NoData_AnswersEmptyLists()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReportAsync(http, db, s.Provider, null, null, null, null, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status200OK);
        answer.Json.GetProperty("topReasons").GetArrayLength().Should().Be(0);
        answer.Json.GetProperty("byInsurer").GetArrayLength().Should().Be(0);
        answer.Json.GetProperty("pendingAppeals").GetArrayLength().Should().Be(0);
    }
}
