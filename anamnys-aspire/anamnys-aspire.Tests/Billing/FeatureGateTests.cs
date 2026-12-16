using System.Security.Claims;
using System.Text.Json;
using Anamnys.Server.Auth;
using Anamnys.Server.Billing;
using Anamnys.Server.Data;
using Anamnys.Server.LiveSession;
using Anamnys.Tests.AccessLogs;
using Anamnys.Tests.Retention;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Anamnys.Tests.Billing;

// design/specs/2026-12-13-plan-entitlements-design.md §5, §7. The gate (FeatureGate.InvokeAsync) runs against the real route
// metadata of the /api/phi table, a scratch database with the seeded plans and Billing:Enabled set in the options, the way the
// pipeline calls it; the handler is a stand-in answering 200, so "passes" means the gate called it. The hub checks run on a
// TranscriptionHub built over the same scratch database.
[Collection(SharedAppHostCollection.Name)]
public class FeatureGateTests(SharedAppHostFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly BillingOptions On = new() { Enabled = true, EnabledAt = EntitlementsTests.EnabledAt };

    // Per key: a producing route and a read_existing route of the same module.
    public static TheoryData<string, string, string> Routes => new()
    {
        { FeatureKeys.ExternalDocuments, "POST /api/phi/providers/me/patients/{patientId:guid}/external-documents",
            "GET /api/phi/providers/me/patients/{patientId:guid}/external-documents" },
        { FeatureKeys.Scales, "POST /api/phi/providers/me/patients/{id:guid}/scales", "GET /api/phi/providers/me/patients/{id:guid}/scales" },
        { FeatureKeys.Longitudinal, "GET /api/phi/providers/me/patients/{patientId:guid}/analysis",
            "GET /api/phi/providers/me/notes/{noteId:guid}/quotes" },
        { FeatureKeys.Sharing, "POST /api/phi/providers/me/documents/{documentId:guid}/share-links", "GET /api/phi/providers/me/shares" },
        { FeatureKeys.OwnRoom, "POST /api/phi/appointments/{id:guid}/room/link", "GET /api/phi/providers/me/room-settings" },
        { FeatureKeys.Tiss, "POST /api/phi/tiss-guides/{id:guid}/ready", "GET /api/phi/tiss-guides/" },
    };

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task Essencial_ProducingRoute_IsRefusedWithPlanRequired(string key, string producing, string reading)
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await SubscribedAsync(s, "essencial");

        // Act
        var (status, body) = await GateAsync(s, On, provider, producing);
        var (readStatus, _) = await GateAsync(s, On, provider, reading);

        // Assert
        status.Should().Be(StatusCodes.Status403Forbidden);
        using var json = JsonDocument.Parse(body);
        json.RootElement.EnumerateObject().Select(p => (p.Name, p.Value.GetString())).Should().Equal(("error", "plan_required"), ("feature", key));
        readStatus.Should().Be(StatusCodes.Status200OK, "reading what exists is never gated");
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task Completo_ProducingRoute_Passes(string key, string producing, string reading)
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await SubscribedAsync(s, "completo");

        // Act
        var (status, _) = await GateAsync(s, On, provider, producing);

        // Assert
        status.Should().Be(StatusCodes.Status200OK, $"completo has {key} ({reading} aside)");
    }

    [Fact]
    public async Task BillingDisabled_EveryProducingRoute_Passes_EvenWithoutSubscription()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var producing = Routes.Select(r => r.Data.Item2).ToList();

        // Act
        var statuses = new List<int>();
        foreach (var route in producing)
        {
            statuses.Add((await GateAsync(s, new BillingOptions(), provider, route)).Status);
        }

        // Assert
        statuses.Should().HaveCount(6).And.OnlyContain(code => code == StatusCodes.Status200OK);
    }

    [Fact]
    public async Task WithoutProviderSession_GoesOnToTheHandler()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);

        // Act
        var (status, _) = await GateAsync(s, On, null, "POST /api/phi/tiss-guides/{id:guid}/ready");

        // Assert
        status.Should().Be(StatusCodes.Status200OK, "the handler answers 401 first; the gate never answers for a missing session");
    }

    [Fact]
    public async Task Hub_Essencial_RoomRecordingAndMarksRefused_InPersonAndTabCaptureNotGated()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await SubscribedAsync(s, "essencial");
        var patient = await s.AddPatientAsync(provider, "Gate", Ct);
        await using var db = s.CreateDbContext();
        var hub = Hub(db, provider);

        // Act
        var room = await hub.BeginRecording(Guid.NewGuid(), patient, null, "DAP", "pt", "session", false, RecordingSources.Room);
        var inPerson = await hub.BeginRecording(Guid.NewGuid(), patient, null, "DAP", "pt", "dictation", true, RecordingSources.InPerson);
        var capture = await hub.BeginRecording(Guid.NewGuid(), patient, null, "DAP", "pt", "session", false, RecordingSources.OnlineCapture);
        var toRoom = await hub.SwitchSource(Guid.NewGuid(), RecordingSources.Room);
        var mark = await hub.Mark(Guid.NewGuid(), null);

        // Assert
        room.Status.Should().Be("plan_required");
        inPerson.Status.Should().Be("ok");
        capture.Status.Should().NotBe("plan_required");
        toRoom.Status.Should().Be("plan_required");
        mark.Status.Should().Be("plan_required");
    }

    [Fact]
    public async Task Hub_Completo_RoomRecordingNotGated()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await SubscribedAsync(s, "completo");
        var patient = await s.AddPatientAsync(provider, "Gate", Ct);
        await using var db = s.CreateDbContext();
        var hub = Hub(db, provider);

        // Act
        var room = await hub.BeginRecording(Guid.NewGuid(), patient, null, "DAP", "pt", "session", false, RecordingSources.Room);
        var mark = await hub.Mark(Guid.NewGuid(), null);

        // Assert
        room.Status.Should().NotBe("plan_required");
        mark.Status.Should().NotBe("plan_required");
    }

    private static async Task<Guid> SubscribedAsync(RetentionScratch s, string plan)
    {
        var provider = await s.AddProviderAsync(Ct);
        await s.ExecuteAsync(
            """
            INSERT INTO "Subscriptions" ("ProviderId","PlanId","Status")
            SELECT @p, "Id", 'active' FROM "Plans" WHERE "Code" = @code AND "Version" = 1
            """, Ct, ("p", provider), ("code", plan));
        return provider;
    }

    // Runs the gate on the real route's metadata; the stand-in handler answers 200.
    private static async Task<(int Status, string Body)> GateAsync(RetentionScratch s, BillingOptions options, Guid? provider, string key)
    {
        var endpoint = (await ReadLogCoverageTests.PhiRouteEndpointsAsync())
            .Single(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Any(m => $"{m} {e.RoutePattern.RawText}" == key));
        await using var db = s.CreateDbContext();
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(db)
            .AddSingleton(options)
            .AddSingleton<TimeProvider>(new FakeTimeProvider(EntitlementsTests.Now))
            .AddSingleton<IAuthenticationService>(new StubAuthentication(provider))
            .BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        http.SetEndpoint(endpoint);
        using var body = new MemoryStream();
        http.Response.Body = body;

        var result = await FeatureGate.InvokeAsync(new DefaultEndpointFilterInvocationContext(http), _ => ValueTask.FromResult<object?>(Results.Ok()));
        await ((IResult)result!).ExecuteAsync(http);
        return (http.Response.StatusCode, System.Text.Encoding.UTF8.GetString(body.ToArray()));
    }

    private static TranscriptionHub Hub(AnamnysDbContext db, Guid provider)
    {
        var clock = new FakeTimeProvider(EntitlementsTests.Now);
        return new TranscriptionHub(new RecordingBuffers(clock), new TranscriptionQueue(), db, clock, NullLogger<TranscriptionHub>.Instance, [], On)
        {
            Context = new ProviderCallerContext(Principal(provider)),
        };
    }

    private static ClaimsPrincipal Principal(Guid provider) =>
        new(new ClaimsIdentity([new Claim(AnamnysClaims.LocalId, provider.ToString())], AuthSchemes.ProviderCookie));

    private sealed class StubAuthentication(Guid? provider) : IAuthenticationService
    {
        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
            Task.FromResult(provider is { } id && scheme == AuthSchemes.ProviderCookie
                ? AuthenticateResult.Success(new AuthenticationTicket(Principal(id), scheme))
                : AuthenticateResult.NoResult());

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) => Task.CompletedTask;
        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
    }

    private sealed class ProviderCallerContext(ClaimsPrincipal user) : HubCallerContext
    {
        public override string ConnectionId => "gate-test";
        public override string? UserIdentifier => null;
        public override ClaimsPrincipal? User => user;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features { get; } = new FeatureCollection();
        public override CancellationToken ConnectionAborted => Ct;
        public override void Abort() { }
    }
}
