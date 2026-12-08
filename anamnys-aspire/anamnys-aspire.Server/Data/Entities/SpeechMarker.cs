namespace Anamnys.Server.Data.Entities;

// One numeric measure of how the patient spoke in a session recording (design/specs/2026-12-04-speech-markers-design.md §5):
// numbers only, never audio or text. Place groups the baseline (in_person, or online for the call sources); Attribution says
// how the sides were told apart (channels, diarization in F-47b, none); PauseThresholdSeconds is the long-pause threshold the
// row was measured with. One row per note and kind; the database holds the composite (…, ProviderId) keys to the patient and
// the note (deleting the note deletes its rows).
public class SpeechMarker
{
    public Guid Id { get; set; }
    public Guid ProviderId { get; set; }
    public Guid PatientId { get; set; }
    public Guid NoteId { get; set; }
    public string RecordingSource { get; set; } = "";
    public string Place { get; set; } = "";
    public string Attribution { get; set; } = "";
    public string Kind { get; set; } = "";
    public decimal Value { get; set; }
    public int PauseThresholdSeconds { get; set; }
    public DateTimeOffset MeasuredAt { get; set; }
}
