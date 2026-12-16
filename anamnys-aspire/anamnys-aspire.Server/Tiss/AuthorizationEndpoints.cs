using Anamnys.Server.AccessLogs;
using Anamnys.Server.Availability;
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

// Insurer authorizations of a patient's plans (design/specs/2026-12-02-insurer-authorizations-design.md §3). PHI group,
// provider-scoped (another provider's, unknown or discarded patient is 404), no-store, audited authorization_changed with the
// authorization id only (the number is the insurer's and never leaves the response). Performed and the balance are computed from
// the guides linked to the authorization; every write that can change them first locks the authorization row, so two guides cannot
// take its last session.
public static class AuthorizationEndpoints
{
    public const int MaxNumberLength = 20;
    public const int MaxNoteLength = 200;
    public const int MaxSessions = 999;

    private static readonly string[] UpcomingStatuses = ["scheduled", "confirmed"];

    public static void MapAuthorizationEndpoints(this RouteGroupBuilder phi)
    {
        phi.MapGet("authorizations", async (
            string? status, Guid? insurerId, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await ListAllAsync(http, db, providerId, status, insurerId, clock.GetUtcNow(), ct)
                : Results.Unauthorized())
            .NoReadLog("list").NoFeatureGate("read_existing");

        var group = phi.MapGroup("patients/{patientId:guid}/authorizations");

        group.MapGet("", async (Guid patientId, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await ListAsync(http, db, providerId, patientId, clock.GetUtcNow(), ct)
                : Results.Unauthorized())
            .LogsRead("authorizations").NoFeatureGate("read_existing");

        group.MapGet("forecast", async (
            Guid patientId, string? from, string? to, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await ForecastAsync(http, db, providerId, patientId, from, to, clock.GetUtcNow(), ct)
                : Results.Unauthorized())
            .LogsRead("authorizations").NoFeatureGate("read_existing");

        group.MapPost("", async (
            Guid patientId, AuthorizationRequest? body, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await CreateAsync(http, db, providerId, patientId, body, clock.GetUtcNow(), ct)
                : Results.Unauthorized()).RequiresFeature(FeatureKeys.Tiss);

        group.MapPut("{authId:guid}", async (
            Guid patientId, Guid authId, AuthorizationRequest? body, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await UpdateAsync(http, db, providerId, patientId, authId, body, clock.GetUtcNow(), ct)
                : Results.Unauthorized()).RequiresFeature(FeatureKeys.Tiss);

        group.MapDelete("{authId:guid}", async (
            Guid patientId, Guid authId, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await DeleteAsync(http, db, providerId, patientId, authId, clock.GetUtcNow(), ct)
                : Results.Unauthorized()).NoFeatureGate("delete");
    }

    private static DateOnly Today(DateTimeOffset now) => AvailabilityTime.LocalDate(now, AvailabilityTime.Provider);

    internal static async Task<IResult> ListAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid patientId, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        if (!await PatientPlanEndpoints.PatientExistsAsync(db, providerId, patientId, ct))
        {
            return Results.NotFound();
        }
        return Results.Ok(await ViewsAsync(db, providerId, Today(now), patientId, null, null, ct));
    }

    internal static async Task<IResult> ListAllAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, string? status, Guid? insurerId, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        if (status is not null && !AuthorizationRules.Statuses.Contains(status))
        {
            return BadRequest("invalid_status", "Situação inválida: ativa, alerta ou encerrada.");
        }
        var views = await ViewsAsync(db, providerId, Today(now), null, null, insurerId, ct);
        return Results.Ok(status is null ? views : views.Where(v => v.Status == status).ToList());
    }

    internal static async Task<IResult> CreateAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid patientId, AuthorizationRequest? body, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        if (!await PatientPlanEndpoints.PatientExistsAsync(db, providerId, patientId, ct))
        {
            return Results.NotFound();
        }
        if (await ValidateAsync(db, providerId, patientId, body, now, ct) is { } refused)
        {
            return refused;
        }
        var plan = await PlanOfAsync(db, providerId, patientId, body!.PatientPlanId, ct);
        var authorization = new InsurerAuthorization
        {
            Id = Guid.NewGuid(),
            ProviderId = providerId,
            PatientId = patientId,
            InsurerId = plan!.InsurerId,
            PatientPlanId = plan.Id,
            CreatedAt = now,
        };
        Apply(authorization, body);
        db.InsurerAuthorizations.Add(authorization);
        TissAudit.Add(db, providerId, TissAudit.AuthorizationChanged, "created", authorization.Id.ToString(), now);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (IsUniqueViolation(e))
        {
            db.ChangeTracker.Clear();
            return DuplicateNumber();
        }
        db.ChangeTracker.Clear();
        return Results.Json(
            (await ViewsAsync(db, providerId, Today(now), patientId, authorization.Id, null, ct)).Single(), statusCode: StatusCodes.Status201Created);
    }

    internal static async Task<IResult> UpdateAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid patientId, Guid authId, AuthorizationRequest? body, DateTimeOffset now,
        CancellationToken ct)
    {
        NoStore(http);
        if (!await PatientPlanEndpoints.PatientExistsAsync(db, providerId, patientId, ct))
        {
            return Results.NotFound();
        }
        IResult? result = null;
        try
        {
            var strategy = db.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                result = null;
                db.ChangeTracker.Clear();
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                // Lock order everywhere: the guides first (a guide edit holds its own row before it asks for the authorization), in
                // Id order, then the authorization. The draft guides locked here are the ones a new number or date reaches.
                await db.Database.ExecuteSqlAsync(
                    $"""
                    SELECT 1 FROM "TissGuides" WHERE "AuthorizationId" = {authId} AND "ProviderId" = {providerId}
                       AND "Status" = 'draft' AND "BatchId" IS NULL ORDER BY "Id" FOR UPDATE
                    """, ct);
                await LockAsync(db, providerId, authId, ct);
                var authorization = await db.InsurerAuthorizations
                    .SingleOrDefaultAsync(a => a.Id == authId && a.ProviderId == providerId && a.PatientId == patientId, ct);
                if (authorization is null)
                {
                    result = Results.NotFound();
                    return;
                }
                result = await ApplyUpdateAsync(db, providerId, patientId, authorization, body, now, ct);
                if (result is null)
                {
                    await tx.CommitAsync(ct);
                }
            });
        }
        catch (DbUpdateException e) when (IsUniqueViolation(e))
        {
            db.ChangeTracker.Clear();
            return DuplicateNumber();
        }
        catch (Exception e) when (IsDeadlock(e))
        {
            db.ChangeTracker.Clear();
            return ConcurrentChange();
        }
        db.ChangeTracker.Clear();
        return result ?? Results.Ok((await ViewsAsync(db, providerId, Today(now), patientId, authId, null, ct)).Single());
    }

