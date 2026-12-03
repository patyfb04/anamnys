using System.Net;
using System.Net.Http.Json;
using Anamnys.Server.Tiss;
using Anamnys.Tests.Auth;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using static Anamnys.Tests.Tiss.TissScene;

namespace Anamnys.Tests.Tiss;

// design/specs/2026-12-02-pre-submission-checks-design.md §3 "Endpoints": GET/PUT /api/phi/insurers/{id}/rules. 401 through the
// running app; the handlers (shapes, scoping, validation, no-store, audit) run on a scratch database.
[Collection(SharedAppHostCollection.Name)]
public class InsurerRuleEndpointTests(SharedAppHostFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string AnyId = "00000000-0000-0000-0000-000000000001";

    private static RuleItem Item(string code = "50000470", int? min = null, int? month = null, int? year = null, bool auth = false, bool cid = false,
        string[]? prefixes = null, string? document = null) =>
        new(code, min, month, year, auth, cid, prefixes, document);

    [Theory]
    [InlineData("GET")]
    [InlineData("PUT")]
    public async Task Route_WithoutSession_Returns401(string method)
    {
        // Arrange
        using var client = new HttpClient { BaseAddress = TissHttp.ProviderBaseAddress };
        await BrowserSession.WaitForDevServerAsync(client, "/provider/", Ct);
        using var request = new HttpRequestMessage(new HttpMethod(method), $"/api/phi/insurers/{AnyId}/rules");
        if (method == "PUT")
        {
            request.Content = JsonContent.Create(new { });
        }

        // Act
        using var response = await client.SendAsync(request, Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Rules_StartEmpty_SaveAndRead_AnswerTheirShapeNoStoreAndAudited()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        var body = new RulesRequest([Item(min: 50, month: 4, year: 40, auth: true, cid: true, prefixes: ["f", " Z "], document: " relatório ")]);

        // Act
        var empty = await TissHttp.ExecuteAsync(http => InsurerRuleEndpoints.GetAsync(http, db, s.Provider, s.Insurer, Ct));
        var saved = await TissHttp.ExecuteAsync(http => InsurerRuleEndpoints.SaveAsync(http, db, s.Provider, s.Insurer, body, Now, Ct));
        var read = await TissHttp.ExecuteAsync(http => InsurerRuleEndpoints.GetAsync(http, db, s.Provider, s.Insurer, Ct));

        // Assert
        empty.Status.Should().Be(StatusCodes.Status200OK);
        empty.Json.GetArrayLength().Should().Be(0);
        saved.CacheControl.Should().Be("no-store");
        read.CacheControl.Should().Be("no-store");
        saved.Status.Should().Be(StatusCodes.Status200OK);
        var rule = read.Json[0];
        rule.EnumerateObject().Select(p => p.Name).Should().Equal(
            "procedureCode", "procedureDescription", "minDurationMinutes", "maxSessionsPerMonth", "maxSessionsPerYear",
            "requiresAuthorization", "requiresCid", "cidPrefixes", "requiredDocument", "updatedAt");
        rule.GetProperty("procedureCode").GetString().Should().Be("50000470");
        rule.GetProperty("minDurationMinutes").GetInt32().Should().Be(50);
        rule.GetProperty("maxSessionsPerMonth").GetInt32().Should().Be(4);
        rule.GetProperty("maxSessionsPerYear").GetInt32().Should().Be(40);
        rule.GetProperty("requiresAuthorization").GetBoolean().Should().BeTrue();
        rule.GetProperty("requiresCid").GetBoolean().Should().BeTrue();
        rule.GetProperty("cidPrefixes").EnumerateArray().Select(e => e.GetString()).Should().Equal("F", "Z");
        rule.GetProperty("requiredDocument").GetString().Should().Be("relatório");
        rule.GetProperty("updatedAt").GetDateTimeOffset().Should().Be(Now);
        (await s.AuditAsync("insurer_rules_changed", Ct)).Should().Equal($"rules  {s.Insurer}");
    }

    [Fact]
    public async Task Save_ReplacesTheSet_AndKeepsUpdatedAtOfRulesThatDidNotChange()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        await InsurerRuleEndpoints.SaveAsync(new DefaultHttpContext(), db, s.Provider, s.Insurer,
            new RulesRequest([Item("50000470", min: 50), Item("50001183", month: 4)]), Now, Ct);
        var later = Now.AddDays(1);

        // Act
        var answer = await TissHttp.ExecuteAsync(http => InsurerRuleEndpoints.SaveAsync(http, db, s.Provider, s.Insurer,
            new RulesRequest([Item("50000470", min: 50), Item("50001221", year: 20)]), later, Ct));

        // Assert
        answer.Json.EnumerateArray().Select(r => r.GetProperty("procedureCode").GetString()).Should().Equal("50000470", "50001221");
        answer.Json[0].GetProperty("updatedAt").GetDateTimeOffset().Should().Be(Now);
        answer.Json[1].GetProperty("updatedAt").GetDateTimeOffset().Should().Be(later);
    }

    [Fact]
    public async Task Save_NothingChanged_WritesNoAuditEntry()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        var body = new RulesRequest([Item(min: 50)]);
        await InsurerRuleEndpoints.SaveAsync(new DefaultHttpContext(), db, s.Provider, s.Insurer, body, Now, Ct);

        // Act
        var again = await TissHttp.ExecuteAsync(http => InsurerRuleEndpoints.SaveAsync(http, db, s.Provider, s.Insurer, body, Now.AddDays(1), Ct));

        // Assert
        again.Status.Should().Be(StatusCodes.Status200OK);
        (await s.AuditAsync("insurer_rules_changed", Ct)).Should().Equal($"rules  {s.Insurer}");
    }

    [Fact]
    public async Task Save_RuleOnADeactivatedCode_UnchangedIsKept_ChangedIsRefused()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        await InsurerRuleEndpoints.SaveAsync(new DefaultHttpContext(), db, s.Provider, s.Insurer, new RulesRequest([Item(min: 50)]), Now, Ct);
        await s.Db.ExecuteAsync("""UPDATE "TussProcedures" SET "Active" = false WHERE "Code" = '50000470'""", Ct);

        // Act
        var kept = await TissHttp.ExecuteAsync(http => InsurerRuleEndpoints.SaveAsync(http, db, s.Provider, s.Insurer,
            new RulesRequest([Item(min: 50)]), Now.AddDays(1), Ct));
        var changed = await TissHttp.ExecuteAsync(http => InsurerRuleEndpoints.SaveAsync(http, db, s.Provider, s.Insurer,
            new RulesRequest([Item(min: 45)]), Now.AddDays(1), Ct));

        // Assert
        kept.Status.Should().Be(StatusCodes.Status200OK);
        kept.Json[0].GetProperty("updatedAt").GetDateTimeOffset().Should().Be(Now);
        changed.Code.Should().Be("inactive_code");
    }

    [Fact]
    public async Task Save_ChangedRule_MovesItsUpdatedAt()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        await InsurerRuleEndpoints.SaveAsync(new DefaultHttpContext(), db, s.Provider, s.Insurer, new RulesRequest([Item(min: 50)]), Now, Ct);
        var later = Now.AddDays(1);

        // Act
        var answer = await TissHttp.ExecuteAsync(http => InsurerRuleEndpoints.SaveAsync(http, db, s.Provider, s.Insurer,
            new RulesRequest([Item(min: 45)]), later, Ct));

        // Assert
        answer.Json[0].GetProperty("minDurationMinutes").GetInt32().Should().Be(45);
        answer.Json[0].GetProperty("updatedAt").GetDateTimeOffset().Should().Be(later);
    }

    [Fact]
    public async Task Rules_ForeignInsurer_Is404ForBoth_AndNothingIsWritten()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var get = await TissHttp.ExecuteAsync(http => InsurerRuleEndpoints.GetAsync(http, db, s.Provider, s.OtherInsurer, Ct));
        var put = await TissHttp.ExecuteAsync(http => InsurerRuleEndpoints.SaveAsync(http, db, s.Provider, s.OtherInsurer, new RulesRequest([Item(min: 50)]), Now, Ct));
        var missing = await TissHttp.ExecuteAsync(http => InsurerRuleEndpoints.GetAsync(http, db, s.Provider, Guid.NewGuid(), Ct));

        // Assert
        get.Status.Should().Be(StatusCodes.Status404NotFound);
        put.Status.Should().Be(StatusCodes.Status404NotFound);
        missing.Status.Should().Be(StatusCodes.Status404NotFound);
        get.CacheControl.Should().Be("no-store");
        (await s.Db.CountAsync("""SELECT count(*) FROM "InsurerRules" """, Ct)).Should().Be(0);
        (await s.AuditAsync("insurer_rules_changed", Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task Save_InvalidRules_Are400WithACode_AndTheSetIsUntouched()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        await InsurerRuleEndpoints.SaveAsync(new DefaultHttpContext(), db, s.Provider, s.Insurer, new RulesRequest([Item(min: 50)]), Now, Ct);
        await s.Db.ExecuteAsync("""UPDATE "TussProcedures" SET "Active" = false WHERE "Code" = '50001221'""", Ct);
        async Task<Answer> Put(params RuleItem?[] items) =>
            await TissHttp.ExecuteAsync(http => InsurerRuleEndpoints.SaveAsync(http, db, s.Provider, s.Insurer, new RulesRequest(items), Now, Ct));

        // Act
        var noBody = await TissHttp.ExecuteAsync(http => InsurerRuleEndpoints.SaveAsync(http, db, s.Provider, s.Insurer, null, Now, Ct));
        var nullItem = await Put(new RuleItem?[] { null });
        var noCode = await Put(Item(code: " "));
        var unknown = await Put(Item(code: "99999999"));
        var inactive = await Put(Item(code: "50001221", min: 40));
        var physio = await Put(Item(code: "50000144", min: 40));
        var duplicate = await Put(Item(min: 40), Item(month: 3));
        var minZero = await Put(Item(min: 0));
        var minBig = await Put(Item(min: 601));
        var monthZero = await Put(Item(month: 0));
        var yearZero = await Put(Item(year: 0));
        var prefixLong = await Put(Item(prefixes: ["F123"]));
        var prefixShape = await Put(Item(prefixes: ["1A"]));
        var prefixEmpty = await Put(Item(prefixes: [""]));
        var documentLong = await Put(Item(document: new string('d', 81)));
        var tooMany = await TissHttp.ExecuteAsync(http => InsurerRuleEndpoints.SaveAsync(http, db, s.Provider, s.Insurer,
            new RulesRequest(Enumerable.Range(0, InsurerRuleEndpoints.MaxRules + 1).Select(_ => (RuleItem?)Item()).ToList()), Now, Ct));
        var boundary = await Put(Item(min: 600, month: 1, year: 1, prefixes: ["F", "F4", "F41"], document: new string('d', 80)));

        // Assert
        noBody.Code.Should().Be("invalid_rule");
        nullItem.Code.Should().Be("invalid_rule");
        noCode.Code.Should().Be("invalid_rule");
        unknown.Code.Should().Be("unknown_procedure");
        inactive.Code.Should().Be("inactive_code");
        physio.Code.Should().Be("invalid_procedure");
        duplicate.Code.Should().Be("duplicate_rule");
        minZero.Code.Should().Be("invalid_rule");
        minBig.Code.Should().Be("invalid_rule");
        monthZero.Code.Should().Be("invalid_rule");
        yearZero.Code.Should().Be("invalid_rule");
        prefixLong.Code.Should().Be("invalid_rule");
        prefixShape.Code.Should().Be("invalid_rule");
        prefixEmpty.Code.Should().Be("invalid_rule");
        documentLong.Code.Should().Be("invalid_rule");
        tooMany.Code.Should().Be("invalid_rule");
        foreach (var refused in new[] { noBody, nullItem, noCode, unknown, inactive, physio, duplicate, minZero, minBig, monthZero, yearZero, prefixLong, prefixShape, prefixEmpty, documentLong, tooMany })
        {
            refused.Status.Should().Be(StatusCodes.Status400BadRequest);
            refused.CacheControl.Should().Be("no-store");
        }
        boundary.Status.Should().Be(StatusCodes.Status200OK);
        boundary.Json[0].GetProperty("cidPrefixes").GetArrayLength().Should().Be(3);
    }

    [Fact]
    public async Task Save_EmptyPrefixListAndBlankDocument_AreStoredAsNull()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => InsurerRuleEndpoints.SaveAsync(http, db, s.Provider, s.Insurer,
            new RulesRequest([Item(min: 50, prefixes: [], document: "  ")]), Now, Ct));

        // Assert
        answer.Json[0].GetProperty("cidPrefixes").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        answer.Json[0].GetProperty("requiredDocument").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
    }

    [Fact]
    public async Task Rules_OfTwoProviders_AreIndependent_AndGoWithTheInsurer()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        await InsurerRuleEndpoints.SaveAsync(new DefaultHttpContext(), db, s.Provider, s.Insurer, new RulesRequest([Item(min: 50)]), Now, Ct);
        await InsurerRuleEndpoints.SaveAsync(new DefaultHttpContext(), db, s.OtherProvider, s.OtherInsurer, new RulesRequest([Item(min: 30)]), Now, Ct);

        // Act
        var mine = await TissHttp.ExecuteAsync(http => InsurerRuleEndpoints.GetAsync(http, db, s.Provider, s.Insurer, Ct));
        var deleted = await TissHttp.ExecuteAsync(http => InsurerEndpoints.DeleteAsync(http, db, s.Provider, s.Insurer, Now, Ct));

        // Assert
        mine.Json[0].GetProperty("minDurationMinutes").GetInt32().Should().Be(50);
        deleted.Status.Should().Be(StatusCodes.Status204NoContent);
        (await s.Db.CountAsync("""SELECT count(*) FROM "InsurerRules" """, Ct)).Should().Be(1);
    }
}
