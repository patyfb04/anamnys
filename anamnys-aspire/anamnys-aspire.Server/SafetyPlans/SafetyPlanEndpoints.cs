using Anamnys.Server.AccessLogs;
using Anamnys.Server.Data;
using Anamnys.Server.Patients;

namespace Anamnys.Server.SafetyPlans;

// design/specs/2026-12-12-safety-plan-design.md §4. PHI group, signed-in provider only: 401 first, 404 for another provider's
// (or a discarded) patient and for a version of another patient, every answer no-store. The three GET routes log the read
// (.LogsRead("safety_plan")); the mutations are not reads. The handlers resolve the provider and delegate to the internal
// methods below, which the tests call directly.
public static class SafetyPlanEndpoints
{
    public static void MapSafetyPlanEndpoints(this RouteGroupBuilder phi)
    {
        const string Plan = "patients/{patientId:guid}/safety-plan";

        phi.MapGet(Plan, async (Guid patientId, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await GetAsync(http, db, providerId, patientId, clock.GetUtcNow(), ct)
                : Unauthorized(http))
            .LogsRead("safety_plan");

        phi.MapGet(Plan + "/versions/{id:guid}", async (
            Guid patientId, Guid id, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await GetVersionAsync(http, db, providerId, patientId, id, clock.GetUtcNow(), ct)
                : Unauthorized(http))
            .LogsRead("safety_plan");

        phi.MapGet(Plan + "/versions/{id:guid}/pdf", async (Guid patientId, Guid id, HttpContext http, AnamnysDbContext db, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await PdfAsync(http, db, providerId, patientId, id, ct)
                : Unauthorized(http))
            .LogsRead("safety_plan");

        phi.MapPost(Plan + "/draft", async (Guid patientId, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await CreateDraftAsync(http, db, providerId, patientId, clock.GetUtcNow(), ct)
                : Unauthorized(http));

        phi.MapPut(Plan + "/draft", async (
            Guid patientId, SaveSafetyPlanRequest request, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await UpdateDraftAsync(http, db, providerId, patientId, request, clock.GetUtcNow(), ct)
                : Unauthorized(http));

        phi.MapDelete(Plan + "/draft", async (Guid patientId, HttpContext http, AnamnysDbContext db, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await DiscardDraftAsync(http, db, providerId, patientId, ct)
                : Unauthorized(http));

        phi.MapPost(Plan + "/draft/sign", async (Guid patientId, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await SignAsync(http, db, providerId, patientId, clock.GetUtcNow(), ct)
                : Unauthorized(http));
    }

    internal static async Task<IResult> GetAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid patientId, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        return await SafetyPlanService.GetAsync(db, providerId, patientId, now, ct) is { } overview
            ? Results.Ok(overview)
            : Results.NotFound();
    }

    internal static async Task<IResult> GetVersionAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid patientId, Guid id, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        if (await SafetyPlanService.GetVersionAsync(db, providerId, patientId, id, now, ct) is not { } view)
        {
            return Results.NotFound();
        }
        http.ReadOf(patientId, id);
        return Results.Ok(view);
    }

    internal static async Task<IResult> PdfAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid patientId, Guid id, CancellationToken ct)
    {
        NoStore(http);
        if (await SafetyPlanService.PdfAsync(db, providerId, patientId, id, ct) is not { } file)
        {
            return Results.NotFound();
        }
        http.ReadOf(patientId, id);
        http.Response.Headers.ContentDisposition = $"attachment; filename=\"{file.FileName}\"";
        return Results.Bytes(file.Pdf, "application/pdf");
    }

    internal static async Task<IResult> CreateDraftAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid patientId, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        var result = await SafetyPlanService.CreateDraftAsync(db, providerId, patientId, now, ct);
        return result.Outcome == SafetyPlanOutcome.Ok
            ? Results.Json(result.Plan, statusCode: StatusCodes.Status201Created)
            : Problem(result);
    }

    internal static async Task<IResult> UpdateDraftAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid patientId, SaveSafetyPlanRequest request, DateTimeOffset now,
        CancellationToken ct)
    {
        NoStore(http);
        var result = await SafetyPlanService.UpdateDraftAsync(db, providerId, patientId, request, now, ct);
        return result.Outcome == SafetyPlanOutcome.Ok ? Results.Ok(result.Plan) : Problem(result);
    }

    internal static async Task<IResult> DiscardDraftAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid patientId, CancellationToken ct)
    {
        NoStore(http);
        var result = await SafetyPlanService.DiscardDraftAsync(db, providerId, patientId, ct);
        return result.Outcome == SafetyPlanOutcome.Ok ? Results.NoContent() : Problem(result);
    }

    internal static async Task<IResult> SignAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid patientId, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        var result = await SafetyPlanService.SignAsync(db, providerId, patientId, now, ct);
        return result.Outcome == SafetyPlanOutcome.Ok ? Results.Ok(result.Plan) : Problem(result);
    }

    private static IResult Problem(SafetyPlanResult result) => result.Outcome switch
    {
        SafetyPlanOutcome.Archived => Results.Conflict(new { message = "Desarquive o paciente para alterar o plano de segurança.", code = "archived" }),
        SafetyPlanOutcome.DraftExists => Results.Conflict(new { message = "Já existe um rascunho do plano de segurança.", code = "draft_exists" }),
        SafetyPlanOutcome.NoDraft => Results.Conflict(new { message = "Não há rascunho do plano de segurança.", code = "no_draft" }),
        SafetyPlanOutcome.Invalid => Results.ValidationProblem(
            result.Errors!.ToDictionary(e => e.Key, e => e.Value), statusCode: StatusCodes.Status422UnprocessableEntity),
        _ => Results.NotFound(),
    };

    private static IResult Unauthorized(HttpContext http)
    {
        NoStore(http);
        return Results.Unauthorized();
    }

    private static void NoStore(HttpContext http) => http.Response.Headers.CacheControl = "no-store";
}
