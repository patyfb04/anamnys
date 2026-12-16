using Anamnys.Server.AccessLogs;
using Anamnys.Server.Billing;
using Anamnys.Server.Data;
using Anamnys.Server.Patients;

namespace Anamnys.Server.SpeechMarkers;

// design/specs/2026-12-04-speech-markers-design.md §6. PHI group (401 before anything), provider-scoped, 404 for another
// provider's note or patient, every answer Cache-Control: no-store. Handlers are thin; status and body come from the pure
// functions below.
public static class SpeechMarkerEndpoints
{
    public static void MapSpeechMarkerEndpoints(this RouteGroupBuilder phi)
    {
        phi.MapGet("notes/{noteId:guid}/speech-markers", async (Guid noteId, HttpContext http, AnamnysDbContext db, CancellationToken ct) =>
        {
            NoStore(http);
            if (await PatientRecordEndpoints.ProviderIdAsync(http) is not { } providerId)
            {
                return Results.Unauthorized();
            }
            http.ReadOf(ReadSubject.Note, noteId);
            return Send(NoteResponse(await SpeechMarkerQueries.ForNoteAsync(db, providerId, noteId, ct)));
        }).LogsRead("speech_markers").RequiresFeature(FeatureKeys.Longitudinal);

        phi.MapGet("patients/{patientId:guid}/speech-markers", async (
            Guid patientId, string? kind, HttpContext http, AnamnysDbContext db, CancellationToken ct) =>
        {
            NoStore(http);
            if (await PatientRecordEndpoints.ProviderIdAsync(http) is not { } providerId)
            {
                return Results.Unauthorized();
            }
            if (!SpeechMarkerKinds.IsKnown(kind))
            {
                return Send(InvalidKind);
            }
            return Send(SeriesResponse(await SpeechMarkerQueries.ForPatientAsync(db, providerId, patientId, kind!, ct)));
        }).LogsRead("speech_markers").RequiresFeature(FeatureKeys.Longitudinal);

        phi.MapGet("settings/speech", async (HttpContext http, AnamnysDbContext db, CancellationToken ct) =>
        {
            NoStore(http);
            if (await PatientRecordEndpoints.ProviderIdAsync(http) is not { } providerId)
            {
                return Results.Unauthorized();
            }
            return Send(SettingsResponse(await SpeechMarkerService.PauseSecondsAsync(db, providerId, ct)));
        }).NoReadLog("settings").NoFeatureGate("read_existing");

        phi.MapPut("settings/speech", async (HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            NoStore(http);
            if (await PatientRecordEndpoints.ProviderIdAsync(http) is not { } providerId)
            {
                return Results.Unauthorized();
            }
            // The body is read only after the session check (401 first); a body that is not JSON is invalid too.
            SpeechSettingsRequest? request;
            try
            {
                request = await http.Request.ReadFromJsonAsync<SpeechSettingsRequest>(ct);
            }
            catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException)
            {
                request = null;
            }
            if (!SpeechMarkerService.IsValidPause(request?.PauseSeconds))
            {
                return Send(InvalidPause);
            }
            await SpeechMarkerService.SavePauseSecondsAsync(db, providerId, request!.PauseSeconds!.Value, clock.GetUtcNow(), ct);
            return Send(SettingsResponse(await SpeechMarkerService.PauseSecondsAsync(db, providerId, ct)));
        }).RequiresFeature(FeatureKeys.Longitudinal);
    }

    internal static readonly (int Status, object? Body) InvalidKind =
        (StatusCodes.Status400BadRequest, new { message = "Escolha uma das medidas.", code = "invalid_kind" });

    internal static readonly (int Status, object? Body) InvalidPause =
        (StatusCodes.Status400BadRequest, new
        {
            message = $"Use de {SpeechMarkerService.MinPauseSeconds} a {SpeechMarkerService.MaxPauseSeconds} segundos.",
            code = "invalid_pause",
        });

    internal static (int Status, object? Body) NoteResponse(NoteSpeechMarkers? markers) =>
        markers is null
            ? (StatusCodes.Status404NotFound, null)
            : (StatusCodes.Status200OK, new
            {
                items = markers.Items.Select(i => new
                {
                    kind = i.Kind,
                    value = i.Value,
                    attribution = i.Attribution,
                    thresholdSeconds = i.ThresholdSeconds,
                    baseline = i.Baseline is { } b ? new { mean = b.Mean, count = b.Count } : null,
                }).ToList(),
                reason = markers.Reason,
            });

    internal static (int Status, object? Body) SeriesResponse(SpeechSeries? series) =>
        series is null
            ? (StatusCodes.Status404NotFound, null)
            : (StatusCodes.Status200OK, new
            {
                items = series.Items.Select(p => new
                {
                    noteId = p.NoteId,
                    measuredAt = p.MeasuredAt,
                    value = p.Value,
                    place = p.Place,
                    attribution = p.Attribution,
                }).ToList(),
            });

    internal static (int Status, object? Body) SettingsResponse(int? pauseSeconds) =>
        pauseSeconds is { } seconds
            ? (StatusCodes.Status200OK, new { pauseSeconds = seconds })
            : (StatusCodes.Status404NotFound, null);

    internal static IResult Send((int Status, object? Body) response) =>
        response.Body is null ? Results.StatusCode(response.Status) : Results.Json(response.Body, statusCode: response.Status);

    private static void NoStore(HttpContext http) => http.Response.Headers.CacheControl = "no-store";
}
