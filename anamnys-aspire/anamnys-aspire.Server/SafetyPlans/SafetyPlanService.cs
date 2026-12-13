using System.Globalization;
using Anamnys.Server.Data;
using Anamnys.Server.Data.Entities;
using Anamnys.Server.Patients;
using Anamnys.Server.Profile;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Anamnys.Server.SafetyPlans;

// The safety plan of a patient (design/specs/2026-12-12-safety-plan-design.md §3). Every call resolves the patient with
// ProviderId == providerId and not discarded, so another provider's patient answers like a missing one. Only the draft is
// ever changed or deleted here; signed and superseded versions are written once (sign, supersede) and never again.
// Mutations run in one transaction holding the patient row, so two requests for the same patient never interleave.
public static class SafetyPlanService
{
    public static readonly IReadOnlyList<SafetyPlanContact> SuggestedContacts =
    [
        new("CVV", "188", "Centro de Valorização da Vida, 24 horas"),
        new("SAMU", "192", null),
        new("CAPS de referência", null, null),
    ];

    public static async Task<SafetyPlanOverview?> GetAsync(
        AnamnysDbContext db, Guid providerId, Guid patientId, DateTimeOffset now, CancellationToken ct)
    {
        if (!await PatientVisible(db, providerId, patientId).AnyAsync(ct))
        {
            return null;
        }
        var plans = await Owned(db, providerId, patientId).AsNoTracking().OrderByDescending(p => p.Version).ToListAsync(ct);
        var today = PatientSearchQuery.PracticeToday(now);
        var current = plans.FirstOrDefault(p => p.Status == SafetyPlanStatus.Signed);
        var draft = plans.FirstOrDefault(p => p.Status == SafetyPlanStatus.Draft);
        var history = plans.Where(p => p.Status == SafetyPlanStatus.Superseded)
            .Select(p => new SafetyPlanHistoryItem(p.Id, p.Version, p.SignedAt, p.SupersededAt))
            .ToList();
        return new SafetyPlanOverview(current is null ? null : View(current, today), draft is null ? null : View(draft, today), history);
    }

