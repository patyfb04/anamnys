using Anamnys.Server.AccessLogs;
using Anamnys.Server.Billing;
using Anamnys.Server.Data;
using Anamnys.Server.Data.Entities;
using Anamnys.Server.Patients;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using static Anamnys.Server.Tiss.TissResults;

namespace Anamnys.Server.Tiss;

// A patient's health plans (design/specs/2026-11-28-tiss-guides-design.md §3 "Patient plans"). PHI group, provider-scoped
// (another provider's or a discarded patient is 404), no-store, audited patient_plan_changed with the plan id only (the card
// number is personal data and never leaves the response). At most one primary plan: marking one primary unmarks the other.
public static class PatientPlanEndpoints
{
    public const int MaxCardLength = 20;
    public const int MaxPlanNameLength = 100;

    public static void MapPatientPlanEndpoints(this RouteGroupBuilder phi)
    {
        var plans = phi.MapGroup("patients/{patientId:guid}/plans");

        plans.MapGet("", async (Guid patientId, HttpContext http, AnamnysDbContext db, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await ListAsync(http, db, providerId, patientId, ct)
                : Results.Unauthorized())
            .LogsRead("plans").NoFeatureGate("read_existing");

        plans.MapPost("", async (Guid patientId, PlanRequest? body, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await CreateAsync(http, db, providerId, patientId, body, clock.GetUtcNow(), ct)
                : Results.Unauthorized()).RequiresFeature(FeatureKeys.Tiss);

        plans.MapPut("{planId:guid}", async (
            Guid patientId, Guid planId, PlanRequest? body, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await UpdateAsync(http, db, providerId, patientId, planId, body, clock.GetUtcNow(), ct)
                : Results.Unauthorized()).RequiresFeature(FeatureKeys.Tiss);

        plans.MapDelete("{planId:guid}", async (
            Guid patientId, Guid planId, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await DeleteAsync(http, db, providerId, patientId, planId, clock.GetUtcNow(), ct)
                : Results.Unauthorized()).NoFeatureGate("delete");
    }

    internal static async Task<IResult> ListAsync(HttpContext http, AnamnysDbContext db, Guid providerId, Guid patientId, CancellationToken ct)
    {
        NoStore(http);
        if (!await PatientExistsAsync(db, providerId, patientId, ct))
        {
            return Results.NotFound();
        }
        return Results.Ok(await ViewsAsync(db, providerId, patientId, null, ct));
    }

    internal static async Task<IResult> CreateAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid patientId, PlanRequest? body, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        if (!await PatientExistsAsync(db, providerId, patientId, ct))
        {
            return Results.NotFound();
        }
        if (Validate(body) is { } invalid)
        {
            return invalid;
        }
        if (await CheckInsurerAsync(db, providerId, body!.InsurerId!.Value, ct) is { } refused)
        {
            return refused;
        }
        var plan = new PatientPlan { Id = Guid.NewGuid(), ProviderId = providerId, PatientId = patientId, CreatedAt = now };
        Apply(plan, body);
        if (await SaveAsync(db, providerId, patientId, plan, isNew: true, now, ct) is { } conflict)
        {
            return conflict;
        }
        return Results.Json((await ViewsAsync(db, providerId, patientId, plan.Id, ct)).Single(), statusCode: StatusCodes.Status201Created);
    }

    internal static async Task<IResult> UpdateAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid patientId, Guid planId, PlanRequest? body, DateTimeOffset now,
        CancellationToken ct)
    {
        NoStore(http);
        var plan = await db.PatientPlans.AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == planId && p.ProviderId == providerId && p.PatientId == patientId, ct);
        if (plan is null || !await PatientExistsAsync(db, providerId, patientId, ct))
        {
            return Results.NotFound();
        }
        if (Validate(body) is { } invalid)
        {
            return invalid;
        }
        if (body!.InsurerId != plan.InsurerId)
        {
            // A guide's insurer is its plan's insurer: a plan in use keeps its insurer.
            if (await db.TissGuides.AnyAsync(g => g.PatientPlanId == planId && g.ProviderId == providerId, ct)
                || await db.InsurerAuthorizations.AnyAsync(a => a.PatientPlanId == planId && a.ProviderId == providerId, ct))
            {
                return PlanInUse();
            }
            if (await CheckInsurerAsync(db, providerId, body.InsurerId!.Value, ct) is { } refused)
            {
                return refused;
            }
        }
        Apply(plan, body);
        if (await SaveAsync(db, providerId, patientId, plan, isNew: false, now, ct) is { } conflict)
        {
            return conflict;
        }
        return Results.Ok((await ViewsAsync(db, providerId, patientId, plan.Id, ct)).Single());
    }

    internal static async Task<IResult> DeleteAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid patientId, Guid planId, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        var plan = await db.PatientPlans
            .SingleOrDefaultAsync(p => p.Id == planId && p.ProviderId == providerId && p.PatientId == patientId, ct);
        if (plan is null)
        {
            return Results.NotFound();
        }
        if (await db.TissGuides.AnyAsync(g => g.PatientPlanId == planId && g.ProviderId == providerId, ct)
            || await db.InsurerAuthorizations.AnyAsync(a => a.PatientPlanId == planId && a.ProviderId == providerId, ct))
        {
            return PlanInUse();
        }
        db.PatientPlans.Remove(plan);
        TissAudit.Add(db, providerId, TissAudit.PatientPlanChanged, "deleted", planId.ToString(), now);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (IsForeignKeyViolation(e))
        {
            db.ChangeTracker.Clear();
            return PlanInUse();
        }
        return Results.NoContent();
    }

