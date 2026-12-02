namespace Anamnys.Server.Data.Entities;

// An insurer the provider bills (design/specs/2026-11-28-tiss-guides-design.md §2). ProviderCode is the provider's code at the
// insurer ("código na operadora"); an insurer with guides is archived, not deleted.
public class Insurer
{
    public Guid Id { get; set; }
    public Guid ProviderId { get; set; }
    public string Name { get; set; } = "";
    public string? AnsRegistry { get; set; }
    public string? ProviderCode { get; set; }
    public string? PortalUrl { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
}
