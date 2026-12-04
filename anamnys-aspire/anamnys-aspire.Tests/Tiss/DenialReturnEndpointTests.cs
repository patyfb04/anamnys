using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Anamnys.Server.Tiss;
using Anamnys.Tests.Auth;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using static Anamnys.Tests.Tiss.TissScene;

namespace Anamnys.Tests.Tiss;

// design/specs/2026-12-03-denial-history-design.md §3: POST/DELETE tiss-guides/{id}/return. Only a submitted guide takes a return;
// the status follows from the amounts (everything denied: denied; less: paid with denials; none: paid); a registered return is replaced or
// reverted only while no appeal started; the guide row is locked; provider-scoped, no-store, audited with ids and codes only.
[Collection(SharedAppHostCollection.Name)]
public class DenialReturnEndpointTests(SharedAppHostFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string AnyId = "00000000-0000-0000-0000-000000000001";

    private static ReturnRequest Paid(params DenialLine[] lines) => new(Today, "paid", lines);

    private static ReturnRequest Denied(params DenialLine[] lines) => new(Today, "denied", lines);

    private static DenialLine Line(string code, decimal amount, string? note = null) => new(code, amount, note);

    private async Task<(TissScene Scene, Guid Plan, Guid Guide)> SubmittedAsync(string status = "submitted", decimal? value = 150m)
    {
        var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: status, value: value);
        return (s, plan, guide);
    }

    [Theory]
    [InlineData("POST", "tiss-guides/" + AnyId + "/return")]
    [InlineData("DELETE", "tiss-guides/" + AnyId + "/return")]
    [InlineData("PUT", "denials/" + AnyId + "/appeal")]
    [InlineData("GET", "denial-reasons?q=1001")]
    [InlineData("GET", "denials/report")]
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
    public async Task Return_PaidWithoutDenials_MarksThePaidGuideAndAuditsIdsOnly()
    {
        // Arrange
        var (s, _, guide) = await SubmittedAsync();
        await using var scene = s;
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReturnAsync(http, db, s.Provider, guide, Paid(), Now, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status200OK);
        answer.CacheControl.Should().Be("no-store");
        answer.Json.GetProperty("status").GetString().Should().Be("paid");
        answer.Json.GetProperty("returnedAt").GetString().Should().Be("2026-11-10");
        answer.Json.GetProperty("paidAmount").GetDecimal().Should().Be(150m);
        answer.Json.GetProperty("denials").GetArrayLength().Should().Be(0);
        (await s.DenialsOfAsync(guide)).Should().BeEmpty();
        var audit = await s.AuditAsync("guide_return_registered", Ct);
        audit.Should().Equal($"registered  {guide} paid");
    }

    [Fact]
    public async Task Return_PartialDenial_IsPaidWithDenialsAndTheDetailShowsThem()
    {
        // Arrange
        var (s, _, guide) = await SubmittedAsync();
        await using var scene = s;
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReturnAsync(
            http, db, s.Provider, guide, Paid(Line("1001", 50m, " carteira divergente ")), Now, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status200OK);
        answer.Json.GetProperty("status").GetString().Should().Be("paid");
        answer.Json.GetProperty("paidAmount").GetDecimal().Should().Be(100m);
        var denial = answer.Json.GetProperty("denials").EnumerateArray().Single();
        denial.EnumerateObject().Select(p => p.Name).Should().Equal(
            "id", "reasonCode", "reasonDescription", "amount", "note", "appealStatus", "appealSentAt", "recoveredAmount", "resolvedAt", "receivedAt");
        denial.GetProperty("reasonCode").GetString().Should().Be("1001");
        denial.GetProperty("reasonDescription").GetString().Should().Be("NÚMERO DA CARTEIRA INVÁLIDO");
        denial.GetProperty("amount").GetDecimal().Should().Be(50m);
        denial.GetProperty("note").GetString().Should().Be("carteira divergente");
        denial.GetProperty("appealStatus").GetString().Should().Be("none");
        (await s.DenialsOfAsync(guide)).Should().Equal(("1001", 50m, "none"));
        var audit = await s.AuditAsync("guide_return_registered", Ct);
        audit.Should().Equal($"registered  {guide} paid 1001");
    }

    [Fact]
    public async Task Return_EveryAmountDenied_IsDenied_AndTheQuantityCountsInTheGuideValue()
    {
        // Arrange
        var (s, _, guide) = await SubmittedAsync();
        await using var scene = s;
        await s.SetQuantityAsync(guide, 2);
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReturnAsync(
            http, db, s.Provider, guide, Denied(Line("1001", 100m), Line("1002", 200m)), Now, Ct));

        // Assert
        answer.Json.GetProperty("status").GetString().Should().Be("denied");
        answer.Json.GetProperty("totalValue").GetDecimal().Should().Be(300m);
        answer.Json.GetProperty("paidAmount").GetDecimal().Should().Be(0m);
        answer.Json.GetProperty("denials").GetArrayLength().Should().Be(2);
    }

    [Theory]
    [InlineData("draft")]
    [InlineData("ready")]
    public async Task Return_GuideNotSubmitted_Is409(string status)
    {
        // Arrange
        var (s, _, guide) = await SubmittedAsync(status);
        await using var scene = s;
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReturnAsync(http, db, s.Provider, guide, Paid(), Now, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status409Conflict);
        answer.Code.Should().Be("not_submitted");
    }

    [Fact]
    public async Task Return_ForeignOrUnknownGuide_Is404_AndNothingIsWritten()
    {
        // Arrange
        var (s, _, guide) = await SubmittedAsync();
        await using var scene = s;
        await using var db = s.CreateDbContext();

        // Act
        var foreign = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReturnAsync(http, db, s.OtherProvider, guide, Paid(), Now, Ct));
        var unknown = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReturnAsync(http, db, s.Provider, Guid.NewGuid(), Paid(), Now, Ct));
        var foreignRevert = await TissHttp.ExecuteAsync(http => DenialEndpoints.RevertAsync(http, db, s.OtherProvider, guide, Now, Ct));

        // Assert
        foreign.Status.Should().Be(StatusCodes.Status404NotFound);
        unknown.Status.Should().Be(StatusCodes.Status404NotFound);
        foreignRevert.Status.Should().Be(StatusCodes.Status404NotFound);
        (await s.Db.CountAsync("""SELECT count(*) FROM "TissGuides" WHERE "Id" = @g AND "Status" = 'submitted' AND "ReturnedAt" IS NULL""", Ct, ("g", guide))).Should().Be(1);
    }

    public static TheoryData<string, string> InvalidBodies => new()
    {
        { "no body", "invalid_body" },
        { "no date", "invalid_returned_at" },
        { "future date", "invalid_returned_at" },
        { "before the service date", "invalid_returned_at" },
        { "no outcome", "invalid_outcome" },
        { "unknown outcome", "invalid_outcome" },
        { "denied without lines", "denials_required" },
        { "paid with everything denied", "outcome_mismatch" },
        { "unknown reason", "invalid_reason" },
        { "no reason", "invalid_reason" },
        { "zero amount", "invalid_amount" },
        { "negative amount", "invalid_amount" },
        { "three decimals", "invalid_amount" },
        { "no amount", "invalid_amount" },
        { "sum above the value", "amount_exceeds_value" },
        { "note too long", "invalid_note" },
        { "null line", "invalid_amount" },
        { "too many lines", "too_many_denials" },
    };

    private static ReturnRequest? BodyFor(string name) => name switch
    {
        "no body" => null,
        "no date" => new(null, "paid", []),
        "future date" => new(Today.AddDays(1), "paid", []),
        "before the service date" => new(Today.AddDays(-5), "paid", []),
        "no outcome" => new(Today, null, []),
        "unknown outcome" => new(Today, "glosada", []),
        "denied without lines" => Denied(),
        "paid with everything denied" => Paid(Line("1001", 150m)),
        "unknown reason" => Paid(Line("0000", 10m)),
        "no reason" => Paid(Line("", 10m)),
        "zero amount" => Paid(Line("1001", 0m)),
        "negative amount" => Paid(Line("1001", -5m)),
        "three decimals" => Paid(Line("1001", 10.005m)),
        "no amount" => new(Today, "paid", [new DenialLine("1001", null, null)]),
        "sum above the value" => Denied(Line("1001", 100m), Line("1002", 50.01m)),
        "note too long" => Paid(Line("1001", 10m, new string('n', 201))),
        "null line" => new(Today, "paid", [null]),
        "too many lines" => Paid(Enumerable.Range(0, 51).Select(_ => Line("1001", 1m)).ToArray()),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    [Theory]
    [MemberData(nameof(InvalidBodies))]
    public async Task Return_InvalidBody_Is400_AndWritesNothing(string name, string code)
    {
        // Arrange
        var (s, _, guide) = await SubmittedAsync();
        await using var scene = s;
        await using var db = s.CreateDbContext();
        var body = BodyFor(name);

        // Act
        var answer = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReturnAsync(http, db, s.Provider, guide, body, Now, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status400BadRequest);
        answer.Code.Should().Be(code);
        (await s.DenialsOfAsync(guide)).Should().BeEmpty();
        (await s.Db.CountAsync("""SELECT count(*) FROM "TissGuides" WHERE "Id" = @g AND "Status" = 'submitted' AND "ReturnedAt" IS NULL""", Ct, ("g", guide))).Should().Be(1);
        (await s.AuditAsync("guide_return_registered", Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task Return_GuideWithoutAValue_Is409()
    {
        // Arrange
        var (s, _, guide) = await SubmittedAsync(value: null);
        await using var scene = s;
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReturnAsync(http, db, s.Provider, guide, Paid(), Now, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status409Conflict);
        answer.Code.Should().Be("no_value");
    }

    [Fact]
    public async Task Return_Again_ReplacesThePreviousDenialsAndTheStatus()
    {
        // Arrange
        var (s, _, guide) = await SubmittedAsync();
        await using var scene = s;
        await using var db = s.CreateDbContext();
        await TissHttp.ExecuteAsync(http => DenialEndpoints.ReturnAsync(http, db, s.Provider, guide, Denied(Line("1001", 150m)), Now, Ct));

        // Act
        var answer = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReturnAsync(
            http, db, s.Provider, guide, Paid(Line("1002", 30m), Line("1009", 20m)), Now.AddHours(1), Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status200OK);
        answer.Json.GetProperty("status").GetString().Should().Be("paid");
        answer.Json.GetProperty("paidAmount").GetDecimal().Should().Be(100m);
        (await s.DenialsOfAsync(guide)).Select(d => d.Code).Should().BeEquivalentTo("1002", "1009");
        (await s.AuditAsync("guide_return_registered", Ct)).Should().HaveCount(2);
    }

    [Fact]
    public async Task Return_AfterAnAppealStarted_ReplaceAndRevertAreRefused_AndNothingChanges()
    {
        // Arrange
        var (s, _, guide) = await SubmittedAsync();
        await using var scene = s;
        await s.ReturnGuideAsync(guide, "denied", Today);
        await s.AddDenialAsync(s.Provider, guide, "1001", 100m);
        await s.AddDenialAsync(s.Provider, guide, "1002", 50m, appeal: "sent");
        await using var db = s.CreateDbContext();

        // Act
        var replace = await TissHttp.ExecuteAsync(http => DenialEndpoints.ReturnAsync(http, db, s.Provider, guide, Paid(), Now, Ct));
        var revert = await TissHttp.ExecuteAsync(http => DenialEndpoints.RevertAsync(http, db, s.Provider, guide, Now, Ct));

        // Assert
        replace.Status.Should().Be(StatusCodes.Status409Conflict);
        replace.Code.Should().Be("appeal_in_progress");
        revert.Status.Should().Be(StatusCodes.Status409Conflict);
        revert.Code.Should().Be("appeal_in_progress");
        (await s.DenialsOfAsync(guide)).Select(d => d.Code).Should().BeEquivalentTo("1001", "1002");
        (await s.Db.CountAsync("""SELECT count(*) FROM "TissGuides" WHERE "Id" = @g AND "Status" = 'denied'""", Ct, ("g", guide))).Should().Be(1);
    }

    [Fact]
    public async Task Revert_ReturnedGuide_GoesBackToSubmittedWithoutDenials()
    {
        // Arrange
        var (s, _, guide) = await SubmittedAsync();
        await using var scene = s;
        await using var db = s.CreateDbContext();
        await TissHttp.ExecuteAsync(http => DenialEndpoints.ReturnAsync(http, db, s.Provider, guide, Paid(Line("1001", 50m)), Now, Ct));

        // Act
        var answer = await TissHttp.ExecuteAsync(http => DenialEndpoints.RevertAsync(http, db, s.Provider, guide, Now, Ct));
        var again = await TissHttp.ExecuteAsync(http => DenialEndpoints.RevertAsync(http, db, s.Provider, guide, Now, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status200OK);
        answer.CacheControl.Should().Be("no-store");
        answer.Json.GetProperty("status").GetString().Should().Be("submitted");
        answer.Json.GetProperty("returnedAt").ValueKind.Should().Be(JsonValueKind.Null);
        answer.Json.GetProperty("paidAmount").ValueKind.Should().Be(JsonValueKind.Null);
        (await s.DenialsOfAsync(guide)).Should().BeEmpty();
        again.Status.Should().Be(StatusCodes.Status409Conflict);
        again.Code.Should().Be("not_returned");
        (await s.AuditAsync("guide_return_registered", Ct)).Should().HaveCount(2);
    }

    [Fact]
    public async Task Return_TwoConcurrentRequests_LeaveOneConsistentReturn()
    {
        // Arrange
        var (s, _, guide) = await SubmittedAsync();
        await using var scene = s;
        await using var dbA = s.CreateDbContext();
        await using var dbB = s.CreateDbContext();

        // Act
        var a = TissHttp.ExecuteAsync(http => DenialEndpoints.ReturnAsync(http, dbA, s.Provider, guide, Paid(Line("1001", 10m), Line("1002", 20m)), Now, Ct));
        var b = TissHttp.ExecuteAsync(http => DenialEndpoints.ReturnAsync(http, dbB, s.Provider, guide, Paid(Line("1009", 30m)), Now, Ct));
        var answers = await Task.WhenAll(a, b);

        // Assert
        answers.Select(x => x.Status).Should().OnlyContain(x => x == StatusCodes.Status200OK || x == StatusCodes.Status409Conflict);
        var codes = (await s.DenialsOfAsync(guide)).Select(d => d.Code).OrderBy(c => c).ToList();
        (codes.SequenceEqual(["1009"]) || codes.SequenceEqual(["1001", "1002"])).Should().BeTrue();
    }

    [Fact]
    public async Task ListAndDetail_ReturnedGuide_CarryReturnedAtDenialsAndPaidAmount()
    {
        // Arrange
        var (s, plan, guide) = await SubmittedAsync();
        await using var scene = s;
        var plain = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: "submitted", number: "plain");
        await using var db = s.CreateDbContext();
        await TissHttp.ExecuteAsync(http => DenialEndpoints.ReturnAsync(http, db, s.Provider, guide, Paid(Line("1001", 40m)), Now, Ct));

        // Act
        var list = await TissHttp.ExecuteAsync(http => GuideEndpoints.ListAsync(http, db, s.Provider, "paid", null, null, null, Ct));
        var all = await TissHttp.ExecuteAsync(http => GuideEndpoints.ListAsync(http, db, s.Provider, null, null, null, null, Ct));

        // Assert
        var row = list.Json.EnumerateArray().Should().ContainSingle().Subject;
        row.GetProperty("id").GetGuid().Should().Be(guide);
        row.GetProperty("returnedAt").GetString().Should().Be("2026-11-10");
        row.GetProperty("paidAmount").GetDecimal().Should().Be(110m);
        row.GetProperty("denials").EnumerateArray().Single().GetProperty("reasonDescription").GetString().Should().Be("NÚMERO DA CARTEIRA INVÁLIDO");
        row.GetProperty("warnings").GetArrayLength().Should().Be(0);
        var untouched = all.Json.EnumerateArray().Single(g => g.GetProperty("id").GetGuid() == plain);
        untouched.GetProperty("returnedAt").ValueKind.Should().Be(JsonValueKind.Null);
        untouched.GetProperty("paidAmount").ValueKind.Should().Be(JsonValueKind.Null);
        untouched.GetProperty("denials").GetArrayLength().Should().Be(0);
    }
}