    // The primary flag moves in the same transaction: the other primary is unmarked first (partial unique index).
    private static async Task<IResult?> SaveAsync(
        AnamnysDbContext db, Guid providerId, Guid patientId, PatientPlan plan, bool isNew, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            var strategy = db.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                // One writer per patient at a time: two requests marking a primary plan cannot both pass the unmark step.
                await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"tiss_patient_plans:" + patientId}, 0))", ct);
                if (plan.IsPrimary)
                {
                    await db.PatientPlans
                        .Where(p => p.ProviderId == providerId && p.PatientId == patientId && p.IsPrimary && p.Id != plan.Id)
                        .ExecuteUpdateAsync(u => u.SetProperty(p => p.IsPrimary, false), ct);
                }
                if (isNew)
                {
                    db.PatientPlans.Add(plan);
                }
                else
                {
                    db.PatientPlans.Update(plan);
                }
                TissAudit.Add(db, providerId, TissAudit.PatientPlanChanged, isNew ? "created" : "updated", plan.Id.ToString(), now);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            });
        }
        catch (DbUpdateException e) when (IsUniqueViolation(e))
        {
            db.ChangeTracker.Clear();
            return Conflict("primary_conflict", "Outro plano principal foi salvo ao mesmo tempo; tente novamente.");
        }
        db.ChangeTracker.Clear();
        return null;
    }

    private static async Task<List<PlanView>> ViewsAsync(AnamnysDbContext db, Guid providerId, Guid patientId, Guid? only, CancellationToken ct) =>
        await (from p in db.PatientPlans.AsNoTracking()
               join i in db.Insurers.AsNoTracking() on p.InsurerId equals i.Id
               where p.ProviderId == providerId && p.PatientId == patientId && (only == null || p.Id == only)
               orderby p.IsPrimary descending, p.CreatedAt, p.Id
               select new PlanView(
                   p.Id, p.InsurerId, i.Name, i.ArchivedAt != null, p.CardNumber, p.PlanName, p.ValidUntil, p.IsPrimary, p.CreatedAt,
                   db.TissGuides.Count(g => g.PatientPlanId == p.Id && g.ProviderId == providerId)))
            .ToListAsync(ct);

    internal static Task<bool> PatientExistsAsync(AnamnysDbContext db, Guid providerId, Guid patientId, CancellationToken ct) =>
        db.Patients.AnyAsync(p => p.Id == patientId && p.ProviderId == providerId && p.DiscardedAt == null, ct);

    private static async Task<IResult?> CheckInsurerAsync(AnamnysDbContext db, Guid providerId, Guid insurerId, CancellationToken ct)
    {
        var insurer = await db.Insurers.AsNoTracking()
            .Where(i => i.Id == insurerId && i.ProviderId == providerId)
            .Select(i => new { i.ArchivedAt })
            .SingleOrDefaultAsync(ct);
        return insurer is null ? BadRequest("invalid_insurer", "Convênio não encontrado.")
            : insurer.ArchivedAt is not null ? Conflict("insurer_archived", "Este convênio está arquivado.")
            : null;
    }

    private static IResult? Validate(PlanRequest? body)
    {
        if (body?.InsurerId is null)
        {
            return BadRequest("invalid_insurer", "Escolha o convênio.");
        }
        var card = body.CardNumber?.Trim();
        if (string.IsNullOrEmpty(card) || card.Length > MaxCardLength)
        {
            return BadRequest("invalid_card", "Informe o número da carteirinha (até 20 caracteres).");
        }
        if (body.PlanName?.Trim() is { Length: > MaxPlanNameLength })
        {
            return BadRequest("invalid_plan_name", "O nome do plano tem até 100 caracteres.");
        }
        return null;
    }

    private static void Apply(PatientPlan plan, PlanRequest body)
    {
        plan.InsurerId = body.InsurerId!.Value;
        plan.CardNumber = body.CardNumber!.Trim();
        plan.PlanName = string.IsNullOrWhiteSpace(body.PlanName) ? null : body.PlanName.Trim();
        plan.ValidUntil = body.ValidUntil;
        plan.IsPrimary = body.IsPrimary;
    }

    private static IResult PlanInUse() => Conflict("plan_in_use", "Há guias ou autorizações deste plano; ele não pode ser removido nem mudar de convênio.");
}
