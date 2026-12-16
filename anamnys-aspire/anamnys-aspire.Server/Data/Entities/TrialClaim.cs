namespace Anamnys.Server.Data.Entities;

// One free trial per council registration (design/specs/2026-12-13-plan-entitlements-design.md §3), whatever the e-mail:
// TrialClaims_Council_key is unique on (CouncilType, CouncilNumber, CouncilState), stored trimmed and upper-cased.
public class TrialClaim
{
    public Guid Id { get; set; }
    public string CouncilType { get; set; } = "";
    public string CouncilNumber { get; set; } = "";
    public string CouncilState { get; set; } = "";
    public Guid ProviderId { get; set; }
    public DateTimeOffset ClaimedAt { get; set; }
}
