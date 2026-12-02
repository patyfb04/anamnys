using Anamnys.Server.Data.Entities;

namespace Anamnys.Server.Profile;

// The provider's professional council (design/specs/2026-11-28-tiss-guides-design.md §2-3): CRP for a psychologist,
// CREFITO for a physiotherapist. A signed note or document keeps the registration it was signed with (SignedByCrp):
// "number/state" for a CRP, exactly as before the generalisation, and "<COUNCIL> number/state" for any other council,
// so a signed record keeps naming its council whatever the profile says later.
public static class ProfessionalCouncil
{
    public const string Crp = "CRP";
    public const string Crefito = "CREFITO";

    // design/migrations/2026-11-28-tiss-guides.sql cites the official CBO table these come from.
    public const string PsychologistCbo = "251510";
    public const string PhysiotherapistCbo = "223605";

    public static bool IsKnown(string? type) => type is Crp or Crefito;

    public static string CouncilLabel(string? type) => type == Crefito ? Crefito : Crp;

    // Every part filled (not blank): what signing a document and sending a consent term require.
    public static bool IsComplete(string? type, string? number, string? state) =>
        IsKnown(type) && !string.IsNullOrWhiteSpace(number) && !string.IsNullOrWhiteSpace(state);

    public static bool IsComplete(Provider provider) =>
        IsComplete(provider.CouncilType, provider.CouncilNumber, provider.CouncilState);

    // The registration as a signed record stores it; null without a council.
    public static string? Registration(string? type, string? number, string? state) =>
        !IsKnown(type) || number is null || state is null ? null
        : type == Crp ? $"{number}/{state}"
        : $"{type} {number}/{state}";

    public static string? Registration(Provider provider) =>
        Registration(provider.CouncilType, provider.CouncilNumber, provider.CouncilState);

    // A stored registration split into its council acronym and its number/state.
    public static (string Label, string Number) Split(string registration) =>
        registration.StartsWith(Crefito + " ", StringComparison.Ordinal)
            ? (Crefito, registration[(Crefito.Length + 1)..])
            : (Crp, registration);

    // "CRP 12345/06", "CREFITO 123456-F/3"; "CRP não informado" for an empty registration.
    public static string Display(string registration)
    {
        if (registration.Length == 0)
        {
            return "CRP não informado";
        }
        var (label, number) = Split(registration);
        return $"{label} {number}";
    }

    public static string? DefaultCbo(string? specialty) => specialty switch
    {
        "MentalHealth" => PsychologistCbo,
        "PhysicalTherapy" => PhysiotherapistCbo,
        _ => null,
    };

    // The 27 state acronyms (Providers_CouncilUf_ck): the state of the council registration, as a TISS guide needs it.
    public static readonly IReadOnlySet<string> Ufs = new HashSet<string>(StringComparer.Ordinal)
    {
        "AC", "AL", "AP", "AM", "BA", "CE", "DF", "ES", "GO", "MA", "MT", "MS", "MG", "PA", "PB", "PR", "PE", "PI", "RJ", "RN", "RS",
        "RO", "RR", "SC", "SP", "SE", "TO",
    };

    public static bool IsUf(string? value) => value is not null && Ufs.Contains(value);

    public static bool IsCbo(string? code) => code is { Length: 6 } && code.All(char.IsAsciiDigit);

    public sealed record CboOption(string Code, string Name);

    // The short list of CBO codes offered per council (official CBO table, same source as the migration), limited to codes the
    // TISS 4.03.00 schema accepts on a guide (dm_CBOS in Tiss/Schemas/4.03.00/tissSimpleTypesV4_03_00.xsd): 251505, 251515,
    // 251520, 251525, 251530, 251535 and 251540 are real CBO psychologist codes but are not in dm_CBOS, so they are not offered.
    private static readonly CboOption[] CrpCbos =
    [
        new("251510", "Psicólogo clínico"), new("251545", "Neuropsicólogo"),
    ];

    private static readonly CboOption[] CrefitoCbos =
    [
        new("223605", "Fisioterapeuta geral"), new("223625", "Fisioterapeuta respiratória"), new("223630", "Fisioterapeuta neurofuncional"),
        new("223635", "Fisioterapeuta traumato-ortopédica funcional"), new("223655", "Fisioterapeuta esportivo"),
        new("223660", "Fisioterapeuta do trabalho"),
    ];

    public static IReadOnlyList<CboOption> CboOptions(string? type) => type == Crefito ? CrefitoCbos : CrpCbos;

    public static string DefaultCboFor(string? type) => type == Crefito ? PhysiotherapistCbo : PsychologistCbo;

    public static bool IsCboOf(string? type, string? code) => CboOptions(type).Any(o => o.Code == code);

    // A code a TISS guide can carry: one of the offered codes of either council (all of them are in dm_CBOS).
    public static bool IsTissCbo(string? code) => CrpCbos.Concat(CrefitoCbos).Any(o => o.Code == code);

    // The CBO to store after a profile save: the requested one; else the profession's default when the council changed
    // (or none was stored yet); else the stored one, so a request without a CBO never clears it.
    public static string? ResolveCbo(string? previousType, string? newType, string? requested, string? current) =>
        requested
        ?? (newType is not null && (newType != previousType || current is null) ? DefaultCboFor(newType) : current);
}
