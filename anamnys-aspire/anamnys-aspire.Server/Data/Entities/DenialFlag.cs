namespace Anamnys.Server.Data.Entities;

// A dismissed pre-submission warning of a guide (design/specs/2026-12-02-pre-submission-checks-design.md §2): the rule key and the
// fingerprint of the guide's checked inputs at the time. Warnings themselves are computed; a row exists only for a dismissal.
// Message stays null (messages are rendered from the rule key and its parameters, never stored). The database also holds the
// composite (GuideId, ProviderId) foreign key to TissGuides.
public class DenialFlag
{
    public Guid Id { get; set; }
    public Guid ProviderId { get; set; }
    public Guid GuideId { get; set; }
    public string RuleKey { get; set; } = "";
    public string? Message { get; set; }
    public string Fingerprint { get; set; } = "";
    public DateTimeOffset RaisedAt { get; set; }
    public DateTimeOffset? DismissedAt { get; set; }
}
