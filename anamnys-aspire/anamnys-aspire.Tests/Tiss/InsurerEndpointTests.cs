using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Anamnys.Server.Tiss;
using Anamnys.Tests.Auth;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static Anamnys.Tests.Tiss.TissScene;

namespace Anamnys.Tests.Tiss;

// design/specs/2026-11-28-tiss-guides-design.md §3 "Insurers and prices", "Catalog". Every TISS route answers 401 without a
// session through the running app; the handlers (codes, shapes, scoping, no-store, audit) run on a scratch database.
[Collection(SharedAppHostCollection.Name)]
public class InsurerEndpointTests(SharedAppHostFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string AnyId = "00000000-0000-0000-0000-000000000001";

    [Theory]
    [InlineData("GET", "insurers")]
    [InlineData("POST", "insurers")]
    [InlineData("PUT", "insurers/" + AnyId)]
    [InlineData("DELETE", "insurers/" + AnyId)]
    [InlineData("POST", "insurers/" + AnyId + "/restore")]
    [InlineData("GET", "insurers/" + AnyId + "/prices")]
    [InlineData("PUT", "insurers/" + AnyId + "/prices")]
    [InlineData("GET", "tuss-procedures?profession=psychology")]
    [InlineData("GET", "patients/" + AnyId + "/plans")]
    [InlineData("POST", "patients/" + AnyId + "/plans")]
    [InlineData("PUT", "patients/" + AnyId + "/plans/" + AnyId)]
    [InlineData("DELETE", "patients/" + AnyId + "/plans/" + AnyId)]
    [InlineData("GET", "tiss-guides")]
    [InlineData("GET", "tiss-guides/" + AnyId)]
    [InlineData("PUT", "tiss-guides/" + AnyId)]
    [InlineData("POST", "tiss-guides/" + AnyId + "/ready")]
    [InlineData("POST", "tiss-guides/" + AnyId + "/draft")]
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
    public async Task Insurers_CreateListUpdate_AnswerTheirShapesScopedAndAudited()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        var body = new InsurerRequest(" Bradesco Saúde ", "005711", "998877", "https://portal.example");

        // Act
        var created = await TissHttp.ExecuteAsync(http => InsurerEndpoints.CreateAsync(http, db, s.Provider, body, Now, Ct));
        var id = created.Json.GetProperty("id").GetGuid();
        var duplicate = await TissHttp.ExecuteAsync(http => InsurerEndpoints.CreateAsync(http, db, s.Provider, body with { Name = "Bradesco Saúde" }, Now, Ct));
        var badAns = await TissHttp.ExecuteAsync(http => InsurerEndpoints.CreateAsync(http, db, s.Provider, body with { Name = "X", AnsRegistry = "12345" }, Now, Ct));
        var longCode = await TissHttp.ExecuteAsync(http => InsurerEndpoints.CreateAsync(http, db, s.Provider, body with { Name = "Y", ProviderCode = "123456789012345" }, Now, Ct));
        var noName = await TissHttp.ExecuteAsync(http => InsurerEndpoints.CreateAsync(http, db, s.Provider, body with { Name = " " }, Now, Ct));
        var updated = await TissHttp.ExecuteAsync(http => InsurerEndpoints.UpdateAsync(http, db, s.Provider, id, body with { ProviderCode = "111" }, Now, Ct));
        var foreign = await TissHttp.ExecuteAsync(http => InsurerEndpoints.UpdateAsync(http, db, s.OtherProvider, id, body, Now, Ct));
        var list = await TissHttp.ExecuteAsync(http => InsurerEndpoints.ListAsync(http, db, s.Provider, Ct));
        var otherList = await TissHttp.ExecuteAsync(http => InsurerEndpoints.ListAsync(http, db, s.OtherProvider, Ct));

        // Assert
        foreach (var answer in new[] { created, duplicate, badAns, longCode, noName, updated, foreign, list })
        {
            answer.CacheControl.Should().Be("no-store");
        }
        created.Status.Should().Be(StatusCodes.Status201Created);
        created.Json.EnumerateObject().Select(p => p.Name).Should().Equal("id", "name", "ansRegistry", "providerCode", "portalUrl", "archivedAt");
        created.Json.GetProperty("name").GetString().Should().Be("Bradesco Saúde");
        duplicate.Status.Should().Be(StatusCodes.Status409Conflict);
        duplicate.Code.Should().Be("duplicate_name");
        badAns.Code.Should().Be("invalid_ans_registry");
        longCode.Code.Should().Be("invalid_provider_code");
        noName.Code.Should().Be("invalid_name");
        updated.Status.Should().Be(StatusCodes.Status200OK);
        updated.Json.GetProperty("providerCode").GetString().Should().Be("111");
        foreign.Status.Should().Be(StatusCodes.Status404NotFound);
        list.Json.EnumerateArray().Select(i => i.GetProperty("name").GetString()).Should().Equal("Bradesco Saúde", "Unimed");
        otherList.Json.EnumerateArray().Select(i => i.GetProperty("name").GetString()).Should().Equal("Outra");
        (await s.AuditAsync("insurer_changed", Ct)).Should().BeEquivalentTo($"created  {id}", $"updated  {id}");
    }

    [Fact]
    public async Task Delete_UnusedInsurer_IsDeleted_UsedInsurerIsArchivedAndRestorable()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var unused = await s.AddInsurerAsync(s.Provider, "Sem uso", Ct);
        await s.AddPriceAsync(s.Provider, unused, "50000470", 100m, Today, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var deleted = await TissHttp.ExecuteAsync(http => InsurerEndpoints.DeleteAsync(http, db, s.Provider, unused, Now, Ct));
        var foreign = await TissHttp.ExecuteAsync(http => InsurerEndpoints.DeleteAsync(http, db, s.OtherProvider, s.Insurer, Now, Ct));
        var archived = await TissHttp.ExecuteAsync(http => InsurerEndpoints.DeleteAsync(http, db, s.Provider, s.Insurer, Now, Ct));
        var restored = await TissHttp.ExecuteAsync(http => InsurerEndpoints.RestoreAsync(http, db, s.Provider, s.Insurer, Now, Ct));

        // Assert
        deleted.Status.Should().Be(StatusCodes.Status204NoContent);
        (await s.Db.CountAsync("""SELECT count(*) FROM "Insurers" WHERE "Id" = @i""", Ct, ("i", unused))).Should().Be(0);
        foreign.Status.Should().Be(StatusCodes.Status404NotFound);
        archived.Status.Should().Be(StatusCodes.Status200OK);
        archived.Json.GetProperty("archivedAt").GetDateTimeOffset().Should().Be(Now);
        restored.Status.Should().Be(StatusCodes.Status200OK);
        restored.Json.GetProperty("archivedAt").ValueKind.Should().Be(JsonValueKind.Null);
        (await s.AuditAsync("insurer_changed", Ct)).Should().BeEquivalentTo($"deleted  {unused}", $"archived  {s.Insurer}", $"restored  {s.Insurer}");
    }

    [Fact]
    public async Task Prices_SaveAndGet_ReplaceTheTableAndValidate()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await s.AddPriceAsync(s.Provider, s.Insurer, "50001183", 80m, new DateOnly(2025, 1, 1), Ct);
        await s.Db.ExecuteAsync("""UPDATE "TussProcedures" SET "Active" = false WHERE "Code" = '50001248'""", Ct);
        await using var db = s.CreateDbContext();
        var body = new PricesRequest([
            new PriceItem("50000470", 150m, new DateOnly(2026, 1, 1)),
            new PriceItem("50000470", 165.5m, new DateOnly(2026, 7, 1)),
        ]);

        // Act
        var saved = await TissHttp.ExecuteAsync(http => InsurerEndpoints.SavePricesAsync(http, db, s.Provider, s.Insurer, body, Now, Ct));
        var get = await TissHttp.ExecuteAsync(http => InsurerEndpoints.GetPricesAsync(http, db, s.Provider, s.Insurer, Ct));
        var duplicate = await TissHttp.ExecuteAsync(http => InsurerEndpoints.SavePricesAsync(http, db, s.Provider, s.Insurer,
            new PricesRequest([new PriceItem("50000470", 1m, Today), new PriceItem("50000470", 2m, Today)]), Now, Ct));
        var unknown = await TissHttp.ExecuteAsync(http => InsurerEndpoints.SavePricesAsync(http, db, s.Provider, s.Insurer,
            new PricesRequest([new PriceItem("99999999", 1m, Today)]), Now, Ct));
        var inactive = await TissHttp.ExecuteAsync(http => InsurerEndpoints.SavePricesAsync(http, db, s.Provider, s.Insurer,
            new PricesRequest([new PriceItem("50001248", 1m, Today)]), Now, Ct));
        var zero = await TissHttp.ExecuteAsync(http => InsurerEndpoints.SavePricesAsync(http, db, s.Provider, s.Insurer,
            new PricesRequest([new PriceItem("50000470", 0m, Today)]), Now, Ct));
        var cents = await TissHttp.ExecuteAsync(http => InsurerEndpoints.SavePricesAsync(http, db, s.Provider, s.Insurer,
            new PricesRequest([new PriceItem("50000470", 1.234m, Today)]), Now, Ct));
        var foreign = await TissHttp.ExecuteAsync(http => InsurerEndpoints.GetPricesAsync(http, db, s.OtherProvider, s.Insurer, Ct));

        // Assert
        saved.Status.Should().Be(StatusCodes.Status200OK);
        get.CacheControl.Should().Be("no-store");
        var rows = get.Json.EnumerateArray().ToList();
        rows.Should().HaveCount(2);
        rows[0].EnumerateObject().Select(p => p.Name).Should().Equal("procedureCode", "description", "unitValue", "validFrom");
        rows[0].GetProperty("validFrom").GetString().Should().Be("2026-01-01");
        rows[1].GetProperty("unitValue").GetDecimal().Should().Be(165.5m);
        duplicate.Code.Should().Be("duplicate_price");
        unknown.Code.Should().Be("unknown_procedure");
        inactive.Code.Should().Be("inactive_code");
        zero.Code.Should().Be("invalid_price");
        cents.Code.Should().Be("invalid_price");
        foreign.Status.Should().Be(StatusCodes.Status404NotFound);
        (await s.AuditAsync("insurer_changed", Ct)).Should().Equal($"prices  {s.Insurer}");
    }

    [Fact]
    public async Task Catalog_ByProfession_ListsActiveCodesOnly()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        await s.Db.ExecuteAsync("""UPDATE "TussProcedures" SET "Active" = false WHERE "Code" = '50001248'""", Ct);
        await using var db = s.CreateDbContext();

        // Act
        var psychology = await TissHttp.ExecuteAsync(http => CatalogEndpoints.ListAsync(http, db, "psychology", Ct));
        var all = await TissHttp.ExecuteAsync(http => CatalogEndpoints.ListAsync(http, db, null, Ct));
        var bad = await TissHttp.ExecuteAsync(http => CatalogEndpoints.ListAsync(http, db, "dentistry", Ct));

        // Assert
        psychology.CacheControl.Should().Be("no-store");
        var codes = psychology.Json.EnumerateArray().Select(i => i.GetProperty("code").GetString()).ToList();
        codes.Should().Equal("50000470", "50000489", "50000497", "50000500", "50001183", "50001191", "50001221");
        psychology.Json[0].EnumerateObject().Select(p => p.Name).Should()
            .Equal("code", "description", "profession", "minDurationMinutes", "checkedAgainst");
        all.Json.GetArrayLength().Should().Be(31);
        bad.Status.Should().Be(StatusCodes.Status400BadRequest);
        bad.Code.Should().Be("invalid_profession");
        (await db.TussProcedures.CountAsync(Ct)).Should().Be(32);
    }
}
