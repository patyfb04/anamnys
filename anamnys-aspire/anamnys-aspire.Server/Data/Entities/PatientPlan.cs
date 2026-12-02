namespace Anamnys.Server.Data.Entities;

// A patient's health plan at an insurer; at most one is primary. The card number is personal data: never logged or audited.
public class PatientPlan
{
    public Guid Id { get; set; }
    public Guid ProviderId { get; set; }
    public Guid PatientId { get; set; }
    public Guid InsurerId { get; set; }
    public string CardNumber { get; set; } = "";
    public string? PlanName { get; set; }
    public DateOnly? ValidUntil { get; set; }
    public bool IsPrimary { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
