namespace Anamnys.Server.Data.Entities;

// One row per actor, patient, item read and 15-minute window (design/specs/2026-12-06-phi-read-logging-design.md §3): At is
// the first read of the window, LastAt the last, Count how many. Ids, kinds, counts and times only, never content. Staff rows
// (break-glass) keep Scope, TicketRef and AuthorizedAt; for provider reads Scope holds the resource.
public class AccessLog
{
    public Guid Id { get; set; }
    public Guid ProviderId { get; set; }
    public string ActorType { get; set; } = "";
    public string Actor { get; set; } = "";
    public string Scope { get; set; } = "";
    public string? TicketRef { get; set; }
    public DateTimeOffset? AuthorizedAt { get; set; }
    public DateTimeOffset At { get; set; }
    public Guid? PatientId { get; set; }
    public string Resource { get; set; } = "record";
    public Guid? ResourceId { get; set; }
    public DateTimeOffset WindowStart { get; set; }
    public int Count { get; set; } = 1;
    public DateTimeOffset LastAt { get; set; }
}
