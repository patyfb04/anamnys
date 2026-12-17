using Microsoft.Extensions.Logging.Abstractions;

namespace Anamnys.Server.AccessLogs;

// For list-style reads (finance, dashboard): the route declares "list" and the handler records one read per patient listed, like the
// single-patient reads (design/specs/2026-12-15-session-finance-design.md §3; ReadLogFilter handles one patient per request).
// A failure to write is logged (resource and exception type only) and never changes the answer.
internal static class BulkReadLog
{
    public static async Task WriteAsync(
        HttpContext http, IAccessLogWriter log, Guid providerId, IReadOnlyCollection<Guid> patientIds, string resource, DateTimeOffset now,
        CancellationToken ct)
    {
        foreach (var patientId in patientIds)
        {
            try
            {
                await log.WriteAsync(new AccessRead(providerId, patientId, resource, null, now), ct);
            }
            catch (Exception e)
            {
                (http.RequestServices.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance).CreateLogger(ReadLogFilter.LoggerName)
                    .LogError(ReadLogFilter.WriteFailed, "Access log write failed: {Resource} {ExceptionType}", resource, e.GetType().Name);
            }
        }
    }
}
