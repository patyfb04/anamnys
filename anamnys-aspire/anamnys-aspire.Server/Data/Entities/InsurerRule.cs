namespace Anamnys.Server.Data.Entities;

// An insurer's contract rule for one TUSS code (design/specs/2026-12-02-pre-submission-checks-design.md §2), entered by the provider.
// Every limit is optional; the checks of a guide against it are computed (Tiss/GuideChecks), never stored. The database also holds
// the composite (InsurerId, ProviderId) foreign key to Insurers. UpdatedAt is part of the fingerprint of a dismissed warning.
public class InsurerRule
{
    public Guid Id { get; set; }
    public Guid ProviderId { get; set; }
    public Guid InsurerId { get; set; }
    public string ProcedureCode { get; set; } = "";
    public int? MinDurationMinutes { get; set; }
    public int? MaxSessionsPerMonth { get; set; }
    public int? MaxSessionsPerYear { get; set; }
    public bool RequiresAuthorization { get; set; }
    public bool RequiresCid { get; set; }
    public string[]? CidPrefixes { get; set; }
    public string? RequiredDocument { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
