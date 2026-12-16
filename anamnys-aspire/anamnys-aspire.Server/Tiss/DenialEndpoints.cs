using System.Globalization;
using System.Text;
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

// Denial history (design/specs/2026-12-03-denial-history-design.md §3). The insurer's return of a submitted guide is registered by hand:
// paid, or denied lines with a reason of the TUSS Table 38. The guide row is locked (SELECT ... FOR UPDATE, the same lock as the guide
// edits and the batch) for every return and appeal write; PHI group, provider-scoped (a foreign guide or denial is 404), no-store, audited
// with ids and codes only (never a note or an amount).
public static class DenialEndpoints
{
    public const int DefaultReasonLimit = 20;
    public const int MaxReasonLimit = 50;
    public const int MaxPendingAppeals = 500;

    public static void MapDenialEndpoints(this RouteGroupBuilder phi)
    {
        phi.MapPost("tiss-guides/{id:guid}/return", async (
            Guid id, ReturnRequest? body, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await ReturnAsync(http, db, providerId, id, body, clock.GetUtcNow(), ct)
                : Results.Unauthorized()).RequiresFeature(FeatureKeys.Tiss);

        phi.MapDelete("tiss-guides/{id:guid}/return", async (Guid id, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await RevertAsync(http, db, providerId, id, clock.GetUtcNow(), ct)
                : Results.Unauthorized()).NoFeatureGate("delete");

        phi.MapPut("denials/{id:guid}/appeal", async (
            Guid id, AppealRequest? body, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await AppealAsync(http, db, providerId, id, body, clock.GetUtcNow(), ct)
                : Results.Unauthorized()).RequiresFeature(FeatureKeys.Tiss);

        phi.MapGet("denial-reasons", async (string? q, int? limit, HttpContext http, AnamnysDbContext db, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is not null
                ? await ReasonsAsync(http, db, q, limit, ct)
                : Results.Unauthorized())
            .NoReadLog("catalog").NoFeatureGate("read_existing");

        phi.MapGet("denials/report", async (
            string? from, string? to, Guid? insurerId, string? procedureCode, HttpContext http, AnamnysDbContext db, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await ReportAsync(http, db, providerId, from, to, insurerId, procedureCode, ct)
                : Results.Unauthorized())
            .NoReadLog("list").NoFeatureGate("read_existing");
    }

    internal static async Task<IResult> ReturnAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid id, ReturnRequest? body, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        try
        {
            return await GuideEndpoints.LockedAsync(db, providerId, id, guide => ApplyReturnAsync(db, providerId, guide, body, now, ct), ct);
        }
        catch (Exception e) when (IsDeadlock(e))
        {
            db.ChangeTracker.Clear();
            return ConcurrentChange();
        }
    }

    internal static async Task<IResult> RevertAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid id, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        try
        {
            return await GuideEndpoints.LockedAsync(db, providerId, id, guide => ApplyRevertAsync(db, providerId, guide, now, ct), ct);
        }
        catch (Exception e) when (IsDeadlock(e))
        {
            db.ChangeTracker.Clear();
            return ConcurrentChange();
        }
    }

    // The guide is locked and read. Order of the refusals: not a returnable guide, appeal started, no value, then the body.
    private static async Task<IResult?> ApplyReturnAsync(
        AnamnysDbContext db, Guid providerId, TissGuide guide, ReturnRequest? body, DateTimeOffset now, CancellationToken ct)
    {
        var registered = guide.ReturnedAt is not null;
        if (guide.Status != TissGuide.Submitted && !(registered && guide.Status is TissGuide.Paid or TissGuide.Denied))
        {
            return Conflict("not_submitted", "Só uma guia enviada ao convênio recebe o retorno.");
        }
        var previous = await db.Denials.Where(d => d.GuideId == guide.Id && d.ProviderId == providerId).ToListAsync(ct);
        if (previous.Any(d => d.AppealStatus != Denial.None))
        {
            return Conflict("appeal_in_progress", "Um recurso já foi iniciado; o retorno não pode mais ser alterado.");
        }
        if (GuideEndpoints.Total(guide) is not { } total || total <= 0)
        {
            return Conflict("no_value", "A guia não tem valor; informe o valor antes de registrar o retorno.");
        }
        if (body is null)
        {
            return BadRequest("invalid_body", "Dados do retorno ausentes.");
        }
        var today = AvailabilityTime.LocalDate(now, AvailabilityTime.Provider);
        if (body.ReturnedAt is not { } returnedAt || returnedAt > today || returnedAt < guide.ServiceDate)
        {
            return BadRequest("invalid_returned_at", "Informe a data do demonstrativo (não futura, não anterior ao atendimento).");
        }
        if (body.Outcome is not ("paid" or "denied"))
        {
            return BadRequest("invalid_outcome", "Resultado inválido: paid ou denied.");
        }
        var lines = body.Denials ?? [];
        if (lines.Count > DenialRules.MaxLines)
        {
            return BadRequest("too_many_denials", $"No máximo {DenialRules.MaxLines} glosas por guia.");
        }
        var parsed = new List<(string Code, decimal Amount, string? Note)>();
        foreach (var line in lines)
        {
            var code = line?.ReasonCode?.Trim();
            if (line is null || line.Amount is not { } amount)
            {
                return BadRequest("invalid_amount", "Cada glosa precisa de um valor positivo com até 2 casas decimais.");
            }
            if (string.IsNullOrEmpty(code))
            {
                return BadRequest("invalid_reason", "Escolha o motivo da glosa na Tabela 38 do TUSS.");
            }
            if (!IsMoney(amount))
            {
                return BadRequest("invalid_amount", "Cada glosa precisa de um valor positivo com até 2 casas decimais.");
            }
            var note = string.IsNullOrWhiteSpace(line.Note) ? null : line.Note.Trim();
            if (note is { Length: > DenialRules.MaxNoteLength })
            {
                return BadRequest("invalid_note", $"A observação tem até {DenialRules.MaxNoteLength} caracteres.");
            }
            parsed.Add((code, amount, note));
        }
        var codes = parsed.Select(p => p.Code).Distinct().ToList();
        var known = codes.Count == 0 ? [] : await db.DenialReasons.AsNoTracking().Where(r => r.Active && codes.Contains(r.Code)).Select(r => r.Code).ToListAsync(ct);
        if (codes.Except(known).Any())
        {
            return BadRequest("invalid_reason", "Motivo fora da Tabela 38 do TUSS.");
        }
        var sum = parsed.Sum(p => p.Amount);
        if (sum > total)
        {
            return BadRequest("amount_exceeds_value", "A soma das glosas passa do valor da guia.");
        }
        if (body.Outcome == "denied" && parsed.Count == 0)
        {
            return BadRequest("denials_required", "Uma guia glosada precisa de ao menos uma glosa.");
        }
        if (body.Outcome == "paid" && sum >= total)
        {
            return BadRequest("outcome_mismatch", "Glosas somando o valor da guia: o resultado é glosada, não paga.");
        }

        db.Denials.RemoveRange(previous);
        var receivedAt = new DateTimeOffset(returnedAt.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        for (var i = 0; i < parsed.Count; i++)
        {
            db.Denials.Add(new Denial
            {
                Id = Guid.NewGuid(), ProviderId = providerId, GuideId = guide.Id, ReasonCode = parsed[i].Code, Amount = parsed[i].Amount,
                Note = parsed[i].Note, AppealStatus = Denial.None, ReceivedAt = receivedAt, CreatedAt = now.AddTicks(i),
            });
        }
        guide.Status = DenialRules.StatusFor(total, sum);
        guide.ReturnedAt = returnedAt;
        TissAudit.Add(
            db, providerId, TissAudit.GuideReturnRegistered, registered ? "replaced" : "registered",
            $"{guide.Id} {guide.Status}{(codes.Count > 0 ? " " + string.Join(",", codes.Order(StringComparer.Ordinal)) : "")}", now, guide.NoteId);
        await db.SaveChangesAsync(ct);
        return null;
    }

    private static async Task<IResult?> ApplyRevertAsync(AnamnysDbContext db, Guid providerId, TissGuide guide, DateTimeOffset now, CancellationToken ct)
    {
        if (guide.ReturnedAt is null || guide.Status is not (TissGuide.Paid or TissGuide.Denied))
        {
            return Conflict("not_returned", "A guia não tem retorno registrado.");
        }
        var previous = await db.Denials.Where(d => d.GuideId == guide.Id && d.ProviderId == providerId).ToListAsync(ct);
        if (previous.Any(d => d.AppealStatus != Denial.None))
        {
            return Conflict("appeal_in_progress", "Um recurso já foi iniciado; o retorno não pode mais ser alterado.");
        }
        db.Denials.RemoveRange(previous);
        guide.Status = TissGuide.Submitted;
        guide.ReturnedAt = null;
        TissAudit.Add(db, providerId, TissAudit.GuideReturnRegistered, "reverted", $"{guide.Id} {guide.Status}", now, guide.NoteId);
        await db.SaveChangesAsync(ct);
        return null;
    }

    // The denial's guide is found first (a foreign or unknown denial is 404), then locked like every guide write; the denial is read
    // again under the lock, so a return replaced meanwhile is seen. Answers the guide's detail.
    internal static async Task<IResult> AppealAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, Guid denialId, AppealRequest? body, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        var guideId = await db.Denials.AsNoTracking().Where(d => d.Id == denialId && d.ProviderId == providerId)
            .Select(d => (Guid?)d.GuideId).SingleOrDefaultAsync(ct);
        if (guideId is not { } id)
        {
            return Results.NotFound();
        }
        try
        {
            return await GuideEndpoints.LockedAsync(db, providerId, id, guide => ApplyAppealAsync(db, providerId, guide, denialId, body, now, ct), ct);
        }
        catch (Exception e) when (IsDeadlock(e))
        {
            db.ChangeTracker.Clear();
            return ConcurrentChange();
        }
    }

    private static async Task<IResult?> ApplyAppealAsync(
        AnamnysDbContext db, Guid providerId, TissGuide guide, Guid denialId, AppealRequest? body, DateTimeOffset now, CancellationToken ct)
    {
        var denial = await db.Denials.SingleOrDefaultAsync(d => d.Id == denialId && d.GuideId == guide.Id && d.ProviderId == providerId, ct);
        if (denial is null)
        {
            return Results.NotFound();
        }
        if (body?.Status is not ("none" or "sent" or "recovered" or "kept"))
        {
            return BadRequest("invalid_status", "Situação do recurso inválida: sent, recovered, kept ou none.");
        }
        var from = denial.AppealStatus;
        if (!DenialRules.CanMove(from, body.Status))
        {
            return Conflict("invalid_transition", "Essa mudança não é permitida: enviar, depois recuperar ou manter; só o envio pode ser desfeito.");
        }
        switch (body.Status)
        {
            case Denial.Sent:
                var today = AvailabilityTime.LocalDate(now, AvailabilityTime.Provider);
                var sentAt = body.SentAt ?? today;
                if (sentAt > today || (guide.ReturnedAt is { } returned && sentAt < returned))
                {
                    return BadRequest("invalid_sent_at", "A data do recurso não pode ser futura nem anterior ao retorno.");
                }
                denial.AppealSentAt = sentAt;
                break;
            case Denial.Recovered:
                if (body.RecoveredAmount is not { } recovered || !IsMoney(recovered) || recovered > denial.Amount)
                {
                    return BadRequest("invalid_recovered_amount", "Informe o valor recuperado: positivo, com até 2 casas decimais e não maior que a glosa.");
                }
                denial.RecoveredAmount = recovered;
                denial.ResolvedAt = now;
                break;
            case Denial.Kept:
                denial.ResolvedAt = now;
                break;
            default:
                denial.AppealSentAt = null;
                break;
        }
        denial.AppealStatus = body.Status;
        TissAudit.Add(
            db, providerId, TissAudit.DenialAppealChanged, $"{from}>{body.Status}", $"{denial.Id} {guide.Id} {denial.ReasonCode}", now, guide.NoteId);
        await db.SaveChangesAsync(ct);
        return null;
    }

    internal static async Task<IResult> ReasonsAsync(HttpContext http, AnamnysDbContext db, string? q, int? limit, CancellationToken ct)
    {
        NoStore(http);
        var take = limit ?? DefaultReasonLimit;
        if (take is < 1 or > MaxReasonLimit)
        {
            return BadRequest("invalid_limit", $"O limite vai de 1 a {MaxReasonLimit}.");
        }
        var all = await db.DenialReasons.AsNoTracking().Where(r => r.Active).ToListAsync(ct);
        var term = Normalize(q ?? "");
        var matches = all
            .Select(r => new { r, Code = r.Code, Text = Normalize(r.Description) })
            .Where(x => term.Length == 0 || x.Code.StartsWith(term, StringComparison.Ordinal) || x.Text.Contains(term, StringComparison.Ordinal))
            .OrderBy(x => term.Length > 0 && x.Code == term ? 0 : 1)
            .ThenBy(x => term.Length > 0 && x.Code.StartsWith(term, StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(x => x.Code.Length)
            .ThenBy(x => x.Code, StringComparer.Ordinal)
            .Take(take)
            .Select(x => new DenialReasonView(x.r.Code, x.r.Description))
            .ToList();
        return Results.Ok(matches);
    }

    // Lower case without accents, so "numero" finds "NÚMERO".
    private static string Normalize(string text)
    {
        var sb = new StringBuilder();
        foreach (var ch in text.Trim().Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }
        return sb.ToString();
    }

    // Period by the guide's return date; a guide not yet returned counts by its submission date (local date), so sentAmount covers
    // every submitted, paid and denied guide of the period. Percentages are 0 to 100 with two decimals.
    internal static async Task<IResult> ReportAsync(
        HttpContext http, AnamnysDbContext db, Guid providerId, string? from, string? to, Guid? insurerId, string? procedureCode, CancellationToken ct)
    {
        NoStore(http);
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
        var code = string.IsNullOrWhiteSpace(procedureCode) ? null : procedureCode.Trim();

        var sentRows = await db.TissGuides.AsNoTracking()
            .Where(g => g.ProviderId == providerId && (g.Status == TissGuide.Submitted || g.Status == TissGuide.Paid || g.Status == TissGuide.Denied)
                        && (insurerId == null || g.InsurerId == insurerId) && (code == null || g.ProcedureCode == code))
            .Select(g => new { g.InsurerId, g.UnitValue, g.Quantity, g.ReturnedAt, g.SubmittedAt, g.ServiceDate })
            .ToListAsync(ct);
        var sent = sentRows
            .Where(g => InPeriod(g.ReturnedAt ?? (g.SubmittedAt is { } at ? AvailabilityTime.LocalDate(at, AvailabilityTime.Provider) : g.ServiceDate), fromDate, toDate))
            .GroupBy(g => g.InsurerId)
            .ToDictionary(g => g.Key, g => g.Sum(x => (x.UnitValue ?? 0m) * x.Quantity));

        var denials = await (from d in db.Denials.AsNoTracking()
                             join g in db.TissGuides.AsNoTracking() on d.GuideId equals g.Id
                             join p in db.Patients.AsNoTracking() on g.PatientId equals p.Id
                             where d.ProviderId == providerId && g.ProviderId == providerId && p.ProviderId == providerId && g.ReturnedAt != null
                                   && (insurerId == null || g.InsurerId == insurerId) && (code == null || g.ProcedureCode == code)
                                   && (fromDate == null || g.ReturnedAt >= fromDate) && (toDate == null || g.ReturnedAt <= toDate)
                             select new
                             {
                                 d.Id, d.GuideId, d.ReasonCode, d.Amount, d.AppealStatus, d.AppealSentAt, d.RecoveredAmount, d.CreatedAt,
                                 g.InsurerId, g.GuideNumber, g.PatientId, g.ServiceDate, ReturnedAt = g.ReturnedAt!.Value,
                                 PatientName = p.FirstName + " " + p.LastName,
                             }).ToListAsync(ct);

        var reasonCodes = denials.Select(d => d.ReasonCode).Distinct().ToList();
        var descriptions = reasonCodes.Count == 0 ? [] : await db.DenialReasons.AsNoTracking()
            .Where(r => reasonCodes.Contains(r.Code)).ToDictionaryAsync(r => r.Code, r => r.Description, ct);
        var insurerIds = sent.Keys.Concat(denials.Select(d => d.InsurerId)).Distinct().ToList();
        var names = insurerIds.Count == 0 ? [] : await db.Insurers.AsNoTracking()
            .Where(i => i.ProviderId == providerId && insurerIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => i.Name, ct);

        var top = denials.GroupBy(d => d.ReasonCode)
            .Select(g =>
            {
                var denied = g.Sum(x => x.Amount);
                var recovered = g.Sum(x => x.RecoveredAmount ?? 0m);
                return new ReasonReportRow(g.Key, descriptions.GetValueOrDefault(g.Key) ?? g.Key, g.Count(), denied, recovered, DenialRules.Percent(recovered, denied));
            })
            .OrderByDescending(r => r.Count).ThenByDescending(r => r.AmountDenied).ThenBy(r => r.Code, StringComparer.Ordinal)
            .ToList();
        var deniedByInsurer = denials.GroupBy(d => d.InsurerId).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));
        var byInsurer = insurerIds
            .Select(id =>
            {
                var sentAmount = sent.GetValueOrDefault(id);
                var deniedAmount = deniedByInsurer.GetValueOrDefault(id);
                return new InsurerReportRow(id, names.GetValueOrDefault(id) ?? "", sentAmount, deniedAmount, DenialRules.Percent(deniedAmount, sentAmount));
            })
            .OrderByDescending(r => r.DeniedAmount).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.InsurerId)
            .ToList();
        var pending = denials.Where(d => d.AppealStatus is Denial.None or Denial.Sent)
            .OrderBy(d => d.ReturnedAt).ThenBy(d => d.GuideId).ThenBy(d => d.CreatedAt).ThenBy(d => d.Id)
            .Take(MaxPendingAppeals)
            .Select(d => new PendingAppealRow(
                d.Id, d.GuideId, d.GuideNumber, d.PatientId, d.PatientName, d.InsurerId, names.GetValueOrDefault(d.InsurerId) ?? "", d.ServiceDate,
                d.ReturnedAt, d.ReasonCode, descriptions.GetValueOrDefault(d.ReasonCode) ?? d.ReasonCode, d.Amount, d.AppealStatus, d.AppealSentAt))
            .ToList();
        return Results.Ok(new DenialReport(top, byInsurer, pending));
    }

    private static bool InPeriod(DateOnly date, DateOnly? from, DateOnly? to) => (from is null || date >= from) && (to is null || date <= to);

    private static IResult InvalidRange() => BadRequest("invalid_range", "Período inválido: datas yyyy-MM-dd, início antes do fim.");

    // The denials of the guides as the guide detail and list show them, with the reason's description from the catalog.
    internal static async Task<Dictionary<Guid, IReadOnlyList<DenialView>>> ViewsAsync(
        AnamnysDbContext db, Guid providerId, IReadOnlyCollection<Guid> guideIds, CancellationToken ct)
    {
        if (guideIds.Count == 0)
        {
            return [];
        }
        var rows = await (from d in db.Denials.AsNoTracking()
                          join r in db.DenialReasons.AsNoTracking() on d.ReasonCode equals r.Code
                          where d.ProviderId == providerId && guideIds.Contains(d.GuideId)
                          orderby d.CreatedAt, d.Id
                          select new { d, r.Description }).ToListAsync(ct);
        return rows.GroupBy(x => x.d.GuideId).ToDictionary(
            g => g.Key,
            g => (IReadOnlyList<DenialView>)g.Select(x => new DenialView(
                x.d.Id, x.d.ReasonCode, x.Description, x.d.Amount, x.d.Note, x.d.AppealStatus, x.d.AppealSentAt, x.d.RecoveredAmount, x.d.ResolvedAt,
                x.d.ReceivedAt)).ToList());
    }

    internal static decimal? PaidAmountOf(TissGuide guide, IReadOnlyList<DenialView>? denials) =>
        guide.ReturnedAt is null || GuideEndpoints.Total(guide) is not { } total ? null : DenialRules.PaidAmount(total, denials?.Sum(d => d.Amount) ?? 0m);
}
