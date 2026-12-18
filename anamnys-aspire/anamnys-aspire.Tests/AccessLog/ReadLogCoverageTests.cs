using Anamnys.Server;
using Anamnys.Server.AccessLogs;
using Anamnys.Server.Data;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Anamnys.Tests.AccessLogs;

// design/specs/2026-12-06-phi-read-logging-design.md §4, §9. Maps the /api/phi group exactly as Program.cs does (PhiApi.MapPhiApi)
// on a bare WebApplication and reads its EndpointDataSource: every GET, and every POST that returns patient content, must
// declare exactly one of .LogsRead(kind) / .NoReadLog(reason). Pure: nothing is served and no database is opened; the
// services are registered only so the minimal-API binder recognizes them.
public class ReadLogCoverageTests
{
    // The POSTs under /api/phi that return patient content (a download link, a PDF, a document's or note's content, search
    // results), found by reading every MapPost of the group. The other POSTs change data and answer ids or statuses.
    public static readonly string[] ContentPosts =
    [
        "POST /api/phi/providers/me/patients/search",
        "POST /api/phi/providers/me/notes/search",
        "POST /api/phi/providers/me/documents/search",
        "POST /api/phi/providers/me/external-documents/search",
        "POST /api/phi/providers/me/patients/{patientId:guid}/record-search",
        "POST /api/phi/providers/me/notes/{noteId:guid}/export",
        "POST /api/phi/providers/me/documents/{documentId:guid}/export",
        "POST /api/phi/providers/me/external-documents/{id:guid}/open",
        "POST /api/phi/providers/me/exports/{id:guid}/download",
        "POST /api/phi/dossiers/{id:guid}/download",
        "POST /api/phi/providers/me/disclosure-authorizations/{authorizationId:guid}/term/open",
        "POST /api/phi/providers/me/notes/{noteId:guid}/themes/suggest",
        "POST /api/phi/finance/comprovante",
        "POST /api/phi/finance/comprovante/email",
    ];

    [Fact]
    public async Task EveryPhiGetAndContentPost_DeclaresExactlyOneOfLogsReadOrNoReadLog()
    {
        // Arrange
        var endpoints = await PhiEndpointsAsync();

        // Act
        var offending = endpoints
            .Where(e => e.Method == "GET" || ContentPosts.Contains(e.Key))
            .Where(e => e.Declarations != 1)
            .Select(e => $"{e.Key} ({e.Declarations} declarations)")
            .ToList();

        // Assert
        endpoints.Should().Contain(e => e.Method == "GET").And.HaveCountGreaterThan(100);
        offending.Should().BeEmpty("every GET and content POST of /api/phi needs .LogsRead(kind) or .NoReadLog(reason); missing: {0}",
            string.Join(", ", offending));
    }

    [Fact]
    public async Task ContentPostAllowlist_NamesOnlyExistingPostRoutes()
    {
        // Arrange
        var endpoints = await PhiEndpointsAsync();

        // Act
        var keys = endpoints.Select(e => e.Key).ToHashSet();

        // Assert
        ContentPosts.Where(p => !keys.Contains(p)).Should().BeEmpty();
    }

    [Fact]
    public async Task NoOtherRouteCarriesADeclaration_ExceptGetsAndContentPosts()
    {
        // Arrange
        var endpoints = await PhiEndpointsAsync();

        // Act
        var stray = endpoints.Where(e => e.Method != "GET" && !ContentPosts.Contains(e.Key) && e.Declarations > 0).Select(e => e.Key);

        // Assert
        stray.Should().BeEmpty("a mutation is not a read; declare it only when it returns patient content (and list it above)");
    }

    [Fact]
    public async Task AccessLogRoutes_AreNotThemselvesLogged()
    {
        // Arrange
        var endpoints = await PhiEndpointsAsync();

        // Act
        var routes = endpoints.Where(e => e.Route.EndsWith("/access-log") || e.Route.EndsWith("/history")).ToList();

        // Assert
        routes.Select(e => e.Key).Should().BeEquivalentTo(
            "GET /api/phi/patients/{patientId:guid}/access-log", "GET /api/phi/appointments/{appointmentId:guid}/history");
        routes.Should().OnlyContain(e => e.NoReadLog == "access_log" && e.LogsRead == null);
    }

