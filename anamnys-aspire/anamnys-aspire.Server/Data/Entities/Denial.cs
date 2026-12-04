namespace Anamnys.Server.Data.Entities;

// One denied line of a returned guide (design/specs/2026-12-03-denial-history-design.md §2): a reason of the TUSS Table 38, the amount
// the insurer denied, an optional note and the appeal (none, sent, recovered, kept). ReceivedAt is the insurer statement date; ResolvedAt
// is when the appeal was recovered or kept. ReasonText stays null: descriptions come from DenialReasons. The database also holds the
// composite (GuideId, ProviderId) foreign key to TissGuides.
public class Denial
{
    public Guid Id { get; set; }
    public Guid ProviderId { get; set; }
    public Guid GuideId { get; set; }
    public string ReasonCode { get; set; } = "";
    public string? ReasonText { get; set; }
    public decimal Amount { get; set; }
    public string? Note { get; set; }
    public string AppealStatus { get; set; } = None;
    public DateOnly? AppealSentAt { get; set; }
    public decimal? RecoveredAmount { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public const string None = "none";
    public const string Sent = "sent";
    public const string Recovered = "recovered";
    public const string Kept = "kept";
}
