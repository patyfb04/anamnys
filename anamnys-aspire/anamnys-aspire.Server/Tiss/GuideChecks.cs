using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Anamnys.Server.Data.Entities;

namespace Anamnys.Server.Tiss;

// Pure pre-submission checks of a guide against the insurer's rule for its code (design/specs/2026-12-02-pre-submission-checks-design.md
// §3), and the fingerprint of the checked inputs that ties a dismissal to them. Nothing here reads the database or stores anything.
// monthCount and yearCount are the patient's other guides with the same insurer and code in the guide's calendar month and year
// (any status, the guide itself excluded): the guide is one session beyond a limit when the others already reach it.
public static class GuideChecks
{
    public const string MinDuration = "min_duration";
    public const string MaxMonth = "max_month";
    public const string MaxYear = "max_year";
    public const string AuthorizationRequired = "authorization_required";
    public const string CidRequired = "cid_required";
    public const string CidPrefix = "cid_prefix";
    public const string DocumentRequired = "document_required";

    private static readonly IReadOnlyDictionary<string, object?> NoParams = new Dictionary<string, object?>();

    public static IReadOnlyList<GuideWarning> Evaluate(TissGuide guide, InsurerRule? rule, int monthCount, int yearCount)
    {
        var warnings = new List<GuideWarning>();
        if (rule is null)
        {
            return warnings;
        }
        if (rule.MinDurationMinutes is { } required && (guide.DurationMinutes is not { } actual || actual < required))
        {
            warnings.Add(new GuideWarning(MinDuration, new Dictionary<string, object?> { ["required"] = required, ["actual"] = guide.DurationMinutes }));
        }
        if (rule.MaxSessionsPerMonth is { } monthLimit && monthCount >= monthLimit)
        {
            warnings.Add(new GuideWarning(MaxMonth, new Dictionary<string, object?> { ["limit"] = monthLimit, ["count"] = monthCount }));
        }
        if (rule.MaxSessionsPerYear is { } yearLimit && yearCount >= yearLimit)
        {
            warnings.Add(new GuideWarning(MaxYear, new Dictionary<string, object?> { ["limit"] = yearLimit, ["count"] = yearCount }));
        }
        if (rule.RequiresAuthorization && guide.AuthorizationId is null)
        {
            warnings.Add(new GuideWarning(AuthorizationRequired, NoParams));
        }
        var cid = string.IsNullOrWhiteSpace(guide.Cid10) ? null : guide.Cid10;
        if (rule.RequiresCid && cid is null)
        {
            warnings.Add(new GuideWarning(CidRequired, NoParams));
        }
        if (rule.CidPrefixes is { Length: > 0 } prefixes && cid is not null
            && !prefixes.Any(p => cid.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
        {
            warnings.Add(new GuideWarning(CidPrefix, new Dictionary<string, object?> { ["expected"] = prefixes, ["actual"] = cid }));
        }
        if (!string.IsNullOrWhiteSpace(rule.RequiredDocument))
        {
            warnings.Add(new GuideWarning(DocumentRequired, new Dictionary<string, object?> { ["label"] = rule.RequiredDocument }));
        }
        return warnings;
    }

    // SHA-256 (hex) of the inputs the checks read: procedure, service date, duration, quantity, authorization, CID, plan and the
    // rule's last edit (to the microsecond the database keeps). A change of any of them changes the fingerprint, so a dismissal
    // recorded for the old one no longer covers the guide.
    public static string Fingerprint(TissGuide guide, InsurerRule? rule)
    {
        var canonical = string.Join('|',
            guide.ProcedureCode ?? "-",
            guide.ServiceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            guide.DurationMinutes?.ToString(CultureInfo.InvariantCulture) ?? "-",
            guide.Quantity.ToString(CultureInfo.InvariantCulture),
            guide.AuthorizationId?.ToString("N") ?? "-",
            guide.Cid10 ?? "-",
            guide.PatientPlanId.ToString("N"),
            rule is null ? "-" : (rule.UpdatedAt.UtcTicks / 10).ToString(CultureInfo.InvariantCulture));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
}
