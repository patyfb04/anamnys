using System.Text.RegularExpressions;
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

// An insurer's rules per catalog code (design/specs/2026-12-02-pre-submission-checks-design.md §3), entered by the provider from the
// contract. PHI group (401 before anything), provider-scoped (another provider's insurer is 404), every answer no-store, audited
// insurer_rules_changed with the insurer id. PUT replaces the whole set; a rule that did not change keeps its UpdatedAt, so the
// dismissals of its guides stay valid (the fingerprint holds the rule's last edit).
public static partial class InsurerRuleEndpoints
{
    public const int MaxRules = 500;
    public const int MaxDurationMinutes = 600;
    public const int MaxSessions = 1000;
    public const int MaxPrefixes = 20;
    public const int MaxDocumentLength = 80;

    [GeneratedRegex(@"^[A-Z][0-9]{0,2}$")]
    private static partial Regex PrefixPattern();

    public static void MapInsurerRuleEndpoints(this RouteGroupBuilder phi)
    {
        var insurers = phi.MapGroup("insurers");

        insurers.MapGet("{id:guid}/rules", async (Guid id, HttpContext http, AnamnysDbContext db, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await GetAsync(http, db, providerId, id, ct)
                : Results.Unauthorized())
            .NoReadLog("settings").NoFeatureGate("read_existing");

        insurers.MapPut("{id:guid}/rules", async (Guid id, RulesRequest? body, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await SaveAsync(http, db, providerId, id, body, clock.GetUtcNow(), ct)
                : Results.Unauthorized()).RequiresFeature(FeatureKeys.Tiss);
    }

    internal static async Task<IResult> GetAsync(HttpContext http, AnamnysDbContext db, Guid providerId, Guid id, CancellationToken ct)
    {
        NoStore(http);
        if (!await db.Insurers.AnyAsync(i => i.Id == id && i.ProviderId == providerId, ct))
        {
            return Results.NotFound();
        }
        return Results.Ok(await ViewsAsync(db, providerId, id, ct));
    }

    internal static async Task<IResult> SaveAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid id, RulesRequest? body, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        if (!await db.Insurers.AnyAsync(i => i.Id == id && i.ProviderId == providerId, ct))
        {
            return Results.NotFound();
        }
        if (body?.Rules is not { } items || items.Count > MaxRules)
        {
            return InvalidRule();
        }
        var rows = new List<RuleItem>();
        foreach (var item in items)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.ProcedureCode) || Invalid(item))
            {
                return InvalidRule();
            }
            rows.Add(Normalize(item));
        }
        if (rows.GroupBy(r => r.ProcedureCode).Any(g => g.Count() > 1))
        {
            return BadRequest("duplicate_rule", "O mesmo código aparece duas vezes.");
        }
        var codes = rows.Select(r => r.ProcedureCode!).ToList();
        var known = await db.TussProcedures.AsNoTracking().Where(p => codes.Contains(p.Code))
            .Select(p => new { p.Code, p.Active, p.Profession }).ToListAsync(ct);
        if (known.Count != codes.Count)
        {
            return BadRequest("unknown_procedure", "Código fora do catálogo TUSS.");
        }
        var current = await db.InsurerRules.AsNoTracking().Where(r => r.InsurerId == id && r.ProviderId == providerId).ToListAsync(ct);
        var inactiveCodes = known.Where(k => !k.Active).Select(k => k.Code);
        if (inactiveCodes.Any(code => current.SingleOrDefault(r => r.ProcedureCode == code) is not { } kept
            || Differs(kept, rows.Single(r => r.ProcedureCode == code))))
        {
            return BadRequest("inactive_code", "Código fora do catálogo TUSS ativo.");
        }
        var owner = await db.Providers.AsNoTracking().SingleOrDefaultAsync(p => p.Id == providerId, ct);
        if (owner is not null && GuideRules.ProfessionOf(owner) is { } own && known.Any(k => k.Profession != own))
        {
            return BadRequest("invalid_procedure", "O procedimento não é da profissão do conselho do seu perfil.");
        }

        try
        {
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                var existing = await db.InsurerRules.Where(r => r.InsurerId == id && r.ProviderId == providerId).ToListAsync(ct);
                var removed = existing.Where(r => !codes.Contains(r.ProcedureCode)).ToList();
                var changed = removed.Count > 0;
                db.InsurerRules.RemoveRange(removed);
                foreach (var row in rows)
                {
                    var rule = existing.SingleOrDefault(r => r.ProcedureCode == row.ProcedureCode);
                    if (rule is null)
                    {
                        rule = new InsurerRule
                        {
                            Id = Guid.NewGuid(), ProviderId = providerId, InsurerId = id, ProcedureCode = row.ProcedureCode!, CreatedAt = now, UpdatedAt = now,
                        };
                        Apply(rule, row);
                        db.InsurerRules.Add(rule);
                        changed = true;
                    }
                    else if (Differs(rule, row))
                    {
                        Apply(rule, row);
                        rule.UpdatedAt = now;
                        changed = true;
                    }
                }
                if (changed)
                {
                    TissAudit.Add(db, providerId, TissAudit.InsurerRulesChanged, "rules", id.ToString(), now);
                }
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            });
        }
        catch (DbUpdateException e) when (IsUniqueViolation(e) || IsForeignKeyViolation(e))
        {
            db.ChangeTracker.Clear();
            return ConcurrentChange();
        }
        catch (Exception e) when (IsDeadlock(e))
        {
            db.ChangeTracker.Clear();
            return ConcurrentChange();
        }
        db.ChangeTracker.Clear();
        return Results.Ok(await ViewsAsync(db, providerId, id, ct));
    }

    private static bool Invalid(RuleItem item) =>
        item.MinDurationMinutes is { } min && (min < 1 || min > MaxDurationMinutes)
        || item.MaxSessionsPerMonth is { } month && (month < 1 || month > MaxSessions)
        || item.MaxSessionsPerYear is { } year && (year < 1 || year > MaxSessions)
        || item.RequiredDocument is { } document && document.Trim().Length > MaxDocumentLength
        || item.CidPrefixes is { } prefixes && (prefixes.Count > MaxPrefixes
            || prefixes.Any(p => p is null || !PrefixPattern().IsMatch(p.Trim().ToUpperInvariant())));

    private static RuleItem Normalize(RuleItem item)
    {
        var prefixes = item.CidPrefixes?.Select(p => p.Trim().ToUpperInvariant()).Distinct().ToList();
        return item with
        {
            ProcedureCode = item.ProcedureCode!.Trim(),
            CidPrefixes = prefixes is { Count: > 0 } ? prefixes : null,
            RequiredDocument = string.IsNullOrWhiteSpace(item.RequiredDocument) ? null : item.RequiredDocument.Trim(),
        };
    }

    private static void Apply(InsurerRule rule, RuleItem row)
    {
        rule.MinDurationMinutes = row.MinDurationMinutes;
        rule.MaxSessionsPerMonth = row.MaxSessionsPerMonth;
        rule.MaxSessionsPerYear = row.MaxSessionsPerYear;
        rule.RequiresAuthorization = row.RequiresAuthorization;
        rule.RequiresCid = row.RequiresCid;
        rule.CidPrefixes = row.CidPrefixes?.ToArray();
        rule.RequiredDocument = row.RequiredDocument;
    }

    private static bool Differs(InsurerRule rule, RuleItem row) =>
        rule.MinDurationMinutes != row.MinDurationMinutes
        || rule.MaxSessionsPerMonth != row.MaxSessionsPerMonth
        || rule.MaxSessionsPerYear != row.MaxSessionsPerYear
        || rule.RequiresAuthorization != row.RequiresAuthorization
        || rule.RequiresCid != row.RequiresCid
        || rule.RequiredDocument != row.RequiredDocument
        || !(rule.CidPrefixes ?? []).SequenceEqual(row.CidPrefixes ?? []);

    private static async Task<List<RuleView>> ViewsAsync(AnamnysDbContext db, Guid providerId, Guid id, CancellationToken ct) =>
        (await (from r in db.InsurerRules.AsNoTracking()
                join c in db.TussProcedures.AsNoTracking() on r.ProcedureCode equals c.Code
                where r.InsurerId == id && r.ProviderId == providerId
                orderby r.ProcedureCode
                select new { r, c.Description })
            .ToListAsync(ct))
        .Select(x => new RuleView(
            x.r.ProcedureCode, x.Description, x.r.MinDurationMinutes, x.r.MaxSessionsPerMonth, x.r.MaxSessionsPerYear,
            x.r.RequiresAuthorization, x.r.RequiresCid, x.r.CidPrefixes, x.r.RequiredDocument, x.r.UpdatedAt))
        .ToList();

    private static IResult InvalidRule() =>
        BadRequest("invalid_rule", "Regra inválida: duração 1 a 600 min, limites de 1 em diante, prefixos de CID como F ou F41 e documento de até 80 caracteres.");
}
