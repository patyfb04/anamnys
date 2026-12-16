namespace Anamnys.Server.Billing;

// design/specs/2026-12-13-plan-entitlements-design.md §1, §4. Billing is off by default: every provider has every key and
// nothing is charged. When switched on, EnabledAt is required: providers that existed before it get a 14-day trial counted
// from it.
public sealed class BillingOptions
{
    public const string Section = "Billing";

    public bool Enabled { get; set; }
    public DateTimeOffset? EnabledAt { get; set; }
}
