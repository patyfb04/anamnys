namespace Anamnys.Server.Data.Entities;

// A row of the official TUSS Table 38 (denial reasons), code and description exactly as published; not provider data.
public class DenialReason
{
    public string Code { get; set; } = "";
    public string Description { get; set; } = "";
    public string CheckedAgainst { get; set; } = "";
    public bool Active { get; set; } = true;
}
