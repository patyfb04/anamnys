using Anamnys.Server.AccessLogs;
using Anamnys.Server.Billing;
using Anamnys.Server.Data;
using Anamnys.Server.Patients;
using Microsoft.AspNetCore.Mvc;

namespace Anamnys.Server.Dashboard;

// design/specs/2026-12-16-provider-dashboard-design.md §1. PHI group, signed-in provider only (401 first), no-store. The read lists
// many patients, so the route declares "list" and the handler records one "record" read per patient in the answer.
public static class DashboardEndpoints
{
    public static void MapDashboardEndpoints(this RouteGroupBuilder phi) =>
        phi.MapGet("dashboard", async (
            HttpContext http, AnamnysDbContext db, BillingOptions billing, [FromServices] IAccessLogWriter log, TimeProvider clock,
            CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await GetAsync(http, db, billing, log, providerId, clock.GetUtcNow(), ct)
                : NoStore(http, Results.Unauthorized()))
            .NoReadLog("list");

    internal static async Task<IResult> GetAsync(
        HttpContext http, AnamnysDbContext db, BillingOptions billing, IAccessLogWriter log, Guid providerId, DateTimeOffset now,
        CancellationToken ct)
    {
        var view = await DashboardQueries.GetAsync(db, billing, providerId, now, ct);
        await BulkReadLog.WriteAsync(http, log, providerId, DashboardQueries.PatientsOf(view), "record", now, ct);
        return NoStore(http, Results.Ok(view));
    }

    private static IResult NoStore(HttpContext http, IResult result)
    {
        http.Response.Headers.CacheControl = "no-store";
        return result;
    }
}
