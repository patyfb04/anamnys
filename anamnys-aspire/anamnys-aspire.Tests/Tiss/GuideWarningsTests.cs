using System.Text.Json;
using Anamnys.Server.Tiss;
using Anamnys.Tests.Notes;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static Anamnys.Tests.Tiss.TissScene;

namespace Anamnys.Tests.Tiss;

// design/specs/2026-12-02-pre-submission-checks-design.md §3 and §5: the warnings of a guide (detail and list), the acknowledgement
// of "Marcar como pronta" (409 warnings_pending, then flags and audit), the re-check after a change of the checked inputs or the
// rule, the counts of the patient's other guides, and the batch count of guides with dismissed warnings.
[Collection(SharedAppHostCollection.Name)]
public class GuideWarningsTests(SharedAppHostFixture fixture)
{
    static GuideWarningsTests() => QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly ReadyRequest Acknowledge = new(true);

    private static async Task AddRuleAsync(
        TissScene s, Guid insurer, string code = "50000470", int? min = null, int? month = null, int? year = null, bool auth = false,
        bool cid = false, string[]? prefixes = null, string? document = null) =>
        await s.Db.ExecuteAsync(
            """
            INSERT INTO "InsurerRules" ("ProviderId","InsurerId","ProcedureCode","MinDurationMinutes","MaxSessionsPerMonth","MaxSessionsPerYear",
                                        "RequiresAuthorization","RequiresCid","CidPrefixes","RequiredDocument","CreatedAt","UpdatedAt")
            VALUES ((SELECT "ProviderId" FROM "Insurers" WHERE "Id" = @i), @i, @code, @min, @month, @year, @auth, @cid, @prefixes, @doc, @at, @at)
            """, Ct, ("i", insurer), ("code", code), ("min", (object?)min ?? DBNull.Value), ("month", (object?)month ?? DBNull.Value),
            ("year", (object?)year ?? DBNull.Value), ("auth", auth), ("cid", cid), ("prefixes", (object?)prefixes ?? DBNull.Value),
            ("doc", (object?)document ?? DBNull.Value), ("at", Now));

    private static Task SetDurationAsync(TissScene s, Guid guide, int minutes) =>
        s.Db.ExecuteAsync("""UPDATE "TissGuides" SET "DurationMinutes" = @m WHERE "Id" = @g""", Ct, ("m", minutes), ("g", guide));

