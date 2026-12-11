using Anamnys.Server.AccessLogs;
using Anamnys.Server.Data;
using Anamnys.Server.Patients;

namespace Anamnys.Server.Retention;

// The provider's transcript retention setting (design/specs/2026-11-19-transcript-source-design.md §3). 401 first (the
// PUT body is read only after the session check); the provider comes from the session only; every answer
// Cache-Control: no-store.
public static class TranscriptRetentionEndpoints
{
    public static void MapTranscriptRetentionEndpoints(this RouteGroupBuilder phi)
    {
        var group = phi.MapGroup("providers/me");

        group.MapGet("transcript-retention", async (HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            if (await PatientRecordEndpoints.ProviderIdAsync(http) is not { } providerId)
            {
                return Results.Unauthorized();
            }
            NoStore(http);
            return await TranscriptRetention.GetAsync(db, providerId, clock.GetUtcNow(), ct) is { } dto ? Results.Ok(dto) : Results.NotFound();
        }).NoReadLog("settings");

        group.MapPut("transcript-retention", async (HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            if (await PatientRecordEndpoints.ProviderIdAsync(http) is not { } providerId)
            {
                return Results.Unauthorized();
            }
            NoStore(http);
            // A missing days (or a body that is not JSON) is an error, never "igual ao prontuário".
            if (await TranscriptRetentionRequest.ReadAsync(http.Request.Body, ct) is not { } request)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["days"] = [TranscriptRetentionRequest.Message] });
            }
            var errors = request.Validate();
            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }
            var now = clock.GetUtcNow();
            await TranscriptRetention.SaveAsync(db, providerId, request.Days, now, ct);
            return await TranscriptRetention.GetAsync(db, providerId, now, ct) is { } dto ? Results.Ok(dto) : Results.NotFound();
        });
    }

    private static void NoStore(HttpContext http) => http.Response.Headers.CacheControl = "no-store";
}
