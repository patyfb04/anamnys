namespace Anamnys.Server.Data.Entities;

public class Provider
{
    public Guid Id { get; set; }
    public Guid ExternalSubject { get; set; }
    public string Email { get; set; } = "";
    public string Name { get; set; } = "";
    // The professional council registration (ProfessionalCouncil): type 'CRP' (Conselho Regional de Psicologia) or
    // 'CREFITO' (Conselho Regional de Fisioterapia e Terapia Ocupacional), number and state (region). Providers_Council_ck:
    // all three null or all set; Providers_CouncilType_ck limits the type. Null for providers created before
    // self-registration shipped. Registration collects the CRP fields (the providers realm's declarative user profile);
    // format-only validated so far, not checked against the councils' registries.
    public string? CouncilType { get; set; }
    public string? CouncilNumber { get; set; }
    public string? CouncilState { get; set; }
    // The state (UF acronym, Providers_CouncilUf_ck) of the council registration; TISS guides need it (dm_UF). CouncilState
    // keeps the region printed with the registration. Never derived from the region.
    public string? CouncilUf { get; set; }
    // Classificação Brasileira de Ocupações code, 6 digits (Providers_CboCode_ck); used on TISS guides.
    public string? CboCode { get; set; }
    public string Specialty { get; set; } = "MentalHealth";
    public string PreferredNoteFormat { get; set; } = "DAP";
    public string? PracticeCity { get; set; }
    // 'blocking' (default) or 'advisory'; constrained by Providers_DocumentCheckMode_ck.
    public string DocumentCheckMode { get; set; } = "blocking";
    // Age in days from which an unsigned note is listed on the compliance panel (Providers_UnsignedNoteDays_ck: >= 1).
    public int UnsignedNoteDays { get; set; } = 7;
    // Consecutive signed sessions without a record after which a repeated theme is listed as absent (Providers_AbsenceSessions_ck: 2..20).
    public int AbsenceSessions { get; set; } = 4;
    // F-72: the default price of a session in cents (Providers_DefaultSessionPrice_ck: >= 0); null = not set.
    public int? DefaultSessionPriceCents { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
