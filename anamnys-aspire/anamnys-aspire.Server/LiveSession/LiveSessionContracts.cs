namespace Anamnys.Server.LiveSession;

public sealed record BeginAck(string Status, string? Reason = null);

public sealed record ChunkAck(string Status, int LastSeq);

public sealed record FinalizeAck(string Status, Guid? NoteId);

// Status: ok | invalid | expired | forbidden | plan_required (switching to the room without own_room, F-51).
public sealed record SwitchAck(string Status);

// Status: ok | not_found | not_recording | too_many_marks | invalid_label | plan_required (no own_room, F-51).
public sealed record MarkAck(string Status, Guid? MarkId = null, int? AtMs = null);

public sealed record NoteSnapshot(string Status, int QueuePosition, string? FailureReason);
