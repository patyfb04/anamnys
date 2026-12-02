namespace Anamnys.Server.Data.Entities;

// What an insurer pays the provider for a catalog procedure, from a date (the price valid on a guide's service date).
public class InsurerPrice
{
    public Guid Id { get; set; }
    public Guid ProviderId { get; set; }
    public Guid InsurerId { get; set; }
    public string ProcedureCode { get; set; } = "";
    public decimal UnitValue { get; set; }
    public DateOnly ValidFrom { get; set; }
}
