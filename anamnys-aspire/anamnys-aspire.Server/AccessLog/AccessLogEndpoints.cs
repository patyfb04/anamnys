using Anamnys.Server.Data;
using Anamnys.Server.Patients;

namespace Anamnys.Server.AccessLogs;

// design/specs/2026-12-06-phi-read-logging-design.md §6. PHI group, signed-in provider only: 401 first, 404 for a foreign or
// unknown patient or appointment, every answer no-store. Reading the log is not itself logged (.NoReadLog("access_log")).
// The handlers resolve the provider and delegate to the internal methods below, which the tests call directly.
public static class AccessLogEndpoints
{
    public static void MapAccessLogEndpoints(this RouteGroupBuilder phi)
    {
        phi.MapGet("patients/{patientId:guid}/access-log", async (
            Guid patientId, string? from, string? to, int? page, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await PatientLogAsync(http, db, providerId, patientId, from, to, page, clock.GetUtcNow(), ct)
                : Results.Unauthorized())
            .NoReadLog("access_log");

        phi.MapGet("appointments/{appointmentId:guid}/history", async (
            Guid appointmentId, HttpContext http, AnamnysDbContext db, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await AppointmentLogAsync(http, db, providerId, appointmentId, ct)
                : Results.Unauthorized())
            .NoReadLog("access_log");
    }

    // from/to: practice-calendar dates (yyyy-MM-dd), both inclusive; default the last 90 days up to today.
    internal static async Task<IResult> PatientLogAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid patientId, string? from, string? to, int? page, DateTimeOffset now,
        CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TryDate(to, out var toDate, PatientSearchQuery.PracticeToday(now))
            || !TryDate(from, out var fromDate, toDate.AddDays(-AccessLogQueries.DefaultPeriodDays))
            || fromDate > toDate)
        {
            return Results.BadRequest(new { message = "Período inválido: datas yyyy-MM-dd, início antes do fim.", code = "invalid_range" });
        }
        var (fromAt, toAt) = AccessLogQueries.Period(fromDate, toDate);
        return await AccessLogQueries.ForPatientAsync(db, providerId, patientId, fromAt, toAt, page ?? 1, ct) is { } result
            ? Results.Ok(result)
            : Results.NotFound();
    }

    internal static async Task<IResult> AppointmentLogAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid appointmentId, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        return await AccessLogQueries.ForAppointmentAsync(db, providerId, appointmentId, ct) is { } result
            ? Results.Ok(result)
            : Results.NotFound();
    }

    private static bool TryDate(string? raw, out DateOnly value, DateOnly fallback)
    {
        if (raw is null)
        {
            value = fallback;
            return true;
        }
        return DateOnly.TryParseExact(raw, "yyyy-MM-dd", out value);
    }
}
