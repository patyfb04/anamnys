namespace Anamnys.Server.Data.Entities;

// The own room of one online appointment (design/specs/2026-11-21-own-room-call-design.md §2). The patient's link token is
// never stored in clear: EntryTokenHash is its SHA-256 (the lookup), EntryTokenProtected its Data Protection ciphertext. FailedBirthDateCount is 0..5; at 5 the link is
// blocked until the provider re-issues it. The call fields (PatientJoinedAt, StartedAt, RejoinCount, RelayUsed) are written
// by the signalling hub.
public class RoomSession
{
    public Guid Id { get; set; }
    public Guid AppointmentId { get; set; }
    public Guid ProviderId { get; set; }
    public byte[]? EntryTokenHash { get; set; }
    // The token encrypted with Data Protection (OwnRoom/RoomTokens, purpose "Anamnys.OwnRoom.EntryToken.v1"), so e-mails and
    // "copiar link" can hand out the same link again. Never logged, never returned except inside the link URL.
    public byte[]? EntryTokenProtected { get; set; }
    public DateTimeOffset? TokenIssuedAt { get; set; }
    public int FailedBirthDateCount { get; set; }
    public DateTimeOffset? PatientJoinedAt { get; set; }
    public DateTimeOffset? AdmittedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public int RejoinCount { get; set; }
    public bool RelayUsed { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
