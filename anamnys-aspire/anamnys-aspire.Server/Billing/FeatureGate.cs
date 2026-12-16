using Anamnys.Server.Data;
using Anamnys.Server.Patients;

namespace Anamnys.Server.Billing;

// design/specs/2026-12-13-plan-entitlements-design.md §5. Every /api/phi route of a gated module declares either the feature
// key it uses (.RequiresFeature(key)) or why it is never gated (.NoFeatureGate(reason)); FeatureGateCoverageTests fails the
// test run when one declares neither.
public sealed record RequiresFeatureMetadata(string Key);

public sealed record NoFeatureGateMetadata(string Reason);

public static class FeatureGate
{
    // read_existing: reading or downloading what already exists; export: the account export; revoke: revoking a share;
    // delete: deleting one's own records. A downgrade removes the ability to produce more, never access to what was produced.
    public static readonly IReadOnlySet<string> Reasons = new HashSet<string>(StringComparer.Ordinal)
    {
        "read_existing", "export", "revoke", "delete",
    };

    public static TBuilder RequiresFeature<TBuilder>(this TBuilder builder, string key) where TBuilder : IEndpointConventionBuilder
    {
        if (!FeatureKeys.All.Contains(key))
        {
            throw new ArgumentOutOfRangeException(nameof(key), key, "Unknown feature key.");
        }
        return builder.WithMetadata(new RequiresFeatureMetadata(key));
    }

    public static TBuilder NoFeatureGate<TBuilder>(this TBuilder builder, string reason) where TBuilder : IEndpointConventionBuilder
    {
        if (!Reasons.Contains(reason))
        {
            throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown no-feature-gate reason.");
        }
        return builder.WithMetadata(new NoFeatureGateMetadata(reason));
    }

    // Runs on every /api/phi endpoint and acts only on those marked .RequiresFeature(key). A request without a provider session
    // goes on to the handler (401 first, a patient session included); a provider without the key gets the plan_required 403.
    public static RouteGroupBuilder AddFeatureGate(this RouteGroupBuilder group)
    {
        group.AddEndpointFilter(InvokeAsync);
        return group;
    }

    internal static async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (http.GetEndpoint()?.Metadata.GetMetadata<RequiresFeatureMetadata>() is not { } required
            || await PatientRecordEndpoints.ProviderIdAsync(http) is not { } providerId
            || (await EntitlementsOfAsync(http, providerId)).Keys.Contains(required.Key))
        {
            return await next(context);
        }
        return PlanRequired(required.Key);
    }

    // Distinguishable from a permission 403 by its body.
    public static IResult PlanRequired(string key) =>
        Results.Json(new { error = "plan_required", feature = key }, statusCode: StatusCodes.Status403Forbidden);

    // Resolved once per request (spec §4).
    private static readonly object EntitlementsKey = new();

    private static async Task<EntitlementSet> EntitlementsOfAsync(HttpContext http, Guid providerId)
    {
        if (http.Items.TryGetValue(EntitlementsKey, out var cached) && cached is EntitlementSet set)
        {
            return set;
        }
        var services = http.RequestServices;
        var clock = services.GetService<TimeProvider>() ?? TimeProvider.System;
        set = await Entitlements.ResolveAsync(
            services.GetRequiredService<AnamnysDbContext>(), services.GetRequiredService<BillingOptions>(), providerId, clock.GetUtcNow(),
            http.RequestAborted);
        http.Items[EntitlementsKey] = set;
        return set;
    }
}
