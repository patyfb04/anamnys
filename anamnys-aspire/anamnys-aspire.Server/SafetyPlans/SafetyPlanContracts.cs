using System.Globalization;
using Anamnys.Server.Data.Entities;

namespace Anamnys.Server.SafetyPlans;

// Wire contract of design/specs/2026-12-12-safety-plan-design.md §4 (JSON camelCase). reviewOn is "yyyy-MM-dd"; instants
// carry their offset.

public sealed record SafetyPlanView(
    Guid Id, int Version, string Status, string WarningSigns, string CopingStrategies, IReadOnlyList<SafetyPlanContact> Contacts,
    string MeansRestriction, string? ReviewOn, DateTimeOffset? SignedAt, string? SignedByName, string? SignedByCrp,
    DateTimeOffset? SupersededAt, bool ReviewOverdue);

public sealed record SafetyPlanHistoryItem(Guid Id, int Version, DateTimeOffset? SignedAt, DateTimeOffset? SupersededAt);

// current: the signed version; draft: the version being edited; history: the superseded versions, newest first.
public sealed record SafetyPlanOverview(SafetyPlanView? Current, SafetyPlanView? Draft, IReadOnlyList<SafetyPlanHistoryItem> History);

public sealed record SafetyPlanContactInput(string? Name, string? Phone, string? Note);

public sealed record SaveSafetyPlanRequest(
    string? WarningSigns, string? CopingStrategies, IReadOnlyList<SafetyPlanContactInput?>? Contacts, string? MeansRestriction,
    string? ReviewOn)
{
    public const int MaxSectionLength = 4000;
    public const int MaxContacts = 20;
    public const int MaxContactFieldLength = 200;

    // Keys: warningSigns, copingStrategies, meansRestriction, contacts, reviewOn.
    public Dictionary<string, string[]> Validate()
    {
        var errors = new Dictionary<string, string[]>();
        Section(errors, "warningSigns", WarningSigns);
        Section(errors, "copingStrategies", CopingStrategies);
        Section(errors, "meansRestriction", MeansRestriction);
        var contacts = Contacts ?? [];
        if (contacts.Count > MaxContacts)
        {
            errors["contacts"] = [$"Inclua no máximo {MaxContacts} contatos."];
        }
        else if (contacts.Any(c => string.IsNullOrWhiteSpace(c?.Name)))
        {
            errors["contacts"] = ["Informe o nome de cada contato."];
        }
        else if (contacts.Any(c => Longer(c!.Name) || Longer(c.Phone) || Longer(c.Note)))
        {
            errors["contacts"] = [$"Use no máximo {MaxContactFieldLength} caracteres em cada campo do contato."];
        }
        if (ReviewOn is not null && ReviewOn.Length > 0 && ParsedReviewOn() is null)
        {
            errors["reviewOn"] = ["Data de revisão inválida (yyyy-MM-dd)."];
        }
        return errors;
    }

    public DateOnly? ParsedReviewOn() =>
        DateOnly.TryParseExact(ReviewOn, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    public List<SafetyPlanContact> ContactList() =>
        (Contacts ?? []).OfType<SafetyPlanContactInput>()
            .Select(c => new SafetyPlanContact(c.Name!.Trim(), Blank(c.Phone), Blank(c.Note)))
            .ToList();

    private static void Section(Dictionary<string, string[]> errors, string key, string? value)
    {
        if ((value?.Length ?? 0) > MaxSectionLength)
        {
            errors[key] = [$"Use no máximo {MaxSectionLength} caracteres."];
        }
    }

    private static bool Longer(string? value) => (value?.Trim().Length ?? 0) > MaxContactFieldLength;

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public enum SafetyPlanOutcome
{
    Ok,
    NotFound,
    Archived,
    DraftExists,
    NoDraft,
    Invalid,
}

public sealed record SafetyPlanResult(SafetyPlanOutcome Outcome, SafetyPlanView? Plan = null, IReadOnlyDictionary<string, string[]>? Errors = null);

public sealed record SafetyPlanFile(byte[] Pdf, string FileName);
