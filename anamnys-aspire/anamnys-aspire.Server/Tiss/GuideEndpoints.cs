using System.Text.RegularExpressions;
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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using static Anamnys.Server.Tiss.TissResults;

namespace Anamnys.Server.Tiss;

// SP/SADT guides (design/specs/2026-11-28-tiss-guides-design.md §3 "Guides"). PHI group, provider-scoped (another provider's
// guide is 404), no-store, audited tiss_guide_changed with the guide id (and, for an edit, the names of the changed fields).
// Only a draft is edited; "ready" checks the required fields; a ready guide goes back to draft only while not in a batch.
// Every write keeps the guide coherent: its plan is a plan of the guide's patient at this provider, and its insurer is the
// plan's insurer.
public static partial class GuideEndpoints
{
    public const int MaxAuthorizationLength = 20;
    public const int MaxQuantity = 99;
    public const int MaxDurationMinutes = 1440;

    private static readonly string[] Statuses = [TissGuide.Draft, TissGuide.Ready, TissGuide.Submitted, TissGuide.Paid, TissGuide.Denied];

    [GeneratedRegex(@"^[A-Z][0-9]{2}(\.[0-9]{1,2})?$")]
    private static partial Regex Cid10Pattern();

    public static void MapGuideEndpoints(this RouteGroupBuilder phi)
    {
        phi.MapPost("notes/{noteId:guid}/tiss-guide", async (Guid noteId, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await CreateForNoteAsync(http, db, providerId, noteId, clock.GetUtcNow(), ct)
                : Results.Unauthorized()).RequiresFeature(FeatureKeys.Tiss);

        var guides = phi.MapGroup("tiss-guides");

        guides.MapGet("", async (
            string? status, Guid? insurerId, string? from, string? to, HttpContext http, AnamnysDbContext db, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await ListAsync(http, db, providerId, status, insurerId, from, to, ct)
                : Results.Unauthorized())
            .NoReadLog("list").NoFeatureGate("read_existing");

        guides.MapGet("{id:guid}", async (Guid id, HttpContext http, AnamnysDbContext db, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await GetAsync(http, db, providerId, id, ct)
                : Results.Unauthorized())
            .LogsRead("guide").NoFeatureGate("read_existing");

        guides.MapPut("{id:guid}", async (
            Guid id, GuideUpdateRequest? body, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await UpdateAsync(http, db, providerId, id, body, clock.GetUtcNow(), ct)
                : Results.Unauthorized()).RequiresFeature(FeatureKeys.Tiss);

        guides.MapPost("{id:guid}/ready", async (
            Guid id, ReadyRequest? body, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await ReadyAsync(http, db, providerId, id, clock.GetUtcNow(), ct, body)
                : Results.Unauthorized()).RequiresFeature(FeatureKeys.Tiss);

        guides.MapPost("{id:guid}/draft", async (Guid id, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await BackToDraftAsync(http, db, providerId, id, clock.GetUtcNow(), ct)
                : Results.Unauthorized()).RequiresFeature(FeatureKeys.Tiss);
    }

    internal static async Task<IResult> ListAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, string? status, Guid? insurerId, string? from, string? to, CancellationToken ct)
    {
        NoStore(http);
        if (status is not null && !Statuses.Contains(status))
        {
            return BadRequest("invalid_status", "Situação inválida: draft, ready, submitted, paid ou denied.");
        }
        DateOnly? fromDate = null, toDate = null;
        if (from is not null)
        {
            if (!DateOnly.TryParseExact(from, "yyyy-MM-dd", out var f))
            {
                return InvalidRange();
            }
            fromDate = f;
        }
        if (to is not null)
        {
            if (!DateOnly.TryParseExact(to, "yyyy-MM-dd", out var t))
            {
                return InvalidRange();
            }
            toDate = t;
        }
        if (fromDate > toDate)
        {
            return InvalidRange();
        }

        var rows = await (from g in db.TissGuides.AsNoTracking()
                          join p in db.Patients.AsNoTracking() on g.PatientId equals p.Id
                          join i in db.Insurers.AsNoTracking() on g.InsurerId equals i.Id
                          join c in db.TussProcedures.AsNoTracking() on g.ProcedureCode equals c.Code into cs
                          from c in cs.DefaultIfEmpty()
                          where g.ProviderId == providerId && p.ProviderId == providerId
                                && (status == null || g.Status == status)
                                && (insurerId == null || g.InsurerId == insurerId)
                                && (fromDate == null || g.ServiceDate >= fromDate)
                                && (toDate == null || g.ServiceDate <= toDate)
                          orderby g.ServiceDate descending, g.CreatedAt descending, g.Id
                          select new { g, PatientName = p.FirstName + " " + p.LastName, InsurerName = i.Name, Description = c == null ? null : c.Description })
            .ToListAsync(ct);
        var computed = await GuideWarnings.ComputeAsync(db, providerId, rows.Where(r => r.g.Status is TissGuide.Draft or TissGuide.Ready).Select(r => r.g).ToList(), ct);
        var denials = await DenialEndpoints.ViewsAsync(db, providerId, rows.Where(r => r.g.ReturnedAt != null).Select(r => r.g.Id).ToList(), ct);
        return Results.Ok(rows.Select(r => new GuideListItem(
            r.g.Id, r.g.GuideNumber, r.g.Status, r.g.NoteId, r.g.PatientId, r.PatientName, r.g.InsurerId, r.InsurerName, r.g.ProcedureCode,
            r.Description, r.g.ServiceDate, r.g.DurationMinutes, r.g.Quantity, r.g.UnitValue, Total(r.g), r.g.BatchId, r.g.ReadyAt,
            r.g.CreatedAt, WarningsOf(computed, r.g.Id), computed.GetValueOrDefault(r.g.Id)?.Pending ?? 0,
            r.g.ReturnedAt, denials.GetValueOrDefault(r.g.Id) ?? [], DenialEndpoints.PaidAmountOf(r.g, denials.GetValueOrDefault(r.g.Id)))));
    }

    internal static async Task<IResult> GetAsync(HttpContext http, AnamnysDbContext db, Guid providerId, Guid id, CancellationToken ct)
    {
        http.ReadOf(ReadSubject.Guide, id);
        NoStore(http);
        return await DetailAsync(db, providerId, id, ct) is { } detail ? Results.Ok(detail) : Results.NotFound();
    }

    internal static async Task<IResult> UpdateAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid id, GuideUpdateRequest? body, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        try
        {
            return await LockedAsync(db, providerId, id, guide => ApplyUpdateAsync(db, providerId, guide, body, now, ct), ct);
        }
        catch (Exception e) when (IsDeadlock(e))
        {
            db.ChangeTracker.Clear();
            return ConcurrentChange();
        }
    }

    // Runs the change with the guide's row locked (SELECT ... FOR UPDATE) in one transaction: a batch generated meanwhile (it locks
    // the guides it takes the same way) is seen, so the change is refused instead of leaving a draft guide in a batch. The work
    // returns the refusal, or null once it saved; null answers with the guide's detail.
    internal static async Task<IResult> LockedAsync(
        AnamnysDbContext db, Guid providerId, Guid id, Func<TissGuide, Task<IResult?>> work, CancellationToken ct)
    {
        IResult? result = null;
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            result = null;
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var guide = (await db.TissGuides
                .FromSql($"""SELECT * FROM "TissGuides" WHERE "Id" = {id} AND "ProviderId" = {providerId} FOR UPDATE""")
                .ToListAsync(ct)).SingleOrDefault();
            if (guide is null)
            {
                result = Results.NotFound();
                return;
            }
            result = await work(guide);
            await tx.CommitAsync(ct);
        });
        db.ChangeTracker.Clear();
        return result ?? Results.Ok(await DetailAsync(db, providerId, id, ct));
    }

    private static async Task<IResult?> ApplyUpdateAsync(
        AnamnysDbContext db, Guid providerId, TissGuide guide, GuideUpdateRequest? body, DateTimeOffset now, CancellationToken ct)
    {
        if (guide.Status != TissGuide.Draft || guide.BatchId is not null)
        {
            return Conflict("not_draft", "Só uma guia em rascunho pode ser alterada.");
        }
        if (body is null)
        {
            return BadRequest("invalid_plan", "Dados da guia ausentes.");
        }

        var plan = body.PatientPlanId is { } planId
            ? await db.PatientPlans.AsNoTracking()
                .SingleOrDefaultAsync(p => p.Id == planId && p.ProviderId == providerId && p.PatientId == guide.PatientId, ct)
            : null;
        if (plan is null)
        {
            return BadRequest("invalid_plan", "Escolha um plano deste paciente.");
        }
        if (plan.InsurerId != guide.InsurerId
            && await db.Insurers.AnyAsync(i => i.Id == plan.InsurerId && i.ProviderId == providerId && i.ArchivedAt != null, ct))
        {
            return Conflict("insurer_archived", "O convênio deste plano está arquivado.");
        }
        var procedure = string.IsNullOrWhiteSpace(body.ProcedureCode) ? null : body.ProcedureCode.Trim();
        var procedureRow = procedure is null ? null
            : await db.TussProcedures.AsNoTracking().Where(p => p.Code == procedure && p.Active).Select(p => new { p.Profession }).SingleOrDefaultAsync(ct);
        if (procedure is not null && procedureRow is null)
        {
            return BadRequest("invalid_procedure", "Código fora do catálogo TUSS ativo.");
        }
        var owner = await db.Providers.AsNoTracking().SingleOrDefaultAsync(p => p.Id == providerId, ct);
        if (procedureRow is not null && owner is not null && GuideRules.ProfessionOf(owner) is { } own && own != procedureRow.Profession)
        {
            return BadRequest("invalid_procedure", "O procedimento não é da profissão do conselho do seu perfil.");
        }
        if (body.ServiceDate is not { } serviceDate || serviceDate > AvailabilityTime.LocalDate(now, AvailabilityTime.Provider))
        {
            return BadRequest("invalid_service_date", "Informe a data do atendimento (não futura).");
        }
        if (body.DurationMinutes is { } minutes && minutes is < 1 or > MaxDurationMinutes)
        {
            return BadRequest("invalid_duration", "Duração inválida.");
        }
        if (body.Quantity is not { } quantity || quantity is < 1 or > MaxQuantity)
        {
            return BadRequest("invalid_quantity", "Quantidade entre 1 e 99.");
        }
        if (body.UnitValue is { } value && !IsMoney(value))
        {
            return BadRequest("invalid_value", "Valor positivo com até 2 casas decimais.");
        }
        var cid = string.IsNullOrWhiteSpace(body.Cid10) ? null : body.Cid10.Trim().ToUpperInvariant();
        if (cid is not null && !Cid10Pattern().IsMatch(cid))
        {
            return BadRequest("invalid_cid10", "CID-10 no formato A00 ou A00.0.");
        }
        // A guide linked to an authorization takes the senha and its date from it, whatever the body says. authorizationId absent
        // keeps the current link (which must still fit the plan, code and date), null unlinks, a value links; the link needs the
        // guide's plan and code, a service date inside the validity, and balance left (the guide's own session already counts when
        // it stays linked). The authorization row is locked before it is read, so two guides cannot take the last session and a
        // concurrent edit of the authorization is seen (lock order: guide, then authorization).
        InsurerAuthorization? linked = null;
        if ((body.AuthorizationId.IsSet ? body.AuthorizationId.Value : guide.AuthorizationId) is { } authorizationId)
        {
            await AuthorizationEndpoints.LockAsync(db, providerId, authorizationId, ct);
            linked = await db.InsurerAuthorizations.AsNoTracking()
                .SingleOrDefaultAsync(a => a.Id == authorizationId && a.ProviderId == providerId, ct);
            if (linked is null || linked.PatientPlanId != plan.Id || linked.ProcedureCode != procedure)
            {
                return BadRequest("authorization_mismatch", "A autorização não é do plano e do procedimento da guia.");
            }
            if (!AuthorizationRules.Covers(linked, procedure, serviceDate))
            {
                return BadRequest("authorization_out_of_validity", "A data do atendimento está fora da validade da autorização.");
            }
            if (guide.AuthorizationId != linked.Id)
            {
                var performed = await AuthorizationEndpoints.PerformedAsync(db, providerId, linked.Id, ct);
                if (AuthorizationRules.Balance(linked.SessionsAuthorized, performed) <= 0)
                {
                    return BadRequest("authorization_exhausted", "A autorização não tem mais sessões disponíveis.");
                }
            }
        }
        var authorization = linked?.Number ?? (string.IsNullOrWhiteSpace(body.AuthorizationNumber) ? null : body.AuthorizationNumber.Trim());
        if (authorization is { Length: > MaxAuthorizationLength })
        {
            return BadRequest("invalid_authorization_number", "A senha de autorização tem até 20 caracteres.");
        }
        // The date goes with the senha (TISS dataAutorizacao); without a senha it is not kept.
        var authorizationDate = authorization is null ? null : linked?.AuthorizationDate ?? body.AuthorizationDate;
        if (linked is null && authorizationDate is { } granted && granted > AvailabilityTime.LocalDate(now, AvailabilityTime.Provider))
        {
            return BadRequest("invalid_authorization_date", "A data da autorização não pode ser futura.");
        }

        var changed = new List<string>();
        void Set<T>(string name, T current, T next, Action<T> apply)
        {
            if (!EqualityComparer<T>.Default.Equals(current, next))
            {
                changed.Add(name);
                apply(next);
            }
        }
        Set("patientPlanId", guide.PatientPlanId, plan.Id, v => guide.PatientPlanId = v);
        Set("insurerId", guide.InsurerId, plan.InsurerId, v => guide.InsurerId = v);
        Set("procedureCode", guide.ProcedureCode, procedure, v => guide.ProcedureCode = v);
        Set("serviceDate", guide.ServiceDate, serviceDate, v => guide.ServiceDate = v);
        Set("durationMinutes", guide.DurationMinutes, body.DurationMinutes, v => guide.DurationMinutes = v);
        Set("quantity", guide.Quantity, quantity, v => guide.Quantity = v);
        Set("unitValue", guide.UnitValue, body.UnitValue, v => guide.UnitValue = v);
        Set("cid10", guide.Cid10, cid, v => guide.Cid10 = v);
        Set("authorizationId", guide.AuthorizationId, linked?.Id, v => guide.AuthorizationId = v);
        Set("authorizationNumber", guide.AuthorizationNumber, authorization, v => guide.AuthorizationNumber = v);
        Set("authorizationDate", guide.AuthorizationDate, authorizationDate, v => guide.AuthorizationDate = v);
        if (changed.Count > 0)
        {
            TissAudit.Add(db, providerId, TissAudit.GuideChanged, "edited", $"{guide.Id} {string.Join(",", changed)}", now, guide.NoteId);
            await db.SaveChangesAsync(ct);
        }
        return null;
    }

    // Pending pre-submission warnings come first: without acknowledgeWarnings they answer 409 warnings_pending with the list (nothing
    // is written); the dismissals are recorded (flags with the guide's current fingerprint, one audit entry per rule key) together
    // with "ready", after the missing-field rules pass, in the same transaction.
    internal static async Task<IResult> ReadyAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid id, DateTimeOffset now, CancellationToken ct, ReadyRequest? body = null)
    {
        NoStore(http);
        return await LockedAsync(db, providerId, id, async guide =>
        {
            if (guide.Status != TissGuide.Draft)
            {
                return Conflict("not_draft", "Só uma guia em rascunho pode ser marcada como pronta.");
            }
            var checks = (await GuideWarnings.ComputeAsync(db, providerId, [guide], ct))[guide.Id];
            var pending = checks.Warnings.Where(w => !w.Dismissed).ToList();
            if (pending.Count > 0 && body?.AcknowledgeWarnings != true)
            {
                return Results.Conflict(new
                {
                    message = "A guia tem avisos pendentes; confirme que está ciente para marcá-la como pronta.",
                    code = "warnings_pending",
                    warnings = checks.Warnings,
                });
            }
            var missing = await MissingAsync(db, providerId, guide, ct);
            if (missing.Count > 0)
            {
                return Results.Json(
                    new { message = "Preencha os campos que faltam antes de marcar como pronta.", code = "missing_fields", missingFields = missing },
                    statusCode: StatusCodes.Status422UnprocessableEntity);
            }
            // The card is frozen here: a later edit of the plan never changes this guide.
            guide.CardNumber = await db.PatientPlans.AsNoTracking()
                .Where(p => p.Id == guide.PatientPlanId && p.ProviderId == providerId)
                .Select(p => p.CardNumber)
                .SingleAsync(ct);
            foreach (var warning in pending)
            {
                db.DenialFlags.Add(new DenialFlag
                {
                    Id = Guid.NewGuid(), ProviderId = providerId, GuideId = guide.Id, RuleKey = warning.RuleKey, Fingerprint = checks.Fingerprint,
                    RaisedAt = now, DismissedAt = now,
                });
                TissAudit.Add(db, providerId, TissAudit.GuideWarningDismissed, "dismissed", $"{guide.Id} {warning.RuleKey}", now, guide.NoteId);
            }
            guide.Status = TissGuide.Ready;
            guide.ReadyAt = now;
            TissAudit.Add(db, providerId, TissAudit.GuideChanged, "ready", guide.Id.ToString(), now, guide.NoteId);
            await db.SaveChangesAsync(ct);
            return null;
        }, ct);
    }

    internal static async Task<IResult> BackToDraftAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid id, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        return await LockedAsync(db, providerId, id, async guide =>
        {
            if (guide.Status != TissGuide.Ready)
            {
                return Conflict("not_ready", "Só uma guia pronta volta para rascunho.");
            }
            if (guide.BatchId is not null)
            {
                return Conflict("in_batch", "A guia está em um lote; exclua o lote antes.");
            }
            guide.Status = TissGuide.Draft;
            guide.ReadyAt = null;
            guide.CardNumber = null;
            TissAudit.Add(db, providerId, TissAudit.GuideChanged, "draft", guide.Id.ToString(), now, guide.NoteId);
            await db.SaveChangesAsync(ct);
            return null;
        }, ct);
    }

