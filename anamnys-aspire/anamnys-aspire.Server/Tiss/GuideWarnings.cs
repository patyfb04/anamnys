using Anamnys.Server.Data;
using Anamnys.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Server.Tiss;

// Loads what GuideChecks needs for a set of guides (the insurer's rule per guide, the counts of the patient's other guides, the
// dismissals recorded for the guides' current fingerprints) and returns each guide's warnings with the dismissed flag set. Always
// provider-scoped; reads only.
internal static class GuideWarnings
{
    internal sealed record Computed(string Fingerprint, IReadOnlyList<GuideWarning> Warnings)
    {
        public int Pending => Warnings.Count(w => !w.Dismissed);

        public int Dismissed => Warnings.Count(w => w.Dismissed);
    }

    public static async Task<Dictionary<Guid, Computed>> ComputeAsync(
        AnamnysDbContext db, Guid providerId, IReadOnlyCollection<TissGuide> guides, CancellationToken ct)
    {
        var result = new Dictionary<Guid, Computed>();
        if (guides.Count == 0)
        {
            return result;
        }
        var insurerIds = guides.Select(g => g.InsurerId).Distinct().ToList();
        var codes = guides.Select(g => g.ProcedureCode).OfType<string>().Distinct().ToList();
        var rules = codes.Count == 0 ? new Dictionary<(Guid, string), InsurerRule>() : (await db.InsurerRules.AsNoTracking()
            .Where(r => r.ProviderId == providerId && insurerIds.Contains(r.InsurerId) && codes.Contains(r.ProcedureCode))
            .ToListAsync(ct)).ToDictionary(r => (r.InsurerId, r.ProcedureCode));
        InsurerRule? RuleOf(TissGuide g) => g.ProcedureCode is { } code ? rules.GetValueOrDefault((g.InsurerId, code)) : null;

        var counted = guides.Where(g => RuleOf(g) is { MaxSessionsPerMonth: not null } or { MaxSessionsPerYear: not null }).ToList();
        var history = new List<(Guid Id, Guid PatientId, Guid InsurerId, string Code, DateOnly Date)>();
        if (counted.Count > 0)
        {
            var patientIds = counted.Select(g => g.PatientId).Distinct().ToList();
            var countedInsurers = counted.Select(g => g.InsurerId).Distinct().ToList();
            var countedCodes = counted.Select(g => g.ProcedureCode!).Distinct().ToList();
            var from = new DateOnly(counted.Min(g => g.ServiceDate.Year), 1, 1);
            var to = new DateOnly(counted.Max(g => g.ServiceDate.Year), 12, 31);
            history = (await db.TissGuides.AsNoTracking()
                .Where(h => h.ProviderId == providerId && patientIds.Contains(h.PatientId) && countedInsurers.Contains(h.InsurerId)
                    && h.ProcedureCode != null && countedCodes.Contains(h.ProcedureCode) && h.ServiceDate >= from && h.ServiceDate <= to)
                .Select(h => new { h.Id, h.PatientId, h.InsurerId, h.ProcedureCode, h.ServiceDate })
                .ToListAsync(ct))
                .Select(h => (h.Id, h.PatientId, h.InsurerId, h.ProcedureCode!, h.ServiceDate)).ToList();
        }

        var guideIds = guides.Select(g => g.Id).ToList();
        var dismissed = (await db.DenialFlags.AsNoTracking()
            .Where(f => f.ProviderId == providerId && guideIds.Contains(f.GuideId) && f.DismissedAt != null)
            .Select(f => new { f.GuideId, f.RuleKey, f.Fingerprint })
            .ToListAsync(ct))
            .Select(f => (f.GuideId, f.RuleKey, f.Fingerprint)).ToHashSet();

        foreach (var guide in guides)
        {
            var rule = RuleOf(guide);
            var others = rule is null || guide.ProcedureCode is null ? [] : history
                .Where(h => h.Id != guide.Id && h.PatientId == guide.PatientId && h.InsurerId == guide.InsurerId && h.Code == guide.ProcedureCode)
                .ToList();
            var monthCount = others.Count(h => h.Date.Year == guide.ServiceDate.Year && h.Date.Month == guide.ServiceDate.Month);
            var yearCount = others.Count(h => h.Date.Year == guide.ServiceDate.Year);
            var fingerprint = GuideChecks.Fingerprint(guide, rule);
            var warnings = GuideChecks.Evaluate(guide, rule, monthCount, yearCount)
                .Select(w => w with { Dismissed = dismissed.Contains((guide.Id, w.RuleKey, fingerprint)) })
                .ToList();
            result[guide.Id] = new Computed(fingerprint, warnings);
        }
        return result;
    }

    // How many of the guides have at least one warning the provider dismissed.
    public static async Task<int> GuidesWithDismissedAsync(
        AnamnysDbContext db, Guid providerId, IReadOnlyCollection<TissGuide> guides, CancellationToken ct) =>
        (await ComputeAsync(db, providerId, guides, ct)).Values.Count(c => c.Dismissed > 0);
}
