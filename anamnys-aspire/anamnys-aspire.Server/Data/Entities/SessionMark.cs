namespace Anamnys.Server.Data.Entities;

// A moment the provider marked during a session recording (design/specs/2026-11-27-instrumented-room-design.md §2). AtMs is
// the audio buffered when the mark was taken; ExcerptRefId is the transcript passage resolved after transcription (null in
// silence or before it). The label is the provider's text: never logged or audited.
public class SessionMark
{
    public Guid Id { get; set; }
    public Guid ProviderId { get; set; }
    public Guid NoteId { get; set; }
    public Guid RecordingId { get; set; }
    public int AtMs { get; set; }
    public string? Label { get; set; }
    public Guid? ExcerptRefId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
