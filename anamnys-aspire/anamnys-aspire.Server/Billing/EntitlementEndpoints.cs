using Anamnys.Server.AccessLogs;
using Anamnys.Server.Data;
using Anamnys.Server.Patients;

namespace Anamnys.Server.Billing;

// design/specs/2026-12-13-plan-entitlements-design.md §6. PHI group, signed-in provider only: 401 first, every answer
// no-store. No patient data (.NoReadLog("settings")). Keys in ordinal order.
public static class EntitlementEndpoints
{
    public static void MapEntitlementEndpoints(this RouteGroupBuilder phi)
    {
        phi.MapGet("me/entitlements", async (HttpContext http, AnamnysDbContext db, BillingOptions options, TimeProvider clock, CancellationToken ct) =>
        {
            if (await PatientRecordEndpoints.ProviderIdAsync(http) is not { } providerId)
            {
                http.Response.Headers.CacheControl = "no-store";
                return Results.Unauthorized();
            }
            return await GetAsync(http, db, options, providerId, clock.GetUtcNow(), ct);
        }).NoReadLog("settings");
    }

    internal static async Task<IResult> GetAsync(
        HttpContext http, AnamnysDbContext db, BillingOptions options, Guid providerId, DateTimeOffset now, CancellationToken ct)
    {
        var set = await Entitlements.ResolveAsync(db, options, providerId, now, ct);
        http.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new EntitlementsResponse(set.Keys.Order(StringComparer.Ordinal).ToList(), set.Status, set.PlanCode, set.TrialEndsAt));
    }
}

public sealed record EntitlementsResponse(IReadOnlyList<string> Keys, string Status, string? PlanCode, DateTimeOffset? TrialEndsAt);