    private static async Task<IResult?> ApplyUpdateAsync(
        AnamnysDbContext db, Guid providerId, Guid patientId, InsurerAuthorization authorization, AuthorizationRequest? body, DateTimeOffset now,
        CancellationToken ct)
    {
        if (await ValidateAsync(db, providerId, patientId, body, now, ct) is { } refused)
        {
            return refused;
        }
        var performed = await PerformedAsync(db, providerId, authorization.Id, ct);
        if (body!.SessionsAuthorized < performed)
        {
            return BadRequest("invalid_sessions", "As sessões autorizadas não podem ser menos que as já realizadas.");
        }
        var plan = (await PlanOfAsync(db, providerId, patientId, body.PatientPlanId, ct))!;
        var code = body.ProcedureCode!.Trim();
        if (performed > 0 && (plan.Id != authorization.PatientPlanId || code != authorization.ProcedureCode))
        {
            return Conflict("in_use", "Há guias vinculadas; o plano e o procedimento não podem mudar.");
        }
        if (await db.TissGuides.AnyAsync(g => g.AuthorizationId == authorization.Id && g.ProviderId == providerId
                && (g.ServiceDate < body.ValidFrom || g.ServiceDate > body.ValidUntil), ct))
        {
            return BadRequest("invalid_validity", "Há guias vinculadas com data fora da nova validade.");
        }

        var numberChanged = authorization.Number != body.Number!.Trim() || authorization.AuthorizationDate != body.AuthorizationDate;
        authorization.PatientPlanId = plan.Id;
        authorization.InsurerId = plan.InsurerId;
        Apply(authorization, body);
        TissAudit.Add(db, providerId, TissAudit.AuthorizationChanged, "updated", authorization.Id.ToString(), now);
        await db.SaveChangesAsync(ct);
        if (numberChanged)
        {
            // A draft guide takes its number and date from the authorization; a ready or sent guide keeps what it carries.
            await db.TissGuides
                .Where(g => g.AuthorizationId == authorization.Id && g.ProviderId == providerId && g.Status == TissGuide.Draft && g.BatchId == null)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(g => g.AuthorizationNumber, (string?)authorization.Number)
                    .SetProperty(g => g.AuthorizationDate, (DateOnly?)authorization.AuthorizationDate), ct);
        }
        return null;
    }

    internal static async Task<IResult> DeleteAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid patientId, Guid authId, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        IResult? result = null;
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            result = null;
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await LockAsync(db, providerId, authId, ct);
            var authorization = await db.InsurerAuthorizations
                .SingleOrDefaultAsync(a => a.Id == authId && a.ProviderId == providerId && a.PatientId == patientId, ct);
            if (authorization is null)
            {
                result = Results.NotFound();
                return;
            }
            if (await PerformedAsync(db, providerId, authId, ct) > 0)
            {
                result = Conflict("in_use", "Há guias vinculadas a esta autorização; ela não pode ser removida.");
                return;
            }
            await db.Notifications
                .Where(n => n.ProviderId == providerId && n.SubjectType == AuthorizationAlertJob.Subject && n.SubjectId == authId)
                .ExecuteDeleteAsync(ct);
            db.InsurerAuthorizations.Remove(authorization);
            TissAudit.Add(db, providerId, TissAudit.AuthorizationChanged, "deleted", authId.ToString(), now);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            result = Results.NoContent();
        });
        db.ChangeTracker.Clear();
        return result!;
    }

    // The warnings for the patient's upcoming appointments (scheduled or confirmed, from now on) whose practice-calendar date is in
    // [from, to]. after_validity: no authorization of the patient covers the date, but one that has not ended yet ends before it
    // (the warning names the one ending last). over_balance: every authorization covering the date has fewer sessions left than the
    // appointments upcoming within its validity up to and including this one (the warning names the one ending last).
    internal static async Task<IResult> ForecastAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid patientId, string? from, string? to, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        if (!await PatientPlanEndpoints.PatientExistsAsync(db, providerId, patientId, ct))
        {
            return Results.NotFound();
        }
        if (!DateOnly.TryParseExact(from, "yyyy-MM-dd", out var fromDate) || !DateOnly.TryParseExact(to, "yyyy-MM-dd", out var toDate) || fromDate > toDate)
        {
            return BadRequest("invalid_range", "Período inválido: datas yyyy-MM-dd, início antes do fim.");
        }
        var today = Today(now);
        var authorizations = await ViewsAsync(db, providerId, today, patientId, null, null, ct);
        var upcoming = await db.Appointments.AsNoTracking()
            .Where(a => a.ProviderId == providerId && a.PatientId == patientId && UpcomingStatuses.Contains(a.Status) && a.StartsAt >= now)
            .OrderBy(a => a.StartsAt).ThenBy(a => a.Id)
            .Select(a => new { a.Id, a.StartsAt })
            .ToListAsync(ct);
        var dated = upcoming.Select(a => (a.Id, Date: AvailabilityTime.LocalDate(a.StartsAt, AvailabilityTime.Provider))).ToList();

        var warnings = new List<ForecastWarning>();
        foreach (var (id, date) in dated.Where(a => a.Date >= fromDate && a.Date <= toDate))
        {
            var covering = authorizations.Where(a => a.ValidFrom <= date && date <= a.ValidUntil).ToList();
            if (covering.Count == 0)
            {
                var ending = authorizations.Where(a => a.ValidUntil >= today && a.ValidUntil < date).OrderByDescending(a => a.ValidUntil).FirstOrDefault();
                if (ending is not null)
                {
                    warnings.Add(new ForecastWarning("after_validity", ending.Id, id, ending.ValidUntil, null));
                }
                continue;
            }
            var exhausted = covering.Where(a => Rank(dated, a, id) > a.Balance).ToList();
            if (exhausted.Count == covering.Count)
            {
                var last = covering.OrderByDescending(a => a.ValidUntil).First();
                warnings.Add(new ForecastWarning("over_balance", last.Id, id, null, last.Balance));
            }
        }
        return Results.Ok(new ForecastView(warnings));
    }

    // The 1-based position of the appointment among the upcoming ones within the authorization's validity.
    private static int Rank(List<(Guid Id, DateOnly Date)> dated, AuthorizationView authorization, Guid appointmentId)
    {
        var rank = 0;
        foreach (var (id, date) in dated)
        {
            if (date >= authorization.ValidFrom && date <= authorization.ValidUntil)
            {
                rank++;
            }
            if (id == appointmentId)
            {
                break;
            }
        }
        return rank;
    }

    // Locks the authorization row until the transaction ends: concurrent links, edits and deletes of it queue behind.
    internal static async Task LockAsync(AnamnysDbContext db, Guid providerId, Guid authorizationId, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync(
            $"""SELECT 1 FROM "InsurerAuthorizations" WHERE "Id" = {authorizationId} AND "ProviderId" = {providerId} FOR UPDATE""", ct);

    internal static Task<int> PerformedAsync(AnamnysDbContext db, Guid providerId, Guid authorizationId, CancellationToken ct) =>
        db.TissGuides.CountAsync(g => g.AuthorizationId == authorizationId && g.ProviderId == providerId, ct);

    // The authorization a draft guide links to by itself: the plan's, with the guide's code, whose validity holds the service date and
    // that still has balance (the one ending first when several do). Rows are locked one by one, so the balance seen is current.
    // Call inside a transaction.
    internal static async Task<InsurerAuthorization?> FindAutoLinkAsync(
        AnamnysDbContext db, Guid providerId, Guid planId, string? procedureCode, DateOnly serviceDate, CancellationToken ct)
    {
        if (procedureCode is null)
        {
            return null;
        }
        var candidates = await db.InsurerAuthorizations.AsNoTracking()
            .Where(a => a.ProviderId == providerId && a.PatientPlanId == planId && a.ProcedureCode == procedureCode
                        && a.ValidFrom <= serviceDate && a.ValidUntil >= serviceDate)
            .OrderBy(a => a.ValidUntil).ThenBy(a => a.ValidFrom).ThenBy(a => a.Number).ThenBy(a => a.Id)
            .ToListAsync(ct);
        foreach (var listed in candidates)
        {
            // Locked first, then read again: an edit that committed meanwhile (sessions, validity) is what is checked.
            await LockAsync(db, providerId, listed.Id, ct);
            var candidate = await db.InsurerAuthorizations.AsNoTracking().SingleOrDefaultAsync(a => a.Id == listed.Id && a.ProviderId == providerId, ct);
            if (candidate is not null && AuthorizationRules.Covers(candidate, procedureCode, serviceDate)
                && AuthorizationRules.Balance(candidate.SessionsAuthorized, await PerformedAsync(db, providerId, candidate.Id, ct)) > 0)
            {
                return candidate;
            }
        }
        return null;
    }

    private static Task<PatientPlan?> PlanOfAsync(AnamnysDbContext db, Guid providerId, Guid patientId, Guid? planId, CancellationToken ct) =>
        db.PatientPlans.AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == planId && p.ProviderId == providerId && p.PatientId == patientId, ct);

    private static async Task<IResult?> ValidateAsync(
        AnamnysDbContext db, Guid providerId, Guid patientId, AuthorizationRequest? body, DateTimeOffset now, CancellationToken ct)
    {
        if (body is null || await PlanOfAsync(db, providerId, patientId, body.PatientPlanId, ct) is null)
        {
            return BadRequest("invalid_plan", "Escolha um plano deste paciente.");
        }
        var code = body.ProcedureCode?.Trim();
        var procedure = string.IsNullOrEmpty(code) ? null
            : await db.TussProcedures.AsNoTracking().Where(p => p.Code == code && p.Active).Select(p => new { p.Profession }).SingleOrDefaultAsync(ct);
        var owner = await db.Providers.AsNoTracking().SingleOrDefaultAsync(p => p.Id == providerId, ct);
        if (procedure is null || (owner is not null && GuideRules.ProfessionOf(owner) is { } own && own != procedure.Profession))
        {
            return BadRequest("invalid_procedure", "Escolha um código do catálogo TUSS da sua profissão.");
        }
        var number = body.Number?.Trim();
        if (string.IsNullOrEmpty(number) || number.Length > MaxNumberLength)
        {
            return BadRequest("invalid_number", "Informe a senha de autorização (até 20 caracteres).");
        }
        if (body.AuthorizationDate is not { } granted || granted > Today(now))
        {
            return BadRequest("invalid_authorization_date", "Informe a data da autorização (não futura).");
        }
        if (body.SessionsAuthorized is not { } sessions || sessions < 1 || sessions > MaxSessions)
        {
            return BadRequest("invalid_sessions", "Sessões autorizadas: de 1 a 999.");
        }
        if (body.ValidFrom is not { } validFrom || body.ValidUntil is not { } validUntil || validUntil < validFrom)
        {
            return BadRequest("invalid_validity", "Informe a validade (início e fim, com fim a partir do início).");
        }
        if (body.Note?.Trim() is { Length: > MaxNoteLength })
        {
            return BadRequest("invalid_note", "A observação tem até 200 caracteres.");
        }
        return null;
    }

    private static void Apply(InsurerAuthorization authorization, AuthorizationRequest body)
    {
        authorization.ProcedureCode = body.ProcedureCode!.Trim();
        authorization.Number = body.Number!.Trim();
        authorization.AuthorizationDate = body.AuthorizationDate!.Value;
        authorization.SessionsAuthorized = body.SessionsAuthorized!.Value;
        authorization.ValidFrom = body.ValidFrom!.Value;
        authorization.ValidUntil = body.ValidUntil!.Value;
        authorization.Note = string.IsNullOrWhiteSpace(body.Note) ? null : body.Note.Trim();
    }

    private static IResult DuplicateNumber() =>
        Conflict("duplicate_number", "Já existe uma autorização com esta senha neste plano.");

    private static async Task<List<AuthorizationView>> ViewsAsync(
        AnamnysDbContext db, Guid providerId, DateOnly today, Guid? patientId, Guid? only, Guid? insurerId, CancellationToken ct)
    {
        var rows = await (from a in db.InsurerAuthorizations.AsNoTracking()
                          join p in db.Patients.AsNoTracking() on a.PatientId equals p.Id
                          join plan in db.PatientPlans.AsNoTracking() on a.PatientPlanId equals plan.Id
                          join i in db.Insurers.AsNoTracking() on a.InsurerId equals i.Id
                          join c in db.TussProcedures.AsNoTracking() on a.ProcedureCode equals c.Code
                          where a.ProviderId == providerId && p.ProviderId == providerId && p.DiscardedAt == null
                                && plan.ProviderId == providerId && i.ProviderId == providerId
                                && (patientId == null || a.PatientId == patientId)
                                && (only == null || a.Id == only)
                                && (insurerId == null || a.InsurerId == insurerId)
                          orderby a.ValidUntil descending, a.Number, a.Id
                          select new
                          {
                              a,
                              PatientName = p.FirstName + " " + p.LastName,
                              plan.PlanName,
                              InsurerName = i.Name,
                              c.Description,
                              Performed = db.TissGuides.Count(g => g.AuthorizationId == a.Id && g.ProviderId == providerId),
                          })
            .ToListAsync(ct);
        return rows.Select(r =>
        {
            var balance = AuthorizationRules.Balance(r.a.SessionsAuthorized, r.Performed);
            return new AuthorizationView(
                r.a.Id, r.a.PatientPlanId, r.InsurerName, r.a.ProcedureCode, r.a.Number, r.a.AuthorizationDate, r.a.SessionsAuthorized,
                r.Performed, balance, r.a.ValidFrom, r.a.ValidUntil, AuthorizationRules.Status(balance, r.a.ValidUntil, today), r.a.Note,
                r.a.PatientId, r.PatientName, r.PlanName, r.a.InsurerId, r.Description);
        }).ToList();
    }
}