    public static async Task<SafetyPlanView?> GetVersionAsync(
        AnamnysDbContext db, Guid providerId, Guid patientId, Guid id, DateTimeOffset now, CancellationToken ct)
    {
        var plan = await Owned(db, providerId, patientId).AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);
        return plan is null ? null : View(plan, PatientSearchQuery.PracticeToday(now));
    }

    // Version = last + 1. Copies the signed version when there is one; otherwise empty sections and the suggested contacts.
    public static Task<SafetyPlanResult> CreateDraftAsync(
        AnamnysDbContext db, Guid providerId, Guid patientId, DateTimeOffset now, CancellationToken ct) =>
        MutateAsync(db, providerId, patientId, refuseArchived: true, async () =>
        {
            var plans = await Owned(db, providerId, patientId).AsNoTracking().ToListAsync(ct);
            if (plans.Any(p => p.Status == SafetyPlanStatus.Draft))
            {
                return new SafetyPlanResult(SafetyPlanOutcome.DraftExists);
            }
            var signed = plans.SingleOrDefault(p => p.Status == SafetyPlanStatus.Signed);
            var draft = new SafetyPlan
            {
                Id = Guid.NewGuid(),
                ProviderId = providerId,
                PatientId = patientId,
                Version = plans.Count == 0 ? 1 : plans.Max(p => p.Version) + 1,
                Status = SafetyPlanStatus.Draft,
                WarningSigns = signed?.WarningSigns ?? "",
                CopingStrategies = signed?.CopingStrategies ?? "",
                Contacts = (signed?.Contacts ?? SuggestedContacts).ToList(),
                MeansRestriction = signed?.MeansRestriction ?? "",
                ReviewOn = signed?.ReviewOn,
                CreatedAt = now,
                UpdatedAt = now,
            };
            db.SafetyPlans.Add(draft);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                db.ChangeTracker.Clear();
                return new SafetyPlanResult(SafetyPlanOutcome.DraftExists);
            }
            return Ok(draft, now);
        }, ct);

    public static Task<SafetyPlanResult> UpdateDraftAsync(
        AnamnysDbContext db, Guid providerId, Guid patientId, SaveSafetyPlanRequest request, DateTimeOffset now, CancellationToken ct) =>
        MutateAsync(db, providerId, patientId, refuseArchived: true, async () =>
        {
            var draft = await DraftAsync(db, providerId, patientId, ct);
            if (draft is null)
            {
                return new SafetyPlanResult(SafetyPlanOutcome.NoDraft);
            }
            var errors = request.Validate();
            if (errors.Count > 0)
            {
                return new SafetyPlanResult(SafetyPlanOutcome.Invalid, Errors: errors);
            }
            draft.WarningSigns = request.WarningSigns ?? "";
            draft.CopingStrategies = request.CopingStrategies ?? "";
            draft.Contacts = request.ContactList();
            draft.MeansRestriction = request.MeansRestriction ?? "";
            draft.ReviewOn = request.ParsedReviewOn();
            draft.UpdatedAt = now;
            await db.SaveChangesAsync(ct);
            return Ok(draft, now);
        }, ct);

    // Deletes the draft only; an archived patient's draft can still be discarded.
    public static Task<SafetyPlanResult> DiscardDraftAsync(AnamnysDbContext db, Guid providerId, Guid patientId, CancellationToken ct) =>
        MutateAsync(db, providerId, patientId, refuseArchived: false, async () =>
        {
            var draft = await DraftAsync(db, providerId, patientId, ct);
            if (draft is null)
            {
                return new SafetyPlanResult(SafetyPlanOutcome.NoDraft);
            }
            db.SafetyPlans.Remove(draft);
            await db.SaveChangesAsync(ct);
            return new SafetyPlanResult(SafetyPlanOutcome.Ok);
        }, ct);

    // Needs a non-empty text section and a review date today or later (practice calendar). The previous signed version is
    // superseded first, then the draft is signed: the one-signed index is checked row by row, so the order matters; both
    // writes commit together.
    public static Task<SafetyPlanResult> SignAsync(AnamnysDbContext db, Guid providerId, Guid patientId, DateTimeOffset now, CancellationToken ct) =>
        MutateAsync(db, providerId, patientId, refuseArchived: true, async () =>
        {
            var draft = await DraftAsync(db, providerId, patientId, ct);
            if (draft is null)
            {
                return new SafetyPlanResult(SafetyPlanOutcome.NoDraft);
            }
            var errors = new Dictionary<string, string[]>();
            if (string.IsNullOrWhiteSpace(draft.WarningSigns) && string.IsNullOrWhiteSpace(draft.CopingStrategies)
                && string.IsNullOrWhiteSpace(draft.MeansRestriction))
            {
                errors["sections"] = ["Preencha ao menos uma seção do plano antes de assinar."];
            }
            if (draft.ReviewOn is not { } reviewOn || reviewOn < PatientSearchQuery.PracticeToday(now))
            {
                errors["reviewOn"] = ["Informe uma data de revisão a partir de hoje."];
            }
            if (errors.Count > 0)
            {
                return new SafetyPlanResult(SafetyPlanOutcome.Invalid, Errors: errors);
            }
            var previous = await Owned(db, providerId, patientId).SingleOrDefaultAsync(p => p.Status == SafetyPlanStatus.Signed, ct);
            if (previous is not null)
            {
                previous.Status = SafetyPlanStatus.Superseded;
                previous.SupersededAt = now;
                previous.UpdatedAt = now;
                await db.SaveChangesAsync(ct);
            }
            var provider = await db.Providers.AsNoTracking().SingleAsync(p => p.Id == providerId, ct);
            draft.Status = SafetyPlanStatus.Signed;
            draft.SignedAt = now;
            draft.SignedByName = provider.Name;
            draft.SignedByCrp = ProfessionalCouncil.Registration(provider);
            draft.UpdatedAt = now;
            await db.SaveChangesAsync(ct);
            return Ok(draft, now);
        }, ct);

    // Signed or superseded versions only; a draft answers like a missing version. Rendered on request, never stored.
    public static async Task<SafetyPlanFile?> PdfAsync(AnamnysDbContext db, Guid providerId, Guid patientId, Guid id, CancellationToken ct)
    {
        var row = await (
            from p in Owned(db, providerId, patientId).AsNoTracking()
            join patient in db.Patients.AsNoTracking() on p.PatientId equals patient.Id
            where p.Id == id && p.Status != SafetyPlanStatus.Draft
            select new { Plan = p, patient.FirstName, patient.LastName }).SingleOrDefaultAsync(ct);
        if (row is null)
        {
            return null;
        }
        var plan = row.Plan;
        return new SafetyPlanFile(SafetyPlanPdf.Render(PdfModel(plan, $"{row.FirstName} {row.LastName}".Trim())), FileName(plan.Version));
    }

    // Also used by the account export, which carries every signed and superseded version.
    public static SafetyPlanPdfModel PdfModel(SafetyPlan plan, string patientName) =>
        new(patientName, plan.SignedByName ?? "", plan.SignedByCrp ?? "", plan.Version, plan.SignedAt!.Value,
            plan.WarningSigns, plan.CopingStrategies, plan.Contacts, plan.MeansRestriction, plan.ReviewOn);

    public static string FileName(int version) => $"plano-de-seguranca-v{version}.pdf";

    internal static SafetyPlanView View(SafetyPlan p, DateOnly today) =>
        new(p.Id, p.Version, p.Status, p.WarningSigns, p.CopingStrategies, p.Contacts, p.MeansRestriction,
            p.ReviewOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), p.SignedAt, p.SignedByName, p.SignedByCrp, p.SupersededAt,
            p.Status == SafetyPlanStatus.Signed && p.ReviewOn is { } reviewOn && reviewOn < today);

    private static SafetyPlanResult Ok(SafetyPlan plan, DateTimeOffset now) =>
        new(SafetyPlanOutcome.Ok, View(plan, PatientSearchQuery.PracticeToday(now)));

    private static IQueryable<Patient> PatientVisible(AnamnysDbContext db, Guid providerId, Guid patientId) =>
        db.Patients.Where(p => p.Id == patientId && p.ProviderId == providerId && p.DiscardedAt == null);

    private static IQueryable<SafetyPlan> Owned(AnamnysDbContext db, Guid providerId, Guid patientId) =>
        db.SafetyPlans.Where(s => s.PatientId == patientId && s.ProviderId == providerId
            && db.Patients.Any(p => p.Id == patientId && p.ProviderId == providerId && p.DiscardedAt == null));

    private static Task<SafetyPlan?> DraftAsync(AnamnysDbContext db, Guid providerId, Guid patientId, CancellationToken ct) =>
        Owned(db, providerId, patientId).SingleOrDefaultAsync(p => p.Status == SafetyPlanStatus.Draft, ct);

    private static async Task<SafetyPlanResult> MutateAsync(
        AnamnysDbContext db, Guid providerId, Guid patientId, bool refuseArchived, Func<Task<SafetyPlanResult>> body, CancellationToken ct)
    {
        var result = new SafetyPlanResult(SafetyPlanOutcome.NotFound);
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            result = new SafetyPlanResult(SafetyPlanOutcome.NotFound);
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlAsync(
                $"""SELECT 1 FROM "Patients" WHERE "Id" = {patientId} AND "ProviderId" = {providerId} FOR NO KEY UPDATE""", ct);
            var patient = await PatientVisible(db, providerId, patientId).AsNoTracking().Select(p => new { p.ArchivedAt }).SingleOrDefaultAsync(ct);
            if (patient is null)
            {
                return;
            }
            if (refuseArchived && patient.ArchivedAt is not null)
            {
                result = new SafetyPlanResult(SafetyPlanOutcome.Archived);
                return;
            }
            result = await body();
            if (result.Outcome == SafetyPlanOutcome.Ok)
            {
                await tx.CommitAsync(ct);
            }
        });
        return result;
    }
}
