namespace Anamnys.Server.Data.Entities;

// A code of the TUSS catalog (ANS Tabela 22), checked by us against the ANS release in CheckedAgainst. Not provider-scoped.
public class TussProcedure
{
    public string Code { get; set; } = "";
    public string Description { get; set; } = "";
    public string Profession { get; set; } = "";
    public string TussTable { get; set; } = "";
    public int? MinDurationMinutes { get; set; }
    public string CheckedAgainst { get; set; } = "";
    public bool Active { get; set; } = true;
}
