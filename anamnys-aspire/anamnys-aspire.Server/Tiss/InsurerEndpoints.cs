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

// Insurers and their price tables (design/specs/2026-11-28-tiss-guides-design.md §3). PHI group (401 before anything),
// provider-scoped (another provider's insurer is 404), every answer Cache-Control: no-store, audited insurer_changed with
// the insurer id. An insurer something points at (plans, guides, batches, authorizations) is archived, not deleted.
public static class InsurerEndpoints
{
    public const int MaxNameLength = 200;
    public const int MaxProviderCodeLength = 14;
    public const int MaxPortalUrlLength = 500;
    public const int MaxPrices = 500;

    public static void MapInsurerEndpoints(this RouteGroupBuilder phi)
    {
        var insurers = phi.MapGroup("insurers");

        insurers.MapGet("", async (HttpContext http, AnamnysDbContext db, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await ListAsync(http, db, providerId, ct)
                : Results.Unauthorized())
            .NoReadLog("settings").NoFeatureGate("read_existing");

        insurers.MapPost("", async (InsurerRequest? body, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await CreateAsync(http, db, providerId, body, clock.GetUtcNow(), ct)
                : Results.Unauthorized()).RequiresFeature(FeatureKeys.Tiss);

        insurers.MapPut("{id:guid}", async (Guid id, InsurerRequest? body, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await UpdateAsync(http, db, providerId, id, body, clock.GetUtcNow(), ct)
                : Results.Unauthorized()).RequiresFeature(FeatureKeys.Tiss);

        insurers.MapDelete("{id:guid}", async (Guid id, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await DeleteAsync(http, db, providerId, id, clock.GetUtcNow(), ct)
                : Results.Unauthorized()).NoFeatureGate("delete");

        insurers.MapPost("{id:guid}/restore", async (Guid id, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await RestoreAsync(http, db, providerId, id, clock.GetUtcNow(), ct)
                : Results.Unauthorized()).RequiresFeature(FeatureKeys.Tiss);

        insurers.MapGet("{id:guid}/prices", async (Guid id, HttpContext http, AnamnysDbContext db, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await GetPricesAsync(http, db, providerId, id, ct)
                : Results.Unauthorized())
            .NoReadLog("settings").NoFeatureGate("read_existing");

        insurers.MapPut("{id:guid}/prices", async (Guid id, PricesRequest? body, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await SavePricesAsync(http, db, providerId, id, body, clock.GetUtcNow(), ct)
                : Results.Unauthorized()).RequiresFeature(FeatureKeys.Tiss);
    }

    internal static async Task<IResult> ListAsync(HttpContext http, AnamnysDbContext db, Guid providerId, CancellationToken ct)
    {
        NoStore(http);
        var rows = await db.Insurers.AsNoTracking()
            .Where(i => i.ProviderId == providerId)
            .OrderBy(i => i.ArchivedAt != null).ThenBy(i => i.Name)
            .ToListAsync(ct);
        return Results.Ok(rows.Select(View));
    }

    internal static async Task<IResult> CreateAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, InsurerRequest? body, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        if (Validate(body) is { } invalid)
        {
            return invalid;
        }
        var name = body!.Name!.Trim();
        if (await db.Insurers.AnyAsync(i => i.ProviderId == providerId && i.Name == name, ct))
        {
            return DuplicateName();
        }
        var insurer = new Insurer { Id = Guid.NewGuid(), ProviderId = providerId };
        Apply(insurer, body);
        db.Insurers.Add(insurer);
        TissAudit.Add(db, providerId, TissAudit.InsurerChanged, "created", insurer.Id.ToString(), now);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (IsUniqueViolation(e))
        {
            db.ChangeTracker.Clear();
            return DuplicateName();
        }
        return Results.Json(View(insurer), statusCode: StatusCodes.Status201Created);
    }

    internal static async Task<IResult> UpdateAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid id, InsurerRequest? body, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        var insurer = await db.Insurers.SingleOrDefaultAsync(i => i.Id == id && i.ProviderId == providerId, ct);
        if (insurer is null)
        {
            return Results.NotFound();
        }
        if (Validate(body) is { } invalid)
        {
            return invalid;
        }
        var name = body!.Name!.Trim();
        if (await db.Insurers.AnyAsync(i => i.ProviderId == providerId && i.Name == name && i.Id != id, ct))
        {
            return DuplicateName();
        }
        Apply(insurer, body);
        TissAudit.Add(db, providerId, TissAudit.InsurerChanged, "updated", insurer.Id.ToString(), now);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (IsUniqueViolation(e))
        {
            db.ChangeTracker.Clear();
            return DuplicateName();
        }
        return Results.Ok(View(insurer));
    }

    // 204 when nothing points at the insurer (its prices go with it); otherwise 200 with the archived insurer.
    internal static async Task<IResult> DeleteAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid id, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        var insurer = await db.Insurers.SingleOrDefaultAsync(i => i.Id == id && i.ProviderId == providerId, ct);
        if (insurer is null)
        {
            return Results.NotFound();
        }
        var inUse = await db.PatientPlans.AnyAsync(p => p.InsurerId == id && p.ProviderId == providerId, ct)
            || await db.TissGuides.AnyAsync(g => g.InsurerId == id && g.ProviderId == providerId, ct)
            || await db.TissBatches.AnyAsync(b => b.InsurerId == id && b.ProviderId == providerId, ct);
        if (!inUse)
        {
            db.Insurers.Remove(insurer);
            TissAudit.Add(db, providerId, TissAudit.InsurerChanged, "deleted", id.ToString(), now);
            try
            {
                await db.SaveChangesAsync(ct);
                return Results.NoContent();
            }
            catch (DbUpdateException e) when (IsForeignKeyViolation(e))
            {
                // Another row (an authorization, or a plan added meanwhile) points at it: archive instead.
                db.ChangeTracker.Clear();
                insurer = await db.Insurers.SingleAsync(i => i.Id == id && i.ProviderId == providerId, ct);
            }
        }
        if (insurer.ArchivedAt is null)
        {
            insurer.ArchivedAt = now;
            TissAudit.Add(db, providerId, TissAudit.InsurerChanged, "archived", id.ToString(), now);
            await db.SaveChangesAsync(ct);
        }
        return Results.Ok(View(insurer));
    }

    internal static async Task<IResult> RestoreAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid id, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        var insurer = await db.Insurers.SingleOrDefaultAsync(i => i.Id == id && i.ProviderId == providerId, ct);
        if (insurer is null)
        {
            return Results.NotFound();
        }
        if (insurer.ArchivedAt is not null)
        {
            insurer.ArchivedAt = null;
            TissAudit.Add(db, providerId, TissAudit.InsurerChanged, "restored", id.ToString(), now);
            await db.SaveChangesAsync(ct);
        }
        return Results.Ok(View(insurer));
    }

    internal static async Task<IResult> GetPricesAsync(HttpContext http, AnamnysDbContext db, Guid providerId, Guid id, CancellationToken ct)
    {
        NoStore(http);
        if (!await db.Insurers.AnyAsync(i => i.Id == id && i.ProviderId == providerId, ct))
        {
            return Results.NotFound();
        }
        return Results.Ok(await PricesAsync(db, providerId, id, ct));
    }

    // Replaces the whole price table of the insurer. Guides keep the value they were given.
    internal static async Task<IResult> SavePricesAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid id, PricesRequest? body, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        if (!await db.Insurers.AnyAsync(i => i.Id == id && i.ProviderId == providerId, ct))
        {
            return Results.NotFound();
        }
        if (body?.Prices is not { } items || items.Count > MaxPrices)
        {
            return BadRequest("invalid_price", "Tabela de preços inválida.");
        }
        var rows = new List<(string Code, decimal Value, DateOnly From)>();
        foreach (var item in items)
        {
            if (item?.ProcedureCode is not { } code || item.UnitValue is not { } value || item.ValidFrom is not { } from || !IsMoney(value))
            {
                return BadRequest("invalid_price", "Informe código, valor positivo (até 2 casas) e data de início em cada linha.");
            }
            rows.Add((code.Trim(), value, from));
        }
        if (rows.GroupBy(r => (r.Code, r.From)).Any(g => g.Count() > 1))
        {
            return BadRequest("duplicate_price", "O mesmo código aparece duas vezes com a mesma data de início.");
        }
        var codes = rows.Select(r => r.Code).Distinct().ToList();
        var known = await db.TussProcedures.AsNoTracking().Where(p => codes.Contains(p.Code)).Select(p => new { p.Code, p.Active }).ToListAsync(ct);
        if (known.Count != codes.Count)
        {
            return BadRequest("unknown_procedure", "Código fora do catálogo TUSS.");
        }
        if (known.Any(k => !k.Active))
        {
            return BadRequest("inactive_code", "Código fora do catálogo TUSS ativo.");
        }

        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.InsurerPrices.Where(p => p.InsurerId == id && p.ProviderId == providerId).ExecuteDeleteAsync(ct);
            db.InsurerPrices.AddRange(rows.Select(r => new InsurerPrice
            {
                Id = Guid.NewGuid(), ProviderId = providerId, InsurerId = id, ProcedureCode = r.Code, UnitValue = r.Value, ValidFrom = r.From,
            }));
            TissAudit.Add(db, providerId, TissAudit.InsurerChanged, "prices", id.ToString(), now);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        });
        return Results.Ok(await PricesAsync(db, providerId, id, ct));
    }

