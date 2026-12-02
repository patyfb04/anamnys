using Anamnys.Server.Availability;
using Anamnys.Server.Data.Entities;
using Anamnys.Server.Profile;

namespace Anamnys.Server.Tiss;

// Pure rules of the SP/SADT guide (design/specs/2026-11-28-tiss-guides-design.md §3): the catalog profession of a provider,
// the suggested procedure, the price valid on a date, the service date and duration from the session, and the fields a
// guide still misses before it can be marked ready.
public static class GuideRules
{
    public const string Psychology = "psychology";
    public const string Physiotherapy = "physiotherapy";

    // The code suggested when no catalog code states a minimum duration that fits (Tabela 22 states none today, see
    // design/tuss/2026-11-28-tuss-check.md): an individual psychotherapy session. Physiotherapy has none (the kinds differ).
    public static readonly IReadOnlyDictionary<string, string> DefaultProcedure = new Dictionary<string, string>
    {
        [Psychology] = "50000470",

    };

    // Missing-field codes, in the order "Marcar como pronta" lists them.
    public const string Card = "card";
    public const string InsurerCode = "insurer_code";
    public const string InsurerAns = "insurer_ans";
    public const string Procedure = "procedure";
    public const string ProcedureProfession = "procedure_profession";
    public const string Value = "value";
    public const string Council = "council";
    public const string CouncilUf = "council_uf";
    public const string Cbo = "cbo";
    public const string ServiceDateField = "service_date";
    public const string AuthorizationDate = "authorization_date";
    public const string PlanExpired = "plan_expired";
    public const string InsurerArchived = "insurer_archived";

    public static bool IsProfession(string? value) => value is Psychology or Physiotherapy;

    // The council decides (CREFITO: physiotherapy, CRP: psychology); without a council, the provider's specialty.
    public static string? ProfessionOf(Provider provider) => provider.CouncilType switch
    {
        ProfessionalCouncil.Crefito => Physiotherapy,
        ProfessionalCouncil.Crp => Psychology,
        _ => provider.Specialty switch
        {
            "PhysicalTherapy" => Physiotherapy,
            "MentalHealth" => Psychology,
            _ => null,
        },
    };

    // The most specific active code of the profession: the one with the longest minimum duration the session reaches; else
    // psychology's default; else nothing (the provider picks the code on the guide).
    public static string? SuggestProcedure(IEnumerable<TussProcedure> catalog, string? profession, int? durationMinutes)
    {
        if (profession is null)
        {
            return null;
        }
        var active = catalog.Where(c => c.Active && c.Profession == profession).OrderBy(c => c.Code, StringComparer.Ordinal).ToList();
        if (durationMinutes is { } minutes)
        {
            var fitting = active
                .Where(c => c.MinDurationMinutes is { } min && min <= minutes)
                .OrderByDescending(c => c.MinDurationMinutes)
                .FirstOrDefault();
            if (fitting is not null)
            {
                return fitting.Code;
            }
        }
        if (DefaultProcedure.TryGetValue(profession, out var preferred) && active.Any(c => c.Code == preferred))
        {
            return preferred;
        }
        return null;
    }

    // The unit value valid on the date: the row of that code with the latest ValidFrom on or before it.
    public static decimal? PriceOn(IEnumerable<InsurerPrice> prices, string? procedureCode, DateOnly date) =>
        procedureCode is null
            ? null
            : prices.Where(p => p.ProcedureCode == procedureCode && p.ValidFrom <= date)
                .OrderByDescending(p => p.ValidFrom)
                .Select(p => (decimal?)p.UnitValue)
                .FirstOrDefault();

    // The practice-calendar date the session took place (actual start, else scheduled start), else the note's creation.
    public static DateOnly ServiceDate(Session? session, DateTimeOffset noteCreatedAt) =>
        AvailabilityTime.LocalDate(session?.ActualStart ?? session?.ScheduledStart ?? noteCreatedAt, AvailabilityTime.Provider);

    // Minutes actually spent (rounded), else the scheduled length; null without a session.
    public static int? DurationMinutes(Session? session)
    {
        if (session?.ActualStart is { } start && session.ActualEnd is { } end && end > start)
        {
            return Math.Max(1, (int)Math.Round((end - start).TotalMinutes, MidpointRounding.AwayFromZero));
        }
        return session?.ScheduledMinutes is > 0 ? session.ScheduledMinutes : null;
    }

    public static IReadOnlyList<string> MissingFields(
        TissGuide guide, PatientPlan? plan, Insurer? insurer, Provider? provider, string? procedureProfession = null)
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(plan?.CardNumber))
        {
            missing.Add(Card);
        }
        if (string.IsNullOrWhiteSpace(insurer?.ProviderCode))
        {
            missing.Add(InsurerCode);
        }
        if (insurer?.AnsRegistry is not { Length: 6 } ans || !ans.All(char.IsAsciiDigit))
        {
            missing.Add(InsurerAns);
        }
        if (string.IsNullOrWhiteSpace(guide.ProcedureCode))
        {
            missing.Add(Procedure);
        }
        // The catalog row of the code belongs to a profession; it must be the provider's (the council decides).
        else if (procedureProfession is not null && provider is not null
                 && ProfessionOf(provider) is { } own && own != procedureProfession)
        {
            missing.Add(ProcedureProfession);
        }
        if (guide.UnitValue is not > 0)
        {
            missing.Add(Value);
        }
        if (provider is null || !ProfessionalCouncil.IsComplete(provider))
        {
            missing.Add(Council);
        }
        // The guide carries the council state (dm_UF), never the region.
        if (!ProfessionalCouncil.IsUf(provider?.CouncilUf))
        {
            missing.Add(CouncilUf);
        }
        // Only codes the TISS schema accepts (dm_CBOS); an older stored code outside the offered list counts as missing.
        if (!ProfessionalCouncil.IsTissCbo(provider?.CboCode))
        {
            missing.Add(Cbo);
        }
        if (guide.ServiceDate == default)
        {
            missing.Add(ServiceDateField);
        }
        // A senha goes to the insurer with the date it was granted (TISS ct_autorizacaoSADT/dataAutorizacao).
        if (!string.IsNullOrWhiteSpace(guide.AuthorizationNumber) && guide.AuthorizationDate is null)
        {
            missing.Add(AuthorizationDate);
        }
        if (plan?.ValidUntil is { } validUntil && validUntil < guide.ServiceDate)
        {
            missing.Add(PlanExpired);
        }
        if (insurer?.ArchivedAt is not null)
        {
            missing.Add(InsurerArchived);
        }
        return missing;
    }
}