    private static async Task<(Guid Plan, Guid Guide)> DraftAsync(TissScene s, int minutes = 47)
    {
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct);
        await SetDurationAsync(s, guide, minutes);
        return (plan, guide);
    }

    private static Task<Answer> Ready(AnamnysDbContextHolder h, Guid guide, ReadyRequest? body = null, Guid? provider = null) =>
        TissHttp.ExecuteAsync(http => GuideEndpoints.ReadyAsync(http, h.Db, provider ?? h.Provider, guide, Now, Ct, body));

    private static Task<Answer> Detail(AnamnysDbContextHolder h, Guid guide) =>
        TissHttp.ExecuteAsync(http => GuideEndpoints.GetAsync(http, h.Db, h.Provider, guide, Ct));

    private sealed record AnamnysDbContextHolder(Anamnys.Server.Data.AnamnysDbContext Db, Guid Provider);

    [Fact]
    public async Task Detail_MinimumDurationRule_47MinutesAgainst50_RaisesMinDurationWithBothNumbers()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await AddRuleAsync(s, s.Insurer, min: 50);
        var (_, guide) = await DraftAsync(s, minutes: 47);
        await using var db = s.CreateDbContext();
        var h = new AnamnysDbContextHolder(db, s.Provider);

        // Act
        var answer = await Detail(h, guide);

        // Assert
        answer.Status.Should().Be(StatusCodes.Status200OK);
        answer.Json.GetProperty("pendingWarnings").GetInt32().Should().Be(1);
        var warning = answer.Json.GetProperty("warnings").EnumerateArray().Single();
        warning.EnumerateObject().Select(p => p.Name).Should().Equal("ruleKey", "params", "dismissed");
        warning.GetProperty("ruleKey").GetString().Should().Be("min_duration");
        warning.GetProperty("params").GetProperty("required").GetInt32().Should().Be(50);
        warning.GetProperty("params").GetProperty("actual").GetInt32().Should().Be(47);
        warning.GetProperty("dismissed").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Detail_NoRuleForTheGuidesInsurerAndCode_HasNoWarnings()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await AddRuleAsync(s, s.Insurer, code: "50001221", min: 90);
        await AddRuleAsync(s, await s.AddInsurerAsync(s.Provider, "Outra operadora", Ct), min: 90);
        var (_, guide) = await DraftAsync(s, minutes: 30);
        await using var db = s.CreateDbContext();

        // Act
        var answer = await Detail(new AnamnysDbContextHolder(db, s.Provider), guide);

        // Assert
        answer.Json.GetProperty("warnings").GetArrayLength().Should().Be(0);
        answer.Json.GetProperty("pendingWarnings").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task Ready_PendingWarningsWithoutAcknowledgement_Is409WithTheWarnings_AndWritesNothing()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await AddRuleAsync(s, s.Insurer, min: 50, document: "relatório");
        var (_, guide) = await DraftAsync(s);
        await using var db = s.CreateDbContext();
        var h = new AnamnysDbContextHolder(db, s.Provider);

        // Act
        var none = await Ready(h, guide);
        var explicitNo = await Ready(h, guide, new ReadyRequest(false));

        // Assert
        foreach (var answer in new[] { none, explicitNo })
        {
            answer.Status.Should().Be(StatusCodes.Status409Conflict);
            answer.CacheControl.Should().Be("no-store");
            answer.Code.Should().Be("warnings_pending");
            answer.Json.GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("ruleKey").GetString())
                .Should().Equal("min_duration", "document_required");
        }
        (await s.Db.CountAsync("""SELECT count(*) FROM "DenialFlags" """, Ct)).Should().Be(0);
        (await s.Db.CountAsync("""SELECT count(*) FROM "TissGuides" WHERE "Id" = @g AND "Status" = 'draft' """, Ct, ("g", guide))).Should().Be(1);
        (await s.AuditAsync("guide_warning_dismissed", Ct)).Should().BeEmpty();
        (await s.AuditAsync("tiss_guide_changed", Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task Ready_Acknowledged_RecordsTheDismissalsAndMarksReady()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await AddRuleAsync(s, s.Insurer, min: 50, document: "relatório", cid: true, prefixes: ["F"]);
        var (_, guide) = await DraftAsync(s);
        await s.Db.ExecuteAsync("""UPDATE "TissGuides" SET "Cid10" = 'G47' WHERE "Id" = @g""", Ct, ("g", guide));
        await using var db = s.CreateDbContext();
        var h = new AnamnysDbContextHolder(db, s.Provider);

        // Act
        var ok = await Ready(h, guide, Acknowledge);
        var after = await Detail(h, guide);

        // Assert
        ok.Status.Should().Be(StatusCodes.Status200OK, ok.Body);
        ok.Json.GetProperty("status").GetString().Should().Be("ready");
        ok.Json.GetProperty("pendingWarnings").GetInt32().Should().Be(0);
        ok.Json.GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("dismissed").GetBoolean()).Should().AllBeEquivalentTo(true);
        after.Json.GetProperty("warnings").GetArrayLength().Should().Be(3);

        await using var check = s.CreateDbContext();
        var flags = await check.DenialFlags.AsNoTracking().Where(f => f.GuideId == guide).OrderBy(f => f.RuleKey).ToListAsync(Ct);
        flags.Select(f => f.RuleKey).Should().Equal("cid_prefix", "document_required", "min_duration");
        var stored = await check.TissGuides.AsNoTracking().SingleAsync(g => g.Id == guide, Ct);
        var rule = await check.InsurerRules.AsNoTracking().SingleAsync(r => r.InsurerId == s.Insurer, Ct);
        flags.Should().AllSatisfy(f =>
        {
            f.ProviderId.Should().Be(s.Provider);
            f.Fingerprint.Should().Be(GuideChecks.Fingerprint(stored, rule));
            f.Message.Should().BeNull();
            f.DismissedAt.Should().Be(Now);
            f.RaisedAt.Should().Be(Now);
        });
        (await s.AuditAsync("guide_warning_dismissed", Ct)).Should().BeEquivalentTo(
            $"dismissed  {guide} min_duration", $"dismissed  {guide} cid_prefix", $"dismissed  {guide} document_required");
        (await s.AuditAsync("tiss_guide_changed", Ct)).Should().Equal($"ready  {guide}");
    }

    [Fact]
    public async Task Ready_DismissedAndBackToDraftUnchanged_NeedsNoNewAcknowledgement()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await AddRuleAsync(s, s.Insurer, min: 50);
        var (_, guide) = await DraftAsync(s);
        await using var db = s.CreateDbContext();
        var h = new AnamnysDbContextHolder(db, s.Provider);
        await Ready(h, guide, Acknowledge);

        // Act
        await TissHttp.ExecuteAsync(http => GuideEndpoints.BackToDraftAsync(http, db, s.Provider, guide, Now, Ct));
        var again = await Ready(h, guide);

        // Assert
        again.Status.Should().Be(StatusCodes.Status200OK, again.Body);
        (await s.Db.CountAsync("""SELECT count(*) FROM "DenialFlags" """, Ct)).Should().Be(1);
    }

    [Fact]
    public async Task Ready_AfterAChangeOfACheckedInput_RaisesTheWarningAgainAndKeepsBothDismissals()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await AddRuleAsync(s, s.Insurer, min: 50);
        var (plan, guide) = await DraftAsync(s);
        await using var db = s.CreateDbContext();
        var h = new AnamnysDbContextHolder(db, s.Provider);
        await Ready(h, guide, Acknowledge);
        await TissHttp.ExecuteAsync(http => GuideEndpoints.BackToDraftAsync(http, db, s.Provider, guide, Now, Ct));

        // Act
        var edit = await TissHttp.ExecuteAsync(http => GuideEndpoints.UpdateAsync(http, db, s.Provider, guide,
            new GuideUpdateRequest(plan, "50000470", Today.AddDays(-1), 46, 1, 150m, null, null), Now, Ct));
        var detail = await Detail(h, guide);
        var refused = await Ready(h, guide);
        var ok = await Ready(h, guide, Acknowledge);

        // Assert
        edit.Status.Should().Be(StatusCodes.Status200OK, edit.Body);
        detail.Json.GetProperty("pendingWarnings").GetInt32().Should().Be(1);
        detail.Json.GetProperty("warnings")[0].GetProperty("params").GetProperty("actual").GetInt32().Should().Be(46);
        refused.Code.Should().Be("warnings_pending");
        ok.Status.Should().Be(StatusCodes.Status200OK);
        (await s.Db.CountAsync("""SELECT count(DISTINCT "Fingerprint") FROM "DenialFlags" WHERE "GuideId" = @g""", Ct, ("g", guide))).Should().Be(2);
    }

    [Fact]
    public async Task Detail_RuleEditedAfterTheDismissal_RaisesTheWarningAgain()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await AddRuleAsync(s, s.Insurer, min: 50);
        var (_, guide) = await DraftAsync(s);
        await using var db = s.CreateDbContext();
        var h = new AnamnysDbContextHolder(db, s.Provider);
        await Ready(h, guide, Acknowledge);
        await TissHttp.ExecuteAsync(http => GuideEndpoints.BackToDraftAsync(http, db, s.Provider, guide, Now, Ct));
        var before = await Detail(h, guide);

        // Act
        await s.Db.ExecuteAsync("""UPDATE "InsurerRules" SET "UpdatedAt" = @at WHERE "InsurerId" = @i""", Ct, ("at", Now.AddHours(1)), ("i", s.Insurer));
        var after = await Detail(h, guide);

        // Assert
        before.Json.GetProperty("pendingWarnings").GetInt32().Should().Be(0);
        before.Json.GetProperty("warnings")[0].GetProperty("dismissed").GetBoolean().Should().BeTrue();
        after.Json.GetProperty("pendingWarnings").GetInt32().Should().Be(1);
        after.Json.GetProperty("warnings")[0].GetProperty("dismissed").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Ready_AcknowledgedWithMissingFields_Is422AndRecordsNoDismissal()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await AddRuleAsync(s, s.Insurer, min: 50);
        var (_, guide) = await DraftAsync(s);
        await s.Db.ExecuteAsync("""UPDATE "TissGuides" SET "UnitValue" = NULL WHERE "Id" = @g""", Ct, ("g", guide));
        await using var db = s.CreateDbContext();

        // Act
        var answer = await Ready(new AnamnysDbContextHolder(db, s.Provider), guide, Acknowledge);

        // Assert
        answer.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        answer.Code.Should().Be("missing_fields");
        (await s.Db.CountAsync("""SELECT count(*) FROM "DenialFlags" """, Ct)).Should().Be(0);
        (await s.AuditAsync("guide_warning_dismissed", Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task Ready_PendingWarningsAndMissingFieldsWithoutAcknowledgement_AnswersTheWarningsFirst()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await AddRuleAsync(s, s.Insurer, min: 50);
        var (_, guide) = await DraftAsync(s);
        await s.Db.ExecuteAsync("""UPDATE "TissGuides" SET "UnitValue" = NULL WHERE "Id" = @g""", Ct, ("g", guide));
        await using var db = s.CreateDbContext();

        // Act
        var answer = await Ready(new AnamnysDbContextHolder(db, s.Provider), guide);

        // Assert
        answer.Status.Should().Be(StatusCodes.Status409Conflict);
        answer.Code.Should().Be("warnings_pending");
    }

    [Fact]
    public async Task Ready_AcknowledgementWithoutPendingWarnings_JustMarksReady()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await AddRuleAsync(s, s.Insurer, min: 50);
        var (_, guide) = await DraftAsync(s, minutes: 50);
        await using var db = s.CreateDbContext();

        // Act
        var answer = await Ready(new AnamnysDbContextHolder(db, s.Provider), guide, Acknowledge);

        // Assert
        answer.Status.Should().Be(StatusCodes.Status200OK);
        (await s.Db.CountAsync("""SELECT count(*) FROM "DenialFlags" """, Ct)).Should().Be(0);
        (await s.AuditAsync("guide_warning_dismissed", Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task Ready_ForeignProvider_Is404AndRecordsNoDismissal()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await AddRuleAsync(s, s.Insurer, min: 50);
        var (_, guide) = await DraftAsync(s);
        await using var db = s.CreateDbContext();

        // Act
        var answer = await Ready(new AnamnysDbContextHolder(db, s.OtherProvider), guide, Acknowledge, s.OtherProvider);

        // Assert
        answer.Status.Should().Be(StatusCodes.Status404NotFound);
        (await s.Db.CountAsync("""SELECT count(*) FROM "DenialFlags" """, Ct)).Should().Be(0);
    }

    [Fact]
    public async Task Detail_MonthAndYearLimits_CountTheOtherGuidesOfThePatientInsurerAndCodeOnly()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await AddRuleAsync(s, s.Insurer, month: 2, year: 4);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, serviceDate: new DateOnly(2026, 11, 9));
        await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: "draft", serviceDate: new DateOnly(2026, 11, 2));
        await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: "submitted", serviceDate: new DateOnly(2026, 11, 30));
        await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, serviceDate: new DateOnly(2026, 3, 5));
        // Not counted: another code, another insurer, another patient, another year.
        await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, procedure: "50001221", serviceDate: new DateOnly(2026, 11, 3));
        var amil = await s.AddInsurerAsync(s.Provider, "Amil", Ct);
        var amilPlan = await s.AddPlanAsync(s.Provider, s.Patient, amil, false, Ct, card: "9");
        await s.AddGuideAsync(s.Provider, s.Patient, amilPlan, amil, Ct, serviceDate: new DateOnly(2026, 11, 4));
        var bia = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);
        var biaPlan = await s.AddPlanAsync(s.Provider, bia, s.Insurer, true, Ct, card: "8");
        await s.AddGuideAsync(s.Provider, bia, biaPlan, s.Insurer, Ct, serviceDate: new DateOnly(2026, 11, 5));
        await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, serviceDate: new DateOnly(2025, 11, 5));
        await using var db = s.CreateDbContext();

        // Act
        var answer = await Detail(new AnamnysDbContextHolder(db, s.Provider), guide);

        // Assert
        var warnings = answer.Json.GetProperty("warnings").EnumerateArray().ToList();
        warnings.Select(w => w.GetProperty("ruleKey").GetString()).Should().Equal("max_month");
        warnings[0].GetProperty("params").GetProperty("limit").GetInt32().Should().Be(2);
        warnings[0].GetProperty("params").GetProperty("count").GetInt32().Should().Be(2);

        // Act: the year count (3 others in 2026: Nov 2, Nov 30, Mar 5) stays below the limit of 4 until one more arrives.
        await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, serviceDate: new DateOnly(2026, 1, 15));
        var withYear = await Detail(new AnamnysDbContextHolder(db, s.Provider), guide);

        // Assert
        var yearWarning = withYear.Json.GetProperty("warnings").EnumerateArray().Single(w => w.GetProperty("ruleKey").GetString() == "max_year");
        yearWarning.GetProperty("params").GetProperty("limit").GetInt32().Should().Be(4);
        yearWarning.GetProperty("params").GetProperty("count").GetInt32().Should().Be(4);
    }

    [Fact]
    public async Task List_CarriesWarningsAndPendingCount_AndSubmittedGuidesCarryNone()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await AddRuleAsync(s, s.Insurer, min: 50);
        var (plan, draft) = await DraftAsync(s, minutes: 47);
        var submitted = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: "submitted", serviceDate: Today.AddDays(-5));
        await SetDurationAsync(s, submitted, 30);
        var fine = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, serviceDate: Today.AddDays(-4));
        await using var db = s.CreateDbContext();

        // Act
        var list = await TissHttp.ExecuteAsync(http => GuideEndpoints.ListAsync(http, db, s.Provider, null, null, null, null, Ct));

        // Assert
        var items = list.Json.EnumerateArray().ToDictionary(i => i.GetProperty("id").GetGuid());
        items[draft].GetProperty("pendingWarnings").GetInt32().Should().Be(1);
        items[draft].GetProperty("warnings")[0].GetProperty("ruleKey").GetString().Should().Be("min_duration");
        items[fine].GetProperty("pendingWarnings").GetInt32().Should().Be(0);
        items[fine].GetProperty("warnings").GetArrayLength().Should().Be(0);
        items[submitted].GetProperty("pendingWarnings").GetInt32().Should().Be(0);
        items[submitted].GetProperty("warnings").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task DeletingAGuide_RemovesItsFlags()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await AddRuleAsync(s, s.Insurer, min: 50);
        var (_, guide) = await DraftAsync(s);
        await using var db = s.CreateDbContext();
        await Ready(new AnamnysDbContextHolder(db, s.Provider), guide, Acknowledge);

        // Act
        await s.Db.ExecuteAsync("""DELETE FROM "TissGuides" WHERE "Id" = @g""", Ct, ("g", guide));

        // Assert
        (await s.Db.CountAsync("""SELECT count(*) FROM "DenialFlags" """, Ct)).Should().Be(0);
    }

    [Fact]
    public async Task Batch_GuidesWithDismissedWarnings_AreCountedOnGenerateListAndSent()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await s.Db.ExecuteAsync("""UPDATE "Providers" SET "CouncilUf" = 'SP' WHERE "Id" = @p""", Ct, ("p", s.Provider));
        await AddRuleAsync(s, s.Insurer, min: 60);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var warned = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, serviceDate: new DateOnly(2026, 11, 2), number: "1");
        var plain = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, procedure: "50001221", serviceDate: new DateOnly(2026, 11, 3), number: "2");
        await s.Db.ExecuteAsync("""UPDATE "TissGuides" SET "Cid10" = 'F41.1' WHERE "ProviderId" = @p""", Ct, ("p", s.Provider));
        await using var db = s.CreateDbContext();
        var h = new AnamnysDbContextHolder(db, s.Provider);
        (await Ready(h, warned, Acknowledge)).Status.Should().Be(StatusCodes.Status200OK);
        (await Ready(h, plain)).Status.Should().Be(StatusCodes.Status200OK);
        var store = new FakeNoteFileStore();

        // Act
        var generated = await TissHttp.ExecuteAsync(http => BatchService.GenerateAsync(
            http, db, store, s.Provider, new BatchRequest(s.Insurer, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 9)), Now, Ct));
        var list = await TissHttp.ExecuteAsync(http => BatchService.ListAsync(http, db, s.Provider, Ct));
        var sent = await TissHttp.ExecuteAsync(http => BatchService.SentAsync(http, db, s.Provider, generated.Json.GetProperty("id").GetGuid(), Now, Ct));

        // Assert
        generated.Status.Should().Be(StatusCodes.Status201Created, generated.Body);
        generated.Json.GetProperty("guideCount").GetInt32().Should().Be(2);
        generated.Json.GetProperty("guidesWithDismissedWarnings").GetInt32().Should().Be(1);
        list.Json[0].GetProperty("guidesWithDismissedWarnings").GetInt32().Should().Be(1);
        sent.Json.GetProperty("guidesWithDismissedWarnings").GetInt32().Should().Be(1);
    }
}
