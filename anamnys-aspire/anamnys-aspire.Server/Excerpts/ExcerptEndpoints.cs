using Anamnys.Server.AccessLogs;
using Anamnys.Server.Data;
using Anamnys.Server.Patients;

namespace Anamnys.Server.Excerpts;

public static class ExcerptEndpoints
{
    public static void MapExcerptEndpoints(this RouteGroupBuilder phi)
    {
        phi.MapGet("providers/me/excerpts/{id:guid}", async (Guid id, HttpContext http, AnamnysDbContext db, CancellationToken ct) =>
        {
            // The passage carries note or transcript text.
            NoStore(http);
            if (await PatientRecordEndpoints.ProviderIdAsync(http) is not { } providerId)
            {
                return Results.Unauthorized();
            }
            var passage = await ExcerptService.GetPassageAsync(db, providerId, id, ct);
            if (passage is not null)
            {
                http.ReadOf(passage.PatientId, id);
            }
            return passage is null ? Results.NotFound() : Results.Ok(PassageBody(passage));
        }).LogsRead("excerpt");
    }

    internal static void NoStore(HttpContext http) => http.Response.Headers.CacheControl = "no-store";

    internal static object PassageBody(ExcerptPassage passage)
    {
        if (passage.SourceType == "transcript")
        {
            return passage.Purged
                ? (object)new { sourceType = passage.SourceType, noteId = passage.NoteId, quote = passage.Quote, purged = true }
                : new
                {
                    sourceType = passage.SourceType,
                    noteId = passage.NoteId,
                    quote = passage.Quote,
                    start = passage.Start,
                    end = passage.End,
                    text = passage.SectionText,
                };
        }
        return passage.SourceType == "document"
            ? (object)new
            {
                id = passage.Id,
                sourceType = passage.SourceType,
                kind = passage.Kind,
                documentId = passage.DocumentId,
                documentKind = passage.DocumentKind,
                patientId = passage.PatientId,
                datedAt = passage.DatedAt,
                pageNumber = passage.PageNumber,
                pageText = passage.PageText,
                start = passage.Start,
                end = passage.End,
            }
            : new
            {
                id = passage.Id,
                sourceType = passage.SourceType,
                kind = passage.Kind,
                noteId = passage.NoteId,
                patientId = passage.PatientId,
                sessionStartsAt = passage.SessionStartsAt,
                datedAt = passage.DatedAt,
                sectionKey = passage.SectionKey,
                sectionTitle = passage.SectionTitle,
                sectionText = passage.SectionText,
                start = passage.Start,
                end = passage.End,
            };
    }
}
