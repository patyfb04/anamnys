using Anamnys.Server.Patients;

namespace Anamnys.Server.AccessLogs;

// design/specs/2026-12-06-phi-read-logging-design.md §4. Runs on every /api/phi endpoint and acts only on those marked
// .LogsRead(kind): after the handler, for a 2xx result and a signed-in provider, it records the read through IAccessLogWriter.
// The patient is the handler's http.ReadOf(...) (stated, or resolved from the subject row after the 2xx) or the route value
// "patientId". A failure to write is logged (kind and exception type only) and never changes the response. A LogsRead route
// that succeeds without a known patient is a programming error: it is logged as a warning with the route pattern.
public static class ReadLogFilter
{
    public const string PatientRouteValue = "patientId";
    public const string LoggerName = "Anamnys.Server.AccessLogs.ReadLog";
    public static readonly EventId WriteFailed = new(4701, "AccessLogWriteFailed");
    public static readonly EventId PatientUnknown = new(4702, "AccessLogPatientUnknown");

    private static readonly object TargetKey = new();

    public static RouteGroupBuilder AddReadLog(this RouteGroupBuilder group)
    {
        group.AddEndpointFilter(InvokeAsync);
        return group;
    }

    // Called by a handler whose route is keyed by another id (note, document, intake...), with the patient of the row it
    // already loaded and the id of the item read.
    public static void ReadOf(this HttpContext http, Guid patientId, Guid? resourceId = null) =>
        http.Items[TargetKey] = new ReadTarget(patientId, resourceId);

    // Called by a handler whose query loads the row inside a shared service: the patient of that row is resolved by
    // ReadLogTargets after a 2xx only. resourceId defaults to the subject's id.
    public static void ReadOf(this HttpContext http, ReadSubject subject, Guid subjectId, Guid? resourceId = null) =>
        http.Items[TargetKey] = new DeferredTarget(subject, subjectId, resourceId ?? subjectId);

    internal static async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var result = await next(context);
        if (http.GetEndpoint()?.Metadata.GetMetadata<LogsReadMetadata>() is not { } logsRead)
        {
            return result;
        }
        try
        {
            if (!IsSuccess(result, http) || await PatientRecordEndpoints.ProviderIdAsync(http) is not { } providerId)
            {
                return result;
            }
            if (await TargetOfAsync(http, providerId) is not { } target)
            {
                Logger(http).LogWarning(PatientUnknown, "Access log: no patient known for {Route}", RouteOf(http));
                return result;
            }
            var clock = http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
            var writer = http.RequestServices.GetRequiredService<IAccessLogWriter>();
            await writer.WriteAsync(
                new AccessRead(providerId, target.PatientId, logsRead.Resource, target.ResourceId, clock.GetUtcNow()), http.RequestAborted);
        }
        catch (Exception e)
        {
            Logger(http).LogError(WriteFailed, "Access log write failed: {Resource} {ExceptionType}", logsRead.Resource, e.GetType().Name);
        }
        return result;
    }

    internal static bool IsSuccess(object? result, HttpContext http)
    {
        var status = result is IStatusCodeHttpResult { StatusCode: { } code } ? code : http.Response.StatusCode;
        return status is >= 200 and < 300;
    }

    private static async Task<ReadTarget?> TargetOfAsync(HttpContext http, Guid providerId)
    {
        if (http.Items.TryGetValue(TargetKey, out var stated))
        {
            switch (stated)
            {
                case ReadTarget target:
                    return target;
                case DeferredTarget deferred:
                    var db = http.RequestServices.GetRequiredService<Data.AnamnysDbContext>();
                    return await ReadLogTargets.PatientOfAsync(db, providerId, deferred.Subject, deferred.SubjectId, http.RequestAborted) is { } resolved
                        ? new ReadTarget(resolved, deferred.ResourceId)
                        : null;
            }
        }
        return http.Request.RouteValues.TryGetValue(PatientRouteValue, out var raw) && Guid.TryParse(raw?.ToString(), out var patientId)
            ? new ReadTarget(patientId, null)
            : null;
    }

    private static string RouteOf(HttpContext http) =>
        (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? http.GetEndpoint()?.DisplayName ?? "unknown";

    private static ILogger Logger(HttpContext http) =>
        (http.RequestServices.GetService<ILoggerFactory>() ?? Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance)
            .CreateLogger(LoggerName);

    private sealed record ReadTarget(Guid PatientId, Guid? ResourceId);

    private sealed record DeferredTarget(ReadSubject Subject, Guid SubjectId, Guid ResourceId);
}
