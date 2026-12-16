using Anamnys.Server.AccessLogs;
using Anamnys.Server.Billing;
using Anamnys.Server.Data;
using Anamnys.Server.Patients;

namespace Anamnys.Server.LiveSession;

public sealed record RelabelMarkRequest(string? Label);

// design/specs/2026-11-27-instrumented-room-design.md §3. PHI group (401 before anything), provider-scoped, 404 for another
// provider's note or mark, every answer Cache-Control: no-store. Handlers are thin; the status and body of each answer are
// built by the pure functions below.
public static class MarkEndpoints
{
    public static void MapMarkEndpoints(this RouteGroupBuilder phi)
    {
        var marks = phi.MapGroup("notes/{noteId:guid}/marks");

        marks.MapGet("", async (Guid noteId, HttpContext http, AnamnysDbContext db, CancellationToken ct) =>
        {
            NoStore(http);
            if (await PatientRecordEndpoints.ProviderIdAsync(http) is not { } providerId)
            {
                return Results.Unauthorized();
            }
            http.ReadOf(ReadSubject.Note, noteId);
            return Send(ListResponse(await SessionMarkService.ListAsync(db, providerId, noteId, ct)));
        }).LogsRead("marks").NoFeatureGate("read_existing");

        marks.MapPatch("{id:guid}", async (
            Guid noteId, Guid id, RelabelMarkRequest? body, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            NoStore(http);
            if (await PatientRecordEndpoints.ProviderIdAsync(http) is not { } providerId)
            {
                return Results.Unauthorized();
            }
            return Send(EditResponse(await SessionMarkService.RelabelAsync(db, providerId, noteId, id, body?.Label, clock.GetUtcNow(), ct)));
        }).RequiresFeature(FeatureKeys.OwnRoom);

        marks.MapDelete("{id:guid}", async (
            Guid noteId, Guid id, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            NoStore(http);
            if (await PatientRecordEndpoints.ProviderIdAsync(http) is not { } providerId)
            {
                return Results.Unauthorized();
            }
            return Send(EditResponse(await SessionMarkService.RemoveAsync(db, providerId, noteId, id, clock.GetUtcNow(), ct)));
        }).NoFeatureGate("delete");
    }

    internal static (int Status, object? Body) ListResponse(IReadOnlyList<SessionMarkView>? list) =>
        list is null
            ? (StatusCodes.Status404NotFound, null)
            : (StatusCodes.Status200OK, list.Select(m => new
            {
                id = m.Id,
                atMs = m.AtMs,
                label = m.Label,
                excerpt = m.Excerpt is { } e ? new { id = e.Id, quote = e.Quote } : null,
            }).ToList());

    internal static (int Status, object? Body) EditResponse(MarkEditOutcome outcome) => outcome switch
    {
        MarkEditOutcome.Ok => (StatusCodes.Status204NoContent, null),
        MarkEditOutcome.NoteSigned => (StatusCodes.Status409Conflict, new { message = "A nota já foi assinada.", code = "note_signed" }),
        MarkEditOutcome.InvalidLabel => (StatusCodes.Status400BadRequest, new { message = "O rótulo pode ter até 80 caracteres.", code = "invalid_label" }),
        _ => (StatusCodes.Status404NotFound, null),
    };

    internal static IResult Send((int Status, object? Body) response) =>
        response.Body is null ? Results.StatusCode(response.Status) : Results.Json(response.Body, statusCode: response.Status);

    internal static void NoStore(HttpContext http) => http.Response.Headers.CacheControl = "no-store";
}