    private static async Task<List<PriceView>> PricesAsync(AnamnysDbContext db, Guid providerId, Guid id, CancellationToken ct) =>
        await (from p in db.InsurerPrices.AsNoTracking()
               join c in db.TussProcedures.AsNoTracking() on p.ProcedureCode equals c.Code
               where p.InsurerId == id && p.ProviderId == providerId
               orderby p.ProcedureCode, p.ValidFrom
               select new PriceView(p.ProcedureCode, c.Description, p.UnitValue, p.ValidFrom))
            .ToListAsync(ct);

    private static IResult? Validate(InsurerRequest? body)
    {
        var name = body?.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength)
        {
            return BadRequest("invalid_name", "Informe o nome do convênio (até 200 caracteres).");
        }
        var ans = Blank(body!.AnsRegistry);
        if (ans is not null && !(ans.Length == 6 && ans.All(char.IsAsciiDigit)))
        {
            return BadRequest("invalid_ans_registry", "O registro ANS tem 6 dígitos.");
        }
        var code = Blank(body.ProviderCode);
        if (code is not null && code.Length > MaxProviderCodeLength)
        {
            return BadRequest("invalid_provider_code", "O código na operadora tem até 14 caracteres.");
        }
        var url = Blank(body.PortalUrl);
        if (url is not null && (url.Length > MaxPortalUrlLength
            || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")))
        {
            return BadRequest("invalid_portal_url", "Endereço do portal inválido.");
        }
        return null;
    }

    private static void Apply(Insurer insurer, InsurerRequest body)
    {
        insurer.Name = body.Name!.Trim();
        insurer.AnsRegistry = Blank(body.AnsRegistry);
        insurer.ProviderCode = Blank(body.ProviderCode);
        insurer.PortalUrl = Blank(body.PortalUrl);
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static IResult DuplicateName() => Conflict("duplicate_name", "Já existe um convênio com esse nome.");

    private static InsurerView View(Insurer i) => new(i.Id, i.Name, i.AnsRegistry, i.ProviderCode, i.PortalUrl, i.ArchivedAt);
}
