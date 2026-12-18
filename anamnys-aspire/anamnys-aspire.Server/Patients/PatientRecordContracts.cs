using System.Text.RegularExpressions;
using Anamnys.Server.Finance;
using Anamnys.Server.Profile;

namespace Anamnys.Server.Patients;

// See design/specs/2026-10-01-patient-records-design.md §4. Each request validates itself;
// item inputs take a key prefix so the create request can report "diagnoses[1].description".

public sealed record CreatePatientRequest(
    string? FirstName,
    string? LastName,
    string? ContactEmail,
    DateOnly? DateOfBirth,
    DiagnosisInput[]? Diagnoses,
    MedicationInput[]? Medications,
    string[]? TreatmentObjectives,
    int? SessionPriceCents = null,
    string? Cpf = null,
    string? PayerName = null,
    string? PayerCpf = null)
{
    public const int MaxItems = 50;

    public Dictionary<string, string[]> Validate(DateOnly today)
    {
        var errors = new Dictionary<string, string[]>();
        PatientRules.ValidateBasics(errors, FirstName, LastName, ContactEmail, DateOfBirth, today);
        FinanceRules.ValidatePrice(errors, "sessionPriceCents", SessionPriceCents);
        PatientRules.ValidateReceiptData(errors, Cpf, PayerName, PayerCpf);

        ValidateList(errors, "diagnoses", Diagnoses, (item, prefix) => item.Validate(errors, prefix, today));
        ValidateList(errors, "medications", Medications, (item, prefix) => item.Validate(errors, prefix, today));
        ValidateList(errors, "treatmentObjectives", TreatmentObjectives,
            (item, prefix) => PatientRules.RequireText(errors, prefix.TrimEnd('.'), item, PatientRules.MaxItemText));

        return errors;
    }

    private static void ValidateList<T>(Dictionary<string, string[]> errors, string key, T[]? items, Action<T, string> validateItem)
    {
        if (items is null)
        {
            return;
        }
        if (items.Length > MaxItems)
        {
            errors[key] = [$"Informe no máximo {MaxItems} itens."];
            return;
        }
        for (var i = 0; i < items.Length; i++)
        {
            validateItem(items[i], $"{key}[{i}].");
        }
    }
}

// SessionPriceCents (F-72): whole replacement like the other fields, so null clears the patient's own price (the default applies).
public sealed record UpdatePatientRequest(
    string? FirstName, string? LastName, string? ContactEmail, DateOnly? DateOfBirth, int? SessionPriceCents = null,
    string? Cpf = null, string? PayerName = null, string? PayerCpf = null)
{
    public Dictionary<string, string[]> Validate(DateOnly today)
    {
        var errors = new Dictionary<string, string[]>();
        PatientRules.ValidateBasics(errors, FirstName, LastName, ContactEmail, DateOfBirth, today);
        FinanceRules.ValidatePrice(errors, "sessionPriceCents", SessionPriceCents);
        PatientRules.ValidateReceiptData(errors, Cpf, PayerName, PayerCpf);
        return errors;
    }
}

public sealed record DiagnosisInput(string? Description, string? IcdCode, DateOnly? ResolvedOn)
{
    public Dictionary<string, string[]> Validate(DateOnly today)
    {
        var errors = new Dictionary<string, string[]>();
        Validate(errors, "", today);
        return errors;
    }

    internal void Validate(Dictionary<string, string[]> errors, string prefix, DateOnly today)
    {
        PatientRules.RequireText(errors, prefix + "description", Description, PatientRules.MaxItemText);
        PatientRules.MaxLength(errors, prefix + "icdCode", IcdCode, 10);
        if (ResolvedOn > today)
        {
            errors[prefix + "resolvedOn"] = ["A data não pode estar no futuro."];
        }
    }
}

public sealed record MedicationInput(string? Drug, string? Dose, string? Posology, DateOnly? StartedOn, DateOnly? EndedOn)
{
    public Dictionary<string, string[]> Validate(DateOnly today)
    {
        var errors = new Dictionary<string, string[]>();
        Validate(errors, "", today);
        return errors;
    }

    internal void Validate(Dictionary<string, string[]> errors, string prefix, DateOnly today)
    {
        PatientRules.RequireText(errors, prefix + "drug", Drug, PatientRules.MaxItemText);
        PatientRules.MaxLength(errors, prefix + "dose", Dose, 200);
        PatientRules.MaxLength(errors, prefix + "posology", Posology, 200);

        if (StartedOn is not { } started)
        {
            errors[prefix + "startedOn"] = ["Informe a data de início."];
        }
        else if (started > today)
        {
            errors[prefix + "startedOn"] = ["A data não pode estar no futuro."];
        }

        if (EndedOn is { } ended && (ended > today || ended < StartedOn))
        {
            errors[prefix + "endedOn"] = ["O término deve ser entre o início e hoje."];
        }
    }
}

