using System.Net;
using System.Text.Json;
using Anamnys.Server.Billing;
using Anamnys.Tests.AccessLogs;
using Anamnys.Tests.Auth;
using Anamnys.Tests.Retention;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Anamnys.Tests.Billing;

// design/specs/2026-12-13-plan-entitlements-design.md §6. The route answers 401 without a session through the running app; the
// handler's answer (body shape, no-store) is checked on a scratch database. Not a read of patient data (.NoReadLog("settings")).
[Collection(SharedAppHostCollection.Name)]
public class EntitlementEndpointTests(SharedAppHostFixture fixture)
{
    private static readonly Uri ProviderBaseAddress = new("http://localhost:5273/");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GetEntitlements_WithoutSession_Returns401()
    {
        // Arrange
        using var client = new HttpClient { BaseAddress = ProviderBaseAddress };
        await BrowserSession.WaitForDevServerAsync(client, "/provider/", Ct);

        // Act
        using var response = await client.GetAsync("/api/phi/me/entitlements", Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task RouteTable_GetEntitlements_DeclaresNoReadLogSettings()
    {
        // Arrange
        var endpoints = await ReadLogCoverageTests.PhiEndpointsAsync();

        // Act
        var route = endpoints.Single(e => e.Route == "/api/phi/me/entitlements");

        // Assert
        (route.Method, route.NoReadLog, route.Declarations).Should().Be(("GET", "settings", 1));
    }

    [Fact]
    public async Task GetAsync_BillingDisabled_AnswersAllSixKeysAndBillingDisabled_NoStore()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        await using var db = s.CreateDbContext();

        // Act
        var (status, cacheControl, body) = await ExecuteAsync(http =>
            EntitlementEndpoints.GetAsync(http, db, new BillingOptions(), provider, EntitlementsTests.Now, Ct));

        // Assert
        status.Should().Be(StatusCodes.Status200OK);
        cacheControl.Should().Be("no-store");
        using var json = JsonDocument.Parse(body);
        json.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal("keys", "status", "planCode", "trialEndsAt");
        json.RootElement.GetProperty("keys").EnumerateArray().Select(k => k.GetString()).Should().BeEquivalentTo(FeatureKeys.All);
        json.RootElement.GetProperty("status").GetString().Should().Be("billing_disabled");
        json.RootElement.GetProperty("planCode").ValueKind.Should().Be(JsonValueKind.Null);
        json.RootElement.GetProperty("trialEndsAt").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task GetAsync_LaunchTrial_AnswersTrialingWithItsEnd()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        await s.ExecuteAsync("""UPDATE "Providers" SET "CreatedAt" = @at WHERE "Id" = @p""", Ct,
            ("at", EntitlementsTests.EnabledAt.AddDays(-1)), ("p", provider));
        await using var db = s.CreateDbContext();
        var options = new BillingOptions { Enabled = true, EnabledAt = EntitlementsTests.EnabledAt };

        // Act
        var (status, _, body) = await ExecuteAsync(http => EntitlementEndpoints.GetAsync(http, db, options, provider, EntitlementsTests.Now, Ct));

        // Assert
        status.Should().Be(StatusCodes.Status200OK);
        using var json = JsonDocument.Parse(body);
        json.RootElement.GetProperty("status").GetString().Should().Be("trialing");
        json.RootElement.GetProperty("trialEndsAt").GetDateTimeOffset().Should().Be(EntitlementsTests.EnabledAt.AddDays(14));
    }

    // Runs a handler's result the way the pipeline does, against an in-memory response.
    private static async Task<(int Status, string CacheControl, string Body)> ExecuteAsync(Func<HttpContext, Task<IResult>> handler)
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        using var body = new MemoryStream();
        http.Response.Body = body;
        var result = await handler(http);
        await result.ExecuteAsync(http);
        return (http.Response.StatusCode, http.Response.Headers.CacheControl.ToString(), System.Text.Encoding.UTF8.GetString(body.ToArray()));
    }
}
