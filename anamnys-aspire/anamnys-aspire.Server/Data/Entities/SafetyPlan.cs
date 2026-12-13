namespace Anamnys.Server.Data.Entities;

// One version of a patient's safety plan (design/specs/2026-12-12-safety-plan-design.md §2): a draft is edited, signing
// locks it, signing the next version supersedes it. At most one draft and one signed per patient (SafetyPlans_OneDraft_key,
// SafetyPlans_OneSigned_key). Only the SafetyPlans module and the account export (signed versions) read it.
public class SafetyPlan
{
    public Guid Id { get; set; }
    public Guid ProviderId { get; set; }
    public Guid PatientId { get; set; }
    public int Version { get; set; }
    public string Status { get; set; } = SafetyPlanStatus.Draft;
    public string WarningSigns { get; set; } = "";
    public string CopingStrategies { get; set; } = "";
    public List<SafetyPlanContact> Contacts { get; set; } = [];
    public string MeansRestriction { get; set; } = "";
    public DateOnly? ReviewOn { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? SignedAt { get; set; }
    public string? SignedByName { get; set; }
    public string? SignedByCrp { get; set; }
    public DateTimeOffset? SupersededAt { get; set; }
}

// Stored in SafetyPlans.Contacts as { name, phone, note }.
public sealed record SafetyPlanContact(string Name, string? Phone, string? Note);

public static class SafetyPlanStatus
{
    public const string Draft = "draft";
    public const string Signed = "signed";
    public const string Superseded = "superseded";
}
