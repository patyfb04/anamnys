namespace Anamnys.Server.Data.Entities;

// A generated TISS batch: the XML and a zip of the guide PDFs in the private bucket. The object keys are null and
// FilesRemovedAt is set when a patient discard removed the files of a batch that also held other patients.
public class TissBatch
{
    public Guid Id { get; set; }
    public Guid ProviderId { get; set; }
    public Guid InsurerId { get; set; }
    public int BatchNumber { get; set; }
    public DateOnly PeriodFrom { get; set; }
    public DateOnly PeriodTo { get; set; }
    public string TissVersion { get; set; } = "";
    public string? XmlObjectKey { get; set; }
    public string? PdfObjectKey { get; set; }
    public string Hash { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public DateTimeOffset? FilesRemovedAt { get; set; }
}
