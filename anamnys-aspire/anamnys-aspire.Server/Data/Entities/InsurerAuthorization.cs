namespace Anamnys.Server.Data.Entities;

// An insurer's authorization (senha) for a patient's plan (design/specs/2026-12-02-insurer-authorizations-design.md §2): a TUSS
// code, a number of sessions and a validity. Sessions performed and the balance are never stored: they are the guides linked to
// the authorization (TissGuide.AuthorizationId), any status. The database holds the composite (…, ProviderId) foreign keys; the
// plan's patient and insurer are the row's own. The number is the insurer's: never logged or audited.
public class InsurerAuthorization
{
    public Guid Id { get; set; }
    public Guid ProviderId { get; set; }
    public Guid PatientId { get; set; }
    public Guid PatientPlanId { get; set; }
    public Guid InsurerId { get; set; }
    public string ProcedureCode { get; set; } = "";
    public string Number { get; set; } = "";
    public DateOnly AuthorizationDate { get; set; }
    public int SessionsAuthorized { get; set; }
    public DateOnly ValidFrom { get; set; }
    public DateOnly ValidUntil { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