// TermId (F-14): the theme the objective is followed by, an active term of the active vocabulary (checked by
// PatientRecords.ObjectiveTermAcceptedAsync); null leaves the objective without a theme.
public sealed record ObjectiveInput(string? Description, Guid? TermId = null)
{
    public Dictionary<string, string[]> Validate()
    {
        var errors = new Dictionary<string, string[]>();
        PatientRules.RequireText(errors, "description", Description, PatientRules.MaxItemText);
        return errors;
    }
}

public sealed record CreatedResponse(Guid Id);

// Conflict: the patient is archived (read-only record).
public sealed record ObjectiveResult(RecordOutcome Outcome, Guid? Id = null);

public sealed record PatientDetailResponse(
    Guid Id,
    string FirstName,
    string LastName,
    DateOnly? DateOfBirth,
    string? ContactEmail,
    string? PortalEmail,
    string? Phone,
    bool HasPortalAccount,
    DateTimeOffset? ArchivedAt,
    DateTimeOffset? LastVisit,
    DateTimeOffset? NextAppointmentAt,
    string NoteStatus,
    bool CanDelete,
    IReadOnlyList<DiagnosisItem> Diagnoses,
    IReadOnlyList<MedicationItem> Medications,
    IReadOnlyList<ObjectiveItem> Objectives,
    IReadOnlyList<NoteSummary> RecentNotes,
    string PortalStatus,
    DateTimeOffset? InvitationSentAt,
    DateTimeOffset? InvitationExpiresAt,
    int? SessionPriceCents,
    string? Cpf = null,
    string? PayerName = null,
    string? PayerCpf = null);

public sealed record DiagnosisItem(Guid Id, string Description, string? IcdCode, DateTimeOffset RecordedAt, DateOnly? ResolvedOn);

public sealed record MedicationItem(Guid Id, string Drug, string? Dose, string? Posology, DateOnly StartedOn, DateOnly? EndedOn);

public sealed record ObjectiveItem(Guid Id, string Description, DateTimeOffset CreatedAt, Guid? TermId = null, string? TermLabel = null);

public sealed record NoteSummary(Guid Id, string Status, string Format, DateTimeOffset CreatedAt, DateTimeOffset? SignedAt);

internal static partial class PatientRules
{
    public const int MaxItemText = 500;
    private static readonly DateOnly EarliestBirth = new(1900, 1, 1);

    public static void ValidateBasics(
        Dictionary<string, string[]> errors, string? firstName, string? lastName, string? contactEmail, DateOnly? dateOfBirth, DateOnly today)
    {
        ProfileText.RequireName(errors, "firstName", firstName);
        ProfileText.RequireName(errors, "lastName", lastName);
        RequireEmail(errors, "contactEmail", contactEmail);

        if (dateOfBirth is not { } dob)
        {
            errors["dateOfBirth"] = ["Informe a data de nascimento."];
        }
        else if (dob > today || dob < EarliestBirth)
        {
            errors["dateOfBirth"] = ["Informe uma data de nascimento válida."];
        }
    }

    // F-69: the CPF and the payer (name and CPF both set or both empty); a blank value counts as empty.
    public const int MaxPayerName = 200;

    public static void ValidateReceiptData(Dictionary<string, string[]> errors, string? cpf, string? payerName, string? payerCpf)
    {
        if (ProfileText.Clean(cpf) is { } own && !Cpf.IsValid(own))
        {
            errors["cpf"] = [Cpf.InvalidMessage];
        }
        var name = ProfileText.Clean(payerName);
        var payer = ProfileText.Clean(payerCpf);
        if (name is { Length: > MaxPayerName })
        {
            errors["payerName"] = [$"Use no máximo {MaxPayerName} caracteres."];
        }
        if (payer is not null && !Cpf.IsValid(payer))
        {
            errors["payerCpf"] = [Cpf.InvalidMessage];
        }
        else if ((name is null) != (payer is null))
        {
            errors[name is null ? "payerName" : "payerCpf"] = [name is null ? "Informe o nome de quem paga." : "Informe o CPF de quem paga."];
        }
    }

    public static void RequireText(Dictionary<string, string[]> errors, string key, string? value, int max)
    {
        var cleaned = ProfileText.Clean(value);
        if (cleaned is null)
        {
            errors[key] = ["Campo obrigatório."];
        }
        else if (cleaned.Length > max)
        {
            errors[key] = [$"Use no máximo {max} caracteres."];
        }
    }

    public static void MaxLength(Dictionary<string, string[]> errors, string key, string? value, int max)
    {
        if (ProfileText.Clean(value) is { } cleaned && cleaned.Length > max)
        {
            errors[key] = [$"Use no máximo {max} caracteres."];
        }
    }

    // Shape check only (one @, a dotted domain, no spaces): deliverability is proven by the
    // first notice, not here. 254 is the SMTP path limit.
    public static void RequireEmail(Dictionary<string, string[]> errors, string key, string? value)
    {
        var cleaned = ProfileText.Clean(value);
        if (cleaned is null)
        {
            errors[key] = ["Informe o e-mail."];
        }
        else if (cleaned.Length > 254 || !EmailPattern().IsMatch(cleaned))
        {
            errors[key] = ["Informe um e-mail válido."];
        }
    }

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s.]+$")]
    private static partial Regex EmailPattern();
}
