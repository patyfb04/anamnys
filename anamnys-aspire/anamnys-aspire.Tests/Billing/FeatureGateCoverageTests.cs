using System.Reflection;
using Anamnys.Server.Analysis;
using Anamnys.Server.Billing;
using Anamnys.Server.DocumentFacts;
using Anamnys.Server.Dossiers;
using Anamnys.Server.ExternalDocuments;
using Anamnys.Server.LiveSession;
using Anamnys.Server.Medications;
using Anamnys.Server.OwnRoom;
using Anamnys.Server.Scales;
using Anamnys.Server.Sharing;
using Anamnys.Server.SpeechMarkers;
using Anamnys.Server.Tiss;
using Anamnys.Tests.AccessLogs;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Anamnys.Tests.Billing;

// design/specs/2026-12-13-plan-entitlements-design.md §5, §7. Pure: reads the /api/phi route table as Program.cs maps it
// (ReadLogCoverageTests.PhiRouteEndpointsAsync). Every route whose handler lives in a gated module declares exactly one of
// .RequiresFeature(key) / .NoFeatureGate(reason); routes elsewhere declare neither. Themes is not listed: its routes are the
// note's theme tagging (core); the theme timeline and absence reads are the case analysis route.
public class FeatureGateCoverageTests
{
    public static readonly Type[] GatedModules =
    [
        typeof(ExternalDocumentEndpoints), typeof(FactEndpoints), typeof(ScaleEndpoints), typeof(CaseAnalysisEndpoints),
        typeof(PatientQuotesEndpoints), typeof(PlanAdherenceEndpoints), typeof(RecordSearchEndpoints), typeof(MedicationEndpoints),
        typeof(SpeechMarkerEndpoints), typeof(ShareEndpoints), typeof(DossierEndpoints), typeof(RoomEndpoints), typeof(MarkEndpoints),
        typeof(AuthorizationEndpoints), typeof(BatchEndpoints), typeof(CatalogEndpoints), typeof(DenialEndpoints), typeof(GuideEndpoints),
        typeof(InsurerEndpoints), typeof(InsurerRuleEndpoints), typeof(PatientPlanEndpoints),
    ];

    // The GETs that are the feature itself (analysis views, spec §5) or produce something (the own room is created on first
    // read). Every other GET of a gated module reads what exists and is never gated.
    public static readonly string[] FeatureGets =
    [
        "GET /api/phi/providers/me/patients/{patientId:guid}/analysis",
        "GET /api/phi/providers/me/patients/{patientId:guid}/quotes",
        "GET /api/phi/providers/me/patients/{patientId:guid}/plan-adherence",
        "GET /api/phi/providers/me/patients/{patientId:guid}/timeline",
        "GET /api/phi/notes/{noteId:guid}/speech-markers",
        "GET /api/phi/patients/{patientId:guid}/speech-markers",
        "GET /api/phi/appointments/{id:guid}/room/",
    ];

    [Fact]
    public async Task EveryGatedModuleRoute_DeclaresExactlyOneOfRequiresFeatureOrNoFeatureGate()
    {
        // Arrange
        var routes = await RoutesAsync();

        // Act
        var offending = routes.Where(r => r.Gated && r.Declarations != 1).Select(r => $"{r.Key} ({r.Declarations})").ToList();

        // Assert
        routes.Should().Contain(r => r.Gated).And.Contain(r => !r.Gated);
        offending.Should().BeEmpty("every route of a gated module needs .RequiresFeature(key) or .NoFeatureGate(reason); missing: {0}",
            string.Join(", ", offending));
    }

    [Fact]
    public async Task NoRouteOutsideTheGatedModules_CarriesADeclaration()
    {
        // Arrange
        var routes = await RoutesAsync();

        // Act
        var stray = routes.Where(r => !r.Gated && r.Declarations > 0).Select(r => r.Key);

        // Assert
        stray.Should().BeEmpty("only the gated modules of spec §5 are gated; safety plan, notes, themes, recording are never");
    }

    [Fact]
    public async Task GetsThatRequireAFeature_AreExactlyTheFeatureViews()
    {
        // Arrange
        var routes = await RoutesAsync();

        // Act
        var gets = routes.Where(r => r.Method == "GET" && r.Feature is not null).Select(r => r.Key);

        // Assert
        gets.Should().BeEquivalentTo(FeatureGets);
    }

    [Fact]
    public async Task Deletes_AreNeverGated()
    {
        // Arrange
        var routes = await RoutesAsync();

        // Act
        var deletes = routes.Where(r => r.Gated && r.Method == "DELETE").ToList();

        // Assert
        deletes.Should().NotBeEmpty().And.OnlyContain(r => r.Reason == "delete");
    }

    // The route -> declaration table of the task report.
    public static async Task<IReadOnlyList<(string Key, string Declaration)>> MappingAsync() =>
        (await RoutesAsync()).Where(r => r.Gated)
            .Select(r => (r.Key, r.Feature is { } f ? $"RequiresFeature {f}" : $"NoFeatureGate {r.Reason}"))
            .OrderBy(r => r.Key, StringComparer.Ordinal).ToList();

    internal sealed record GateRoute(string Method, string Route, bool Gated, string? Feature, string? Reason, int Declarations)
    {
        public string Key => $"{Method} {Route}";
    }

    internal static async Task<List<GateRoute>> RoutesAsync() =>
        (await ReadLogCoverageTests.PhiRouteEndpointsAsync())
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Select(method =>
            {
                var features = e.Metadata.GetOrderedMetadata<RequiresFeatureMetadata>();
                var reasons = e.Metadata.GetOrderedMetadata<NoFeatureGateMetadata>();
                return new GateRoute(method, e.RoutePattern.RawText!, GatedModules.Contains(ModuleOf(e)),
                    features.FirstOrDefault()?.Key, reasons.FirstOrDefault()?.Reason, features.Count + reasons.Count);
            }))
            .ToList();

    // The class whose Map... method declared the handler: the lambda's compiler-generated class is nested in it.
    private static Type? ModuleOf(RouteEndpoint endpoint)
    {
        var type = endpoint.Metadata.GetMetadata<MethodInfo>()?.DeclaringType;
        while (type?.DeclaringType is { } outer)
        {
            type = outer;
        }
        return type;
    }
}
