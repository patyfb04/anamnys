namespace Anamnys.Server.Data.Entities;

// A plan version (design/specs/2026-12-13-plan-entitlements-design.md §3): essencial, profissional or completo. A version with
// subscribers is never edited; a content change is a new row (Version + 1) and the old one is set inactive. The price ids
// arrive with checkout (F-52).
public class Plan
{
    public Guid Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public int Version { get; set; } = 1;
    public bool Active { get; set; } = true;
    public string? MonthlyPriceId { get; set; }
    public string? AnnualPriceId { get; set; }
}
