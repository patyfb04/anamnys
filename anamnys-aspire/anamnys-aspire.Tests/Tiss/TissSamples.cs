using Anamnys.Server.Data.Entities;
using Anamnys.Server.Tiss;

namespace Anamnys.Tests.Tiss;

// Fixed batch inputs for the golden files and the builder tests: one psychologist (CRP, SP) and one physiotherapist
// (CREFITO, RJ, an authorization and an online session).
internal static class TissSamples
{
    public static readonly DateTime RegisteredAt = new(2026, 11, 10, 12, 0, 0);

    public static TissBatchData Psychology() => new(
        "1",
        RegisteredAt,
        new TissContractor("PREST01", "Dra. Teste", "09", "CRP", "123456", "35", "SP", "251510"),
        new TissPayer("123456", "Unimed"),
        [
            new TissGuideData("1", "0001234567890", "Ana Silva", null, null, new DateOnly(2026, 11, 9), "03", null, "01", "22", "50000470",
                "Sessão de psicoterapia individual por psicólogo", 1, 150m),
        ]);

    public static TissBatchData Physiotherapy() => new(
        "7",
        RegisteredAt,
        new TissContractor("FISIO-778", "Dr. João Fisio", "05", "CREFITO", "12345-F", "33", "RJ", "223605"),
        new TissPayer("654321", "Amil"),
        [
            new TissGuideData("41", "998877665544", "Bruno Costa", "AUT123", new DateOnly(2026, 10, 28), new DateOnly(2026, 11, 3), "03", null, "05", "22", "50000160",
                "Atendimento fisioterapêutico ambulatorial ao paciente com disfunção decorrente de alterações do sistema músculo-esquelético",
                2, 87.5m),
            new TissGuideData("42", "998877665544", "Bruno Costa", null, null, new DateOnly(2026, 11, 5), "03", null, "02", "22", "50000268",
                "Atendimento fisioterapêutico domiciliar ao paciente com disfunção decorrente de alterações do sistema músculo-esquelético",
                1, 120m),
        ]);

    // Entities as the database keeps them, for the mapping from guides to batch data.
    public static Provider Provider(string councilType = "CRP", string? uf = "SP", string? cbo = "251510") => new()
    {
        Id = Guid.NewGuid(),
        Name = "Dra. Teste",
        CouncilType = councilType,
        CouncilNumber = "123456",
        CouncilState = "06",
        CouncilUf = uf,
        CboCode = cbo,
        Specialty = councilType == "CRP" ? "MentalHealth" : "PhysicalTherapy",
    };

    public static Insurer Insurer(Guid providerId, string? ans = "123456", string? code = "PREST01") => new()
    {
        Id = Guid.NewGuid(),
        ProviderId = providerId,
        Name = "Unimed",
        AnsRegistry = ans,
        ProviderCode = code,
    };

    public static PatientPlan Plan(Insurer insurer, Guid patientId) => new()
    {
        Id = Guid.NewGuid(),
        ProviderId = insurer.ProviderId,
        PatientId = patientId,
        InsurerId = insurer.Id,
        CardNumber = "LIVE-CARD-0000",
        IsPrimary = true,
    };

    public static TissGuide Guide(PatientPlan plan, string number = "1", string? card = "0001234567890", string? code = "50000470",
        decimal? value = 150m, int quantity = 1, string? authorization = null, string? cid = "F41.1", DateOnly? authorizationDate = null) => new()
    {
        Id = Guid.NewGuid(),
        ProviderId = plan.ProviderId,
        NoteId = Guid.NewGuid(),
        PatientId = plan.PatientId,
        PatientPlanId = plan.Id,
        InsurerId = plan.InsurerId,
        GuideNumber = number,
        ProcedureCode = code,
        ServiceDate = new DateOnly(2026, 11, 9),
        DurationMinutes = 50,
        Cid10 = cid,
        AuthorizationNumber = authorization,
        AuthorizationDate = authorizationDate,
        CardNumber = card,
        Quantity = quantity,
        UnitValue = value,
        Status = TissGuide.Ready,
    };

    public static TussProcedure Procedure(
        string code = "50000470", string description = "Sessão de psicoterapia individual por psicólogo", string profession = "psychology") => new()
    {
        Code = code,
        Description = description,
        Profession = profession,
        TussTable = "22",
        CheckedAgainst = "202609",
        Active = true,
    };
}