    // The route -> kind table of the task report, printed by the test run's output when needed.
    public static async Task<IReadOnlyList<(string Key, string Declaration)>> MappingAsync() =>
        (await PhiEndpointsAsync())
            .Where(e => e.Declarations > 0)
            .Select(e => (e.Key, e.LogsRead is { } r ? $"LogsRead {r}" : $"NoReadLog {e.NoReadLog}"))
            .OrderBy(e => e.Key, StringComparer.Ordinal)
            .ToList();

    internal sealed record PhiEndpoint(string Method, string Route, string? LogsRead, string? NoReadLog, int Declarations)
    {
        public string Key => $"{Method} {Route}";
    }

    internal static async Task<List<PhiEndpoint>> PhiEndpointsAsync() =>
        (await PhiRouteEndpointsAsync())
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Select(method =>
            {
                var logsRead = e.Metadata.GetOrderedMetadata<LogsReadMetadata>();
                var noReadLog = e.Metadata.GetOrderedMetadata<NoReadLogMetadata>();
                return new PhiEndpoint(method, e.RoutePattern.RawText!, logsRead.FirstOrDefault()?.Resource, noReadLog.FirstOrDefault()?.Reason,
                    logsRead.Count + noReadLog.Count);
            }))
            .ToList();

    // The /api/phi route endpoints as Program.cs maps them (shared with FeatureGateCoverageTests).
    internal static async Task<List<RouteEndpoint>> PhiRouteEndpointsAsync()
    {
        var builder = WebApplication.CreateBuilder();
        RegisterServices(builder.Services);
        await using var app = builder.Build();
        app.MapPhiApi();
        return ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(d => d.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api/phi/", StringComparison.Ordinal))
            .ToList();
    }

    // Only registrations: the binder asks whether a parameter type is a service; nothing here is ever resolved.
    private static void RegisterServices(IServiceCollection services)
    {
        services.AddDbContext<AnamnysDbContext>(o => o.UseNpgsql("Host=unused"));
        services.AddSingleton(TimeProvider.System);
        foreach (var type in ServiceTypes)
        {
            services.AddSingleton(type, _ => throw new InvalidOperationException($"{type.Name} is registered for endpoint binding only."));
        }
    }

    private static readonly Type[] ServiceTypes =
    [
        typeof(Anamnys.Server.Storage.INoteFileStore), typeof(Anamnys.Server.OwnRoom.OwnRoomOptions), typeof(Anamnys.Server.Integrity.ITimestampAuthority),
        typeof(Anamnys.Server.LiveSession.TranscriptionQueue), typeof(Anamnys.Server.Themes.ThemeLocateQueue),
        typeof(Anamnys.Server.Pseudonymization.PseudonymizationHolds), typeof(Anamnys.Server.Email.IEmailSender), typeof(Anamnys.Server.DocumentFacts.FactQueue),
        typeof(Anamnys.Server.Sharing.ShareAttemptLimiter), typeof(Anamnys.Server.Dossiers.DossierQueue), typeof(Anamnys.Server.ExternalDocuments.ScanQueue),
        typeof(Anamnys.Server.DocumentReading.ReadQueue), typeof(Anamnys.Server.ExternalDocuments.IVirusScanner), typeof(Anamnys.Server.Themes.IThemeSuggester),
        typeof(Anamnys.Server.Exports.ExportQueue), typeof(Anamnys.Server.Pseudonymization.BackfillWorker),
        typeof(Anamnys.Server.OwnRoom.TurnCredentials), typeof(Anamnys.Server.OwnRoom.RoomSignals), typeof(Anamnys.Server.Themes.ThemeWarmupSignal),
        typeof(Microsoft.AspNetCore.DataProtection.IDataProtectionProvider), typeof(Anamnys.Server.Billing.BillingOptions),
    ];
}
