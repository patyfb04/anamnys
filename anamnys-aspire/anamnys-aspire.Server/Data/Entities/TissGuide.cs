namespace Anamnys.Server.Data.Entities;

// The SP/SADT guide of a signed note. The database also holds the composite (…, ProviderId) foreign keys to Notes, Patients,
// PatientPlans, Insurers and TissBatches. Status: draft, ready, submitted (F-1), paid and denied (F-22, with ReturnedAt).
public class TissGuide
{
    public Guid Id { get; set; }
    public Guid ProviderId { get; set; }
    public Guid NoteId { get; set; }
    public Guid? SessionId { get; set; }
    public Guid PatientId { get; set; }
    public Guid PatientPlanId { get; set; }
    public Guid InsurerId { get; set; }
    public Guid? AuthorizationId { get; set; }
    public string? GuideNumber { get; set; }
    public string? ProcedureCode { get; set; }
    public DateOnly ServiceDate { get; set; }
    public int? DurationMinutes { get; set; }
    public string? Cid10 { get; set; }
    public string? AuthorizationNumber { get; set; }
    // The date the insurer granted the authorization (senha); required with a senha (TISS dataAutorizacao).
    public DateOnly? AuthorizationDate { get; set; }
    // The plan's card number frozen when the guide is marked ready (null while draft): a later plan edit never changes a
    // ready, batched or submitted guide.
    public string? CardNumber { get; set; }
    public int Quantity { get; set; } = 1;
    public decimal? UnitValue { get; set; }
    public Guid? BatchId { get; set; }
    public string Status { get; set; } = Draft;
    public DateTimeOffset? ReadyAt { get; set; }
    public DateTimeOffset? SubmittedAt { get; set; }
    // The insurer statement date, set when the return is registered (status paid or denied).
    public DateOnly? ReturnedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public const string Draft = "draft";
    public const string Ready = "ready";
    public const string Submitted = "submitted";
    public const string Paid = "paid";
    public const string Denied = "denied";
}
