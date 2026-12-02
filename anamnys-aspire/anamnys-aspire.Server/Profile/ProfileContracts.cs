using System.Text.RegularExpressions;

namespace Anamnys.Server.Profile;

public sealed record ProviderProfileResponse(
    string Email, string Name, string? CouncilType, string? CouncilNumber, string? CouncilState, string? CboCode, string? PracticeCity,
    string? CouncilUf);

public sealed record PatientProfileResponse(
    string? Email, string FirstName, string LastName, string? Phone, DateOnly? DateOfBirth);

// Email is deliberately absent from both update requests: it is the Keycloak login and
// changes only through the UPDATE_EMAIL action (see the account self-service spec §4).
// Limits mirror the realms' declarative user profile config where one exists there.
public sealed record UpdateProviderProfileRequest(
    string? Name, string? CouncilType, string? CouncilNumber, string? CouncilState, string? CboCode, string? PracticeCity = null,
    string? CouncilUf = null)
{
    // The council state as stored: an upper-cased UF acronym, or null.
    public string? CleanCouncilUf => ProfileText.Clean(CouncilUf)?.ToUpperInvariant();

    public Dictionary<string, string[]> Validate()
    {
        var errors = new Dictionary<string, string[]>();
        ProfileText.RequireName(errors, "name", Name);

        var councilType = ProfileText.Clean(CouncilType);
        var councilNumber = ProfileText.Clean(CouncilNumber);
        var councilState = ProfileText.Clean(CouncilState);
        var label = ProfessionalCouncil.CouncilLabel(councilType);
        if (councilType is not null && !ProfessionalCouncil.IsKnown(councilType))
        {
            errors["councilType"] = ["Conselho inválido: use CRP ou CREFITO."];
        }
        if (councilNumber is not null && councilNumber.Length > 20)
        {
            errors["councilNumber"] = [$"O número do {label} pode ter no máximo 20 caracteres."];
        }
        if (councilState is not null && councilState.Length > 10)
        {
            errors["councilState"] = [$"A região do {label} pode ter no máximo 10 caracteres."];
        }

        if (CleanCouncilUf is { } uf && !ProfessionalCouncil.IsUf(uf))
        {
            errors["councilUf"] = ["UF inválida: use a sigla do estado (ex.: SP)."];
        }

        var cbo = ProfileText.Clean(CboCode);
        if (cbo is not null && !ProfessionalCouncil.IsCbo(cbo))
        {
            errors["cboCode"] = ["O CBO deve ter 6 dígitos."];
        }
        else if (cbo is not null && ProfessionalCouncil.IsKnown(councilType) && !ProfessionalCouncil.IsCboOf(councilType, cbo))
        {
            errors["cboCode"] = [$"Escolha um CBO da lista do {label}."];
        }

        if (ProfileText.Clean(PracticeCity) is { Length: > 120 })
        {
            errors["practiceCity"] = ["A cidade pode ter no máximo 120 caracteres."];
        }

        // Providers_Council_ck: type, number and state all set or all null.
        var anySet = councilType is not null || councilNumber is not null || councilState is not null;
        if (anySet)
        {
            if (councilType is null)
            {
                errors.TryAdd("councilType", ["Informe o conselho (CRP ou CREFITO)."]);
            }
            if (councilNumber is null)
            {
                errors.TryAdd("councilNumber", [$"Informe o número do {label}."]);
            }
            if (councilState is null)
            {
                errors.TryAdd("councilState", [$"Informe a região do {label}."]);
            }
        }

        return errors;
    }
}

public sealed record UpdatePatientProfileRequest(
    string? FirstName, string? LastName, string? Phone, DateOnly? DateOfBirth)
{
    public Dictionary<string, string[]> Validate(DateOnly today)
    {
        var errors = new Dictionary<string, string[]>();
        ProfileText.RequireName(errors, "firstName", FirstName);
        ProfileText.RequireName(errors, "lastName", LastName);

        var phone = ProfileText.Clean(Phone);
        if (phone is not null && (phone.Length > 30 || !ProfileText.PhonePattern().IsMatch(phone)))
        {
            errors["phone"] = ["Use até 30 caracteres: números, espaços e + ( ) -."];
        }

        if (DateOfBirth is { } dateOfBirth && dateOfBirth > today)
        {
            errors["dateOfBirth"] = ["A data de nascimento não pode estar no futuro."];
        }

        return errors;
    }
}

public static partial class ProfileText
{
    public static string? Clean(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    public static void RequireName(Dictionary<string, string[]> errors, string key, string? value)
    {
        var cleaned = Clean(value);
        if (cleaned is null)
        {
            errors[key] = ["Campo obrigatório."];
        }
        else if (cleaned.Length > 255)
        {
            errors[key] = ["Use no máximo 255 caracteres."];
        }
    }

    [GeneratedRegex(@"^[0-9+()\- ]+$")]
    public static partial Regex PhonePattern();
}