    // POST notes/{noteId}/tiss-guide: the draft guide of a signed note whose signing created none (the plan came later, or the
    // draft step failed). Idempotent: a second call answers 409 exists with the guide's id.
    internal static async Task<IResult> CreateForNoteAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid noteId, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        var note = await db.Notes.AsNoTracking()
            .Where(n => n.Id == noteId && n.ProviderId == providerId)
            .Select(n => new { n.SignedAt })
            .SingleOrDefaultAsync(ct);
        if (note is null)
        {
            return Results.NotFound();
        }
        if (note.SignedAt is null)
        {
            return Conflict("not_signed", "A nota ainda não foi assinada.");
        }
        var existing = await ExistingGuideAsync(db, providerId, noteId, ct);
        if (existing is { } existingId)
        {
            return Exists(existingId);
        }
        var created = await GuideDrafts.TryCreateForNoteAsync(db, providerId, noteId, now, Logger(http), ct);
        if (created is not { } id)
        {
            return await ExistingGuideAsync(db, providerId, noteId, ct) is { } raced
                ? Exists(raced)
                : Conflict("no_plan", "O paciente não tem plano principal em um convênio ativo.");
        }
        return Results.Json(await DetailAsync(db, providerId, id, ct), statusCode: StatusCodes.Status201Created);
    }

    private static Task<Guid?> ExistingGuideAsync(AnamnysDbContext db, Guid providerId, Guid noteId, CancellationToken ct) =>
        db.TissGuides.AsNoTracking().Where(g => g.NoteId == noteId && g.ProviderId == providerId).Select(g => (Guid?)g.Id).SingleOrDefaultAsync(ct);

    private static IResult Exists(Guid guideId) =>
        Results.Conflict(new { message = "A nota já tem guia.", code = "exists", guideId });

    private static ILogger Logger(HttpContext http) =>
        http.RequestServices.GetService<ILoggerFactory>()?.CreateLogger(typeof(GuideDrafts)) ?? NullLogger.Instance;

    internal static async Task<IReadOnlyList<string>> MissingAsync(AnamnysDbContext db, Guid providerId, TissGuide guide, CancellationToken ct)
    {
        var plan = await db.PatientPlans.AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == guide.PatientPlanId && p.ProviderId == providerId && p.PatientId == guide.PatientId, ct);
        var insurer = plan is null ? null : await db.Insurers.AsNoTracking()
            .SingleOrDefaultAsync(i => i.Id == plan.InsurerId && i.Id == guide.InsurerId && i.ProviderId == providerId, ct);
        var provider = await db.Providers.AsNoTracking().SingleOrDefaultAsync(p => p.Id == providerId, ct);
        var procedureProfession = guide.ProcedureCode is null ? null
            : await db.TussProcedures.AsNoTracking().Where(p => p.Code == guide.ProcedureCode).Select(p => p.Profession).SingleOrDefaultAsync(ct);
        return GuideRules.MissingFields(guide, plan, insurer, provider, procedureProfession);
    }

    internal static async Task<GuideDetail?> DetailAsync(AnamnysDbContext db, Guid providerId, Guid id, CancellationToken ct)
    {
        var row = await (from g in db.TissGuides.AsNoTracking()
                         join p in db.Patients.AsNoTracking() on g.PatientId equals p.Id
                         join plan in db.PatientPlans.AsNoTracking() on g.PatientPlanId equals plan.Id
                         join i in db.Insurers.AsNoTracking() on g.InsurerId equals i.Id
                         join c in db.TussProcedures.AsNoTracking() on g.ProcedureCode equals c.Code into cs
                         from c in cs.DefaultIfEmpty()
                         where g.Id == id && g.ProviderId == providerId && p.ProviderId == providerId
                         select new { g, PatientName = p.FirstName + " " + p.LastName, plan, i, Description = c == null ? null : c.Description, Profession = c == null ? null : c.Profession })
            .SingleOrDefaultAsync(ct);
        if (row is null)
        {
            return null;
        }
        var guide = row.g;
        var provider = await db.Providers.AsNoTracking().SingleOrDefaultAsync(p => p.Id == providerId, ct);
        var prices = guide.ProcedureCode is null ? [] : await db.InsurerPrices.AsNoTracking()
            .Where(p => p.InsurerId == guide.InsurerId && p.ProviderId == providerId && p.ProcedureCode == guide.ProcedureCode)
            .ToListAsync(ct);
        var coherentPlan = row.plan.PatientId == guide.PatientId && row.plan.ProviderId == providerId ? row.plan : null;
        var coherentInsurer = coherentPlan?.InsurerId == guide.InsurerId && row.i.ProviderId == providerId ? row.i : null;
        int? authorizationBalance = null;
        if (guide.AuthorizationId is { } linkedId
            && await db.InsurerAuthorizations.AsNoTracking().Where(a => a.Id == linkedId && a.ProviderId == providerId)
                .Select(a => (int?)a.SessionsAuthorized).SingleOrDefaultAsync(ct) is { } authorized)
        {
            authorizationBalance = AuthorizationRules.Balance(authorized, await AuthorizationEndpoints.PerformedAsync(db, providerId, linkedId, ct));
        }
        var computed = guide.Status is TissGuide.Draft or TissGuide.Ready ? await GuideWarnings.ComputeAsync(db, providerId, [guide], ct) : new Dictionary<Guid, GuideWarnings.Computed>();
        var denials = (await DenialEndpoints.ViewsAsync(db, providerId, [guide.Id], ct)).GetValueOrDefault(guide.Id) ?? [];
        return new GuideDetail(
            guide.Id, guide.GuideNumber, guide.Status, guide.NoteId, guide.SessionId, guide.PatientId, row.PatientName, guide.PatientPlanId,
            new GuidePlanView(row.plan.Id, guide.Status == TissGuide.Draft ? row.plan.CardNumber : guide.CardNumber ?? row.plan.CardNumber, row.plan.PlanName, row.plan.ValidUntil), guide.InsurerId, row.i.Name,
            guide.ProcedureCode, row.Description, guide.ServiceDate, guide.DurationMinutes, guide.Quantity, guide.UnitValue, Total(guide), guide.Cid10,
            guide.AuthorizationNumber, guide.AuthorizationDate, guide.AuthorizationId, authorizationBalance, guide.BatchId, guide.ReadyAt, guide.SubmittedAt, guide.CreatedAt,
            GuideRules.PriceOn(prices, guide.ProcedureCode, guide.ServiceDate),
            GuideRules.MissingFields(guide, coherentPlan, coherentInsurer, provider, row.Profession),
            WarningsOf(computed, guide.Id), computed.GetValueOrDefault(guide.Id)?.Pending ?? 0,
            guide.ReturnedAt, denials, DenialEndpoints.PaidAmountOf(guide, denials));
    }

    internal static IReadOnlyList<GuideWarning> WarningsOf(Dictionary<Guid, GuideWarnings.Computed> computed, Guid id) =>
        computed.TryGetValue(id, out var c) ? c.Warnings : [];

    internal static decimal? Total(TissGuide g) => g.UnitValue * g.Quantity;

    private static IResult InvalidRange() => BadRequest("invalid_range", "Período inválido: datas yyyy-MM-dd, início antes do fim.");
}
