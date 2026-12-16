using Anamnys.Server.AccessLogs;
using Anamnys.Server.Billing;
using Anamnys.Server.Data;
using Anamnys.Server.Patients;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using static Anamnys.Server.Tiss.TissResults;

namespace Anamnys.Server.Tiss;

// The TUSS catalog (design/specs/2026-11-28-tiss-guides-design.md §3 "Catalog"): active codes only, optionally of one
// profession. Not provider data, but behind the provider session like the rest of the billing API.
public static class CatalogEndpoints
{
    public static void MapCatalogEndpoints(this RouteGroupBuilder phi) =>
        phi.MapGet("tuss-procedures", async (string? profession, HttpContext http, AnamnysDbContext db, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is not null
                ? await ListAsync(http, db, profession, ct)
                : Results.Unauthorized())
            .NoReadLog("catalog").NoFeatureGate("read_existing");

    internal static async Task<IResult> ListAsync(HttpContext http, AnamnysDbContext db, string? profession, CancellationToken ct)
    {
        NoStore(http);
        if (profession is not null && !GuideRules.IsProfession(profession))
        {
            return BadRequest("invalid_profession", "Profissão inválida: use psychology ou physiotherapy.");
        }
        var rows = await db.TussProcedures.AsNoTracking()
            .Where(p => p.Active && (profession == null || p.Profession == profession))
            .OrderBy(p => p.Code)
            .Select(p => new ProcedureView(p.Code, p.Description, p.Profession, p.MinDurationMinutes, p.CheckedAgainst))
            .ToListAsync(ct);
        return Results.Ok(rows);
    }
}
