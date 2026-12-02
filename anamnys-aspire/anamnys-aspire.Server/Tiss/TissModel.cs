namespace Anamnys.Server.Tiss;

// The TISS version this build emits and validates against, in one place (design/specs/2026-11-28-tiss-guides-design.md §1):
// communication component 4.03.00, whose official schema files are committed under Tiss/Schemas/4.03.00.
public static class TissStandard
{
    public const string Version = "4.03.00";
    public const string Namespace = "http://www.ans.gov.br/padroes/tiss/schemas";
    public const string SignatureNamespace = "http://www.w3.org/2000/09/xmldsig#";

    // Most SP/SADT guides one "loteGuias" may carry (ctm_guiaLote: guiaSP-SADT maxOccurs="100").
    public const int MaxGuidesPerBatch = 100;
}

// One problem that stops a batch: where (an XML path such as
// "mensagemTISS/prestadorParaOperadora/loteGuias/guiasTISS/guiaSP-SADT[2]/dadosBeneficiario/numeroCarteira") and what, never
// the offending value.
public sealed record TissError(string Path, string Message);

// Everything one batch message says, already in the formats the schema wants (codes from the TISS domain tables). The builder
// and the PDF read only this, so the XML and the printed guides never disagree.
public sealed record TissBatchData(
    string BatchNumber,
    DateTime RegisteredAt,
    TissContractor Provider,
    TissPayer Insurer,
    IReadOnlyList<TissGuideData> Guides);

// The provider as contractor (requesting and executing) and as professional.
// CouncilCode: domain table 26 (dm_conselhoProfissional, "09" CRP, "05" CREFITO); UfCode: dm_UF (IBGE code, "35" for SP).
public sealed record TissContractor(
    string ProviderCode,
    string Name,
    string CouncilCode,
    string CouncilLabel,
    string CouncilNumber,
    string UfCode,
    string UfAcronym,
    string Cbo);

public sealed record TissPayer(string AnsRegistry, string Name);

// One SP/SADT guide with one executed procedure. PatientName is printed on the PDF (field 10 of the paper guide) and never
// written to the XML (the 4.03.00 schema has no beneficiary name). AuthorizationDate is set exactly when AuthorizationNumber
// is. CareType: domain table 50 ("03" outras terapias, "04" consulta); ConsultationType: domain table 52 ("1" primeira,
// "2" seguimento), only with "04". Regime: dm_regimeAtendimento ("01" ambulatorial, "02" domiciliar, "05" telessaúde).
public sealed record TissGuideData(
    string GuideNumber,
    string CardNumber,
    string PatientName,
    string? AuthorizationNumber,
    DateOnly? AuthorizationDate,
    DateOnly ServiceDate,
    string CareType,
    string? ConsultationType,
    string Regime,
    string TussTable,
    string ProcedureCode,
    string ProcedureDescription,
    int Quantity,
    decimal UnitValue)
{
    public decimal Total => UnitValue * Quantity;
}

// A built batch message: the text, the bytes as stored (ISO-8859-1, the encoding the TISS hash is defined over) and the
// epilogue hash it carries.
public sealed record TissXml(string Xml, byte[] Bytes, string Hash);

// One ready guide as the database holds it, with what the batch reads around it: the plan (for the coherence and expiry
// checks; the card comes from the guide's snapshot), the catalog row of its code, the patient's name (PDF only) and the
// modality of its session ("online" means telessaúde), if any, and whether the patient has an earlier guide with this
// provider and insurer (a consultation is then "seguimento", else "primeira").
public sealed record GuideSource(
    Anamnys.Server.Data.Entities.TissGuide Guide,
    Anamnys.Server.Data.Entities.PatientPlan? Plan,
    Anamnys.Server.Data.Entities.TussProcedure? Procedure,
    string PatientName,
    string? SessionModality,
    bool HasEarlierGuide = false);
