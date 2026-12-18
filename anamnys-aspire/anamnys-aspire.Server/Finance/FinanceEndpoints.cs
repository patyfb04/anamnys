using Anamnys.Server.AccessLogs;
using Anamnys.Server.Availability;
using Anamnys.Server.Data;
using Anamnys.Server.Email;
using Anamnys.Server.Patients;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Server.Finance;

// design/specs/2026-12-15-session-finance-design.md §3. PHI group, signed-in provider only (401 first), every answer no-store.
// Finance is not a gated module: no feature key. The default price is a setting (.NoReadLog("settings")); the appointment
// finance answers are mutations. The handlers resolve the provider and delegate to the internal methods below, which the tests call.
public static class FinanceEndpoints
{
    public static void MapFinanceEndpoints(this RouteGroupBuilder phi)
    {
        phi.MapGet("settings/session-price", async (HttpContext http, AnamnysDbContext db, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await GetPriceAsync(http, db, providerId, ct)
                : NoStore(http, Results.Unauthorized()))
            .NoReadLog("settings");

        phi.MapPut("settings/session-price", async (SessionPriceRequest request, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await PutPriceAsync(http, db, providerId, request, clock.GetUtcNow(), ct)
                : NoStore(http, Results.Unauthorized()));

        phi.MapPost("appointments/{appointmentId:guid}/charge-no-show", async (
            Guid appointmentId, ChargeNoShowRequest request, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await ChargeNoShowAsync(http, db, providerId, appointmentId, request, clock.GetUtcNow(), ct)
                : NoStore(http, Results.Unauthorized()));

        phi.MapPut("appointments/{appointmentId:guid}/finance", async (
            Guid appointmentId, FinanceUpdate request, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await UpdateAsync(http, db, providerId, appointmentId, request, clock.GetUtcNow(), ct)
                : NoStore(http, Results.Unauthorized()));

        phi.MapPost("finance/mark-paid", async (MarkPaidRequest request, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await MarkPaidAsync(http, db, providerId, request, clock.GetUtcNow(), ct)
                : NoStore(http, Results.Unauthorized()));

        phi.MapPut("appointments/{appointmentId:guid}/receipt", async (
            Guid appointmentId, ReceiptRequest request, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await SetReceiptAsync(http, db, providerId, appointmentId, request, clock.GetUtcNow(), ct)
                : NoStore(http, Results.Unauthorized()));

        phi.MapPost("finance/receipts/mark", async (MarkReceiptsRequest request, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await MarkReceiptsAsync(http, db, providerId, request, clock.GetUtcNow(), ct)
                : NoStore(http, Results.Unauthorized()));

        // The reads list many patients at once, so the route declares "list" and the handler records one read per patient listed
        // (design/specs/2026-12-15-session-finance-design.md §3; ReadLogFilter handles one patient per request).
        phi.MapGet("finance", async (
            string? month, Guid? patientId, HttpContext http, AnamnysDbContext db, [FromServices] IAccessLogWriter log, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await GetMonthAsync(http, db, log, providerId, month, patientId, clock.GetUtcNow(), ct)
                : NoStore(http, Results.Unauthorized()))
            .NoReadLog("list");

        phi.MapGet("finance/settled", async (
            string? month, string? status, Guid? patientId, HttpContext http, AnamnysDbContext db, [FromServices] IAccessLogWriter log, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await GetSettledAsync(http, db, log, providerId, month, status, patientId, clock.GetUtcNow(), ct)
                : NoStore(http, Results.Unauthorized()))
            .NoReadLog("list");

        // F-69 (design/specs/2026-12-17-session-receipts-design.md §3). Each read lists or names one or more patients, so the routes
        // declare "list" and the handler records one "record" read per patient through BulkReadLog.
        phi.MapGet("finance/receipts", async (
            Guid? patientId, HttpContext http, AnamnysDbContext db, [FromServices] IAccessLogWriter log, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await GetReceiptsAsync(http, db, log, providerId, patientId, clock.GetUtcNow(), ct)
                : NoStore(http, Results.Unauthorized()))
            .NoReadLog("list");

        phi.MapGet("patients/{patientId:guid}/finance/paid", async (
            Guid patientId, int? months, HttpContext http, AnamnysDbContext db, [FromServices] IAccessLogWriter log, TimeProvider clock,
            CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await GetPaidAsync(http, db, log, providerId, patientId, months, clock.GetUtcNow(), ct)
                : NoStore(http, Results.Unauthorized()))
            .NoReadLog("list");

        phi.MapPost("finance/comprovante", async (
            ComprovanteRequest request, HttpContext http, AnamnysDbContext db, [FromServices] IAccessLogWriter log, TimeProvider clock,
            CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await ComprovanteAsync(http, db, log, providerId, request, clock.GetUtcNow(), ct)
                : NoStore(http, Results.Unauthorized()))
            .NoReadLog("list");

        phi.MapPost("finance/comprovante/email", async (
            ComprovanteRequest request, HttpContext http, AnamnysDbContext db, [FromServices] IAccessLogWriter log, TimeProvider clock,
            CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await ComprovanteEmailAsync(http, db, http.RequestServices.GetService<IEmailSender>(), log, providerId, request, clock.GetUtcNow(), ct)
                : NoStore(http, Results.Unauthorized()))
            .NoReadLog("list");

        phi.MapGet("finance/export", async (
            string? month, HttpContext http, AnamnysDbContext db, [FromServices] IAccessLogWriter log, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await ExportAsync(http, db, log, providerId, month, clock.GetUtcNow(), ct)
                : NoStore(http, Results.Unauthorized()))
            .NoReadLog("list");
    }

    internal static async Task<IResult> GetPriceAsync(HttpContext http, AnamnysDbContext db, Guid providerId, CancellationToken ct)
    {
        var price = await db.Providers.AsNoTracking().Where(p => p.Id == providerId)
            .Select(p => new SessionPriceResponse(p.DefaultSessionPriceCents)).SingleOrDefaultAsync(ct);
        return NoStore(http, price is null ? Results.NotFound() : Results.Ok(price));
    }

    internal static async Task<IResult> PutPriceAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, SessionPriceRequest request, DateTimeOffset now, CancellationToken ct)
    {
        var errors = request.Validate();
        if (errors.Count > 0)
        {
            return NoStore(http, Results.ValidationProblem(errors));
        }
        var provider = await db.Providers.SingleOrDefaultAsync(p => p.Id == providerId, ct);
        if (provider is null)
        {
            return NoStore(http, Results.NotFound());
        }
        provider.DefaultSessionPriceCents = request.PriceCents;
        provider.UpdatedAt = now.ToUniversalTime();
        await db.SaveChangesAsync(ct);
        return NoStore(http, Results.Ok(new SessionPriceResponse(provider.DefaultSessionPriceCents)));
    }

    internal static async Task<IResult> ChargeNoShowAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid appointmentId, ChargeNoShowRequest request, DateTimeOffset now,
        CancellationToken ct)
    {
        var errors = request.Validate();
        return errors.Count > 0
            ? NoStore(http, Results.ValidationProblem(errors))
            : NoStore(http, ToResult(await FinanceService.ChargeNoShowAsync(db, providerId, appointmentId, request.Charge!.Value, now, ct)));
    }

    internal static async Task<IResult> UpdateAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid appointmentId, FinanceUpdate request, DateTimeOffset now,
        CancellationToken ct) =>
        NoStore(http, ToResult(await FinanceService.UpdateAsync(db, providerId, appointmentId, request, now, ct)));

    internal static async Task<IResult> MarkPaidAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, MarkPaidRequest request, DateTimeOffset now, CancellationToken ct)
    {
        var errors = request.Validate(AvailabilityTime.LocalDate(now, AvailabilityTime.Provider));
        if (errors.Count > 0)
        {
            return NoStore(http, Results.ValidationProblem(errors));
        }
        var result = await FinanceService.MarkPaidAsync(db, providerId, request.AppointmentIds!, request.PaidOn!.Value, request.PaymentMethod!, now, ct);
        return NoStore(http, result.BadIds.Count > 0
            ? Results.ValidationProblem(new Dictionary<string, string[]> { ["appointmentIds"] = [.. result.BadIds.Select(id => id.ToString())] })
            : Results.Ok(new MarkPaidResponse(result.Updated)));
    }

    internal static async Task<IResult> SetReceiptAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid appointmentId, ReceiptRequest request, DateTimeOffset now,
        CancellationToken ct) =>
        NoStore(http, ToResult(await FinanceService.SetReceiptAsync(db, providerId, appointmentId, request.IssuedOn, now, ct)));

    internal static async Task<IResult> MarkReceiptsAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, MarkReceiptsRequest request, DateTimeOffset now, CancellationToken ct)
    {
        var errors = request.Validate(AvailabilityTime.LocalDate(now, AvailabilityTime.Provider));
        if (errors.Count > 0)
        {
            return NoStore(http, Results.ValidationProblem(errors));
        }
        var result = await FinanceService.MarkReceiptsAsync(db, providerId, request.AppointmentIds!, request.IssuedOn!.Value, now, ct);
        return NoStore(http, result.BadIds.Count > 0
            ? Results.ValidationProblem(new Dictionary<string, string[]> { ["appointmentIds"] = [.. result.BadIds.Select(id => id.ToString())] })
            : Results.Ok(new MarkReceiptsResponse(result.Updated)));
    }

    internal static async Task<IResult> GetMonthAsync(
        HttpContext http, AnamnysDbContext db, IAccessLogWriter log, Guid providerId, string? month, Guid? patientId, DateTimeOffset now,
        CancellationToken ct)
    {
        if (FinanceQueries.ParseMonth(month) is not { } monthStart)
        {
            return NoStore(http, InvalidMonth());
        }
        var view = await FinanceQueries.GetAsync(db, providerId, monthStart, patientId, ct);
        // A filtered read always counts as a read of that patient, even when nothing is listed.
        await BulkReadLog.WriteAsync(http, log, providerId, patientId is { } one ? [one] : FinanceQueries.PatientsOf(view), "record", now, ct);
        return NoStore(http, Results.Ok(view));
    }

    internal static async Task<IResult> GetSettledAsync(
        HttpContext http, AnamnysDbContext db, IAccessLogWriter log, Guid providerId, string? month, string? status, Guid? patientId,
        DateTimeOffset now, CancellationToken ct)
    {
        if (FinanceQueries.ParseMonth(month) is not { } monthStart)
        {
            return NoStore(http, InvalidMonth());
        }
        if (status is not (SessionFinance.Paid or SessionFinance.Exempt))
        {
            return NoStore(http, Results.ValidationProblem(new Dictionary<string, string[]> { ["status"] = ["Informe paid ou exempt."] }));
        }
        var view = await FinanceQueries.SettledAsync(db, providerId, monthStart, status, patientId, ct);
        await BulkReadLog.WriteAsync(http, log, providerId, patientId is { } one ? [one] : [.. view.Sessions.Select(s => s.PatientId).Distinct()], "record", now, ct);
        return NoStore(http, Results.Ok(view));
    }

    internal static async Task<IResult> ExportAsync(
        HttpContext http, AnamnysDbContext db, IAccessLogWriter log, Guid providerId, string? month, DateTimeOffset now, CancellationToken ct)
    {
        if (FinanceQueries.ParseMonth(month) is not { } monthStart)
        {
            return NoStore(http, InvalidMonth());
        }
        var export = await FinanceQueries.ExportAsync(db, providerId, monthStart, ct);
        await BulkReadLog.WriteAsync(http, log, providerId, export.PatientIds, "export", now, ct);
        return NoStore(http, Results.File(FinanceCsv.Build(export.Rows), FinanceCsv.ContentType, $"financeiro-{FinanceQueries.FormatMonth(monthStart)}.csv"));
    }

    internal static async Task<IResult> GetReceiptsAsync(
        HttpContext http, AnamnysDbContext db, IAccessLogWriter log, Guid providerId, Guid? patientId, DateTimeOffset now, CancellationToken ct)
    {
        var view = await FinanceQueries.ReceiptsAsync(db, providerId, patientId, ct);
        await BulkReadLog.WriteAsync(http, log, providerId, patientId is { } one ? [one] : [.. view.Sessions.Select(s => s.PatientId).Distinct()], "record", now, ct);
        return NoStore(http, Results.Ok(view));
    }

    internal static async Task<IResult> GetPaidAsync(
        HttpContext http, AnamnysDbContext db, IAccessLogWriter log, Guid providerId, Guid patientId, int? months, DateTimeOffset now,
        CancellationToken ct)
    {
        if (months is < 1 or > 36)
        {
            return NoStore(http, Results.ValidationProblem(new Dictionary<string, string[]> { ["months"] = ["Informe de 1 a 36 meses."] }));
        }
        if (await FinanceQueries.PaidAsync(db, providerId, patientId, months ?? 12, now, ct) is not { } view)
        {
            return NoStore(http, Results.NotFound());
        }
        await BulkReadLog.WriteAsync(http, log, providerId, [patientId], "record", now, ct);
        return NoStore(http, Results.Ok(view));
    }

    internal static async Task<IResult> ComprovanteAsync(
        HttpContext http, AnamnysDbContext db, IAccessLogWriter log, Guid providerId, ComprovanteRequest request, DateTimeOffset now,
        CancellationToken ct)
    {
        var errors = request.Validate();
        if (errors.Count > 0)
        {
            return NoStore(http, Results.ValidationProblem(errors));
        }
        var result = await ComprovanteService.BuildAsync(db, providerId, request.AppointmentIds!, now, ct);
        if (result.Outcome != ComprovanteOutcome.Ok)
        {
            return NoStore(http, Results.ValidationProblem(result.Errors!.ToDictionary(e => e.Key, e => e.Value)));
        }
        await BulkReadLog.WriteAsync(http, log, providerId, [result.PatientId!.Value], "record", now, ct);
        return NoStore(http, Results.File(result.Pdf!, ComprovantePdf.ContentType, result.FileName));
    }

    internal static async Task<IResult> ComprovanteEmailAsync(
        HttpContext http, AnamnysDbContext db, IEmailSender? sender, IAccessLogWriter log, Guid providerId, ComprovanteRequest request,
        DateTimeOffset now, CancellationToken ct)
    {
        var errors = request.Validate();
        if (errors.Count > 0)
        {
            return NoStore(http, Results.ValidationProblem(errors));
        }
        var result = await ComprovanteService.EmailAsync(db, sender, providerId, request.AppointmentIds!, now, ct);
        switch (result.Outcome)
        {
            case ComprovanteOutcome.Invalid:
                return NoStore(http, Results.ValidationProblem(result.Errors!.ToDictionary(e => e.Key, e => e.Value)));
            case ComprovanteOutcome.Archived:
                return NoStore(http, Results.Conflict(new { message = "Paciente arquivado: o prontuário é somente leitura.", code = "archived" }));
            case ComprovanteOutcome.NoEmail:
                return NoStore(http, Results.BadRequest(new { code = "no_email", message = "Cadastre o e-mail do paciente." }));
            case ComprovanteOutcome.EmailFailed:
                return NoStore(http, Results.Json(new { code = "email_failed", message = "Não foi possível enviar o e-mail." }, statusCode: StatusCodes.Status502BadGateway));
            default:
                await BulkReadLog.WriteAsync(http, log, providerId, [result.PatientId!.Value], "record", now, ct);
                return NoStore(http, Results.NoContent());
        }
    }

    private static IResult InvalidMonth() =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["month"] = ["Informe o mês no formato AAAA-MM."] });

    internal static IResult ToResult(FinanceResult result) => result.Outcome switch
    {
        FinanceOutcome.Ok => Results.Ok(result.Finance),
        FinanceOutcome.NotBillable => Results.Conflict(new { code = "not_billable", message = "Esta consulta não é uma sessão cobrável." }),
        FinanceOutcome.Archived => Results.Conflict(new { message = "Paciente arquivado: o prontuário é somente leitura.", code = "archived" }),
        FinanceOutcome.Invalid => Results.ValidationProblem(result.Errors!.ToDictionary(e => e.Key, e => e.Value)),
        _ => Results.NotFound(),
    };

    private static IResult NoStore(HttpContext http, IResult result)
    {
        http.Response.Headers.CacheControl = "no-store";
        return result;
    }
}
