using Anamnys.Server.AccessLogs;
using Anamnys.Server.Billing;
using Anamnys.Server.Data;
using Anamnys.Server.Patients;
using Anamnys.Server.SpeechMarkers;

namespace Anamnys.Server.Analysis;

public static class CaseAnalysisEndpoints
{
    public static void MapCaseAnalysisEndpoints(this RouteGroupBuilder phi)
    {
        var group = phi.MapGroup("providers/me");

        group.MapGet("patients/{patientId:guid}/analysis", async (
            Guid patientId, DateOnly? from, DateOnly? to, HttpContext http, AnamnysDbContext db, CancellationToken ct) =>
        {
            if (await PatientRecordEndpoints.ProviderIdAsync(http) is not { } providerId)
            {
                return Results.Unauthorized();
            }
            if (from > to)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["from"] = ["O início do período deve ser anterior ao fim."] });
            }
            if (await CaseAnalysisQuery.ExecuteAsync(db, providerId, patientId, from, to, ct) is not { } analysis)
            {
                return Results.NotFound();
            }
            return Results.Ok(analysis with { SpeechMarkers = await SpeechMarkerQueries.CaseSectionAsync(db, providerId, patientId, ct) });
        }).LogsRead("analysis").RequiresFeature(FeatureKeys.Longitudinal);

        group.MapGet("settings/analysis", async (HttpContext http, AnamnysDbContext db, CancellationToken ct) =>
        {
            if (await PatientRecordEndpoints.ProviderIdAsync(http) is not { } providerId)
            {
                return Results.Unauthorized();
            }
            return Results.Ok(await AnalysisSettings.GetAsync(db, providerId, ct));
        }).NoReadLog("settings").NoFeatureGate("read_existing");

        group.MapPut("settings/analysis", async (AnalysisSettingsRequest request, HttpContext http, AnamnysDbContext db, CancellationToken ct) =>
        {
            if (await PatientRecordEndpoints.ProviderIdAsync(http) is not { } providerId)
            {
                return Results.Unauthorized();
            }
            var errors = request.Validate();
            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }
            await AnalysisSettings.SaveAsync(db, providerId, request, ct);
            return Results.NoContent();
        }).RequiresFeature(FeatureKeys.Longitudinal);
    }
}
