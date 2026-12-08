using System.Security.Cryptography;
using Anamnys.Server.SpeechMarkers;

namespace Anamnys.Server.LiveSession;

// Mode: session | dictation. Sources: every source used, in order of first use (RecordingSources).
public sealed record RecordingMeta(
    Guid ProviderId, Guid PatientId, Guid? AppointmentId, string Format, string Language, DateTimeOffset StartedAt,
    string Mode, IReadOnlyList<string> Sources);

// Where the audio of a recording comes from (design/specs/2026-11-16-transient-audio-tab-capture-design.md §2.2). Room: the
// own room's call, the provider's microphone mixed with the patient's call audio in the provider's browser
// (design/specs/2026-11-21-own-room-call-design.md §1, §3). Every source but in_person is session-only and needs the
// session's consent (LiveRecordings.CheckBeginAsync); AudioDestructionLogs_Sources_ck holds the same list.
public static class RecordingSources
{
    public const string InPerson = "in_person";
    public const string OnlineCapture = "online_capture";
    public const string OnlineSpeaker = "online_speaker";
    public const string Room = "room";

    public static bool IsKnown(string? source) => source is InPerson or OnlineCapture or OnlineSpeaker or Room;
}

public enum BeginStatus { Opened, Resumed, Forbidden, ModeMismatch }

public enum SourceStatus { Added, Expired, Forbidden, NotSession }

public enum ChunkStatus { Accepted, Duplicate, Gap, Expired, Forbidden, TooLong }

public enum ActivityStatus { Accepted, Gap, TooLong, Forbidden, Expired }

public sealed record ChunkResult(ChunkStatus Status, int LastSeq);

// A moment marked while recording: held in memory with the audio and written with the note at finalize (the note does not
// exist before it). The label is the provider's text and goes nowhere else.
public sealed record PendingMark(Guid Id, int AtMs, string? Label, DateTimeOffset CreatedAt);

public enum MarkStatus { Ok, NotFound, NotRecording, TooManyMarks, InvalidLabel }

public sealed record MarkResult(MarkStatus Status, Guid? MarkId = null, int? AtMs = null);

// Activity: the speech activity timeline (ActivitySlots, one byte per 100 ms slot; null when the browser sent none). It is not
// audio but is derived from it, so it lives and goes with the audio.
public sealed record TakenRecording(RecordingMeta Meta, PcmAudio Audio, List<PendingMark> Marks, byte[]? Activity = null)
{
    // The recording ends without a note: the audio, the labels and the timeline held with it go together.
    public void Discard()
    {
        Audio.Destroy();
        Marks.Clear();
        if (Activity is not null)
        {
            Array.Clear(Activity);
        }
    }
}

// In-memory audio of recordings in progress, keyed by recording id so a reconnect continues the
// same buffer (spec §4.2). Never written anywhere else.
public sealed class RecordingBuffers(TimeProvider clock, long maxAudioBytes = LiveSessionRules.MaxAudioBytes)
{
    private readonly Dictionary<Guid, Entry> _entries = [];
    private readonly Lock _lock = new();

    public BeginStatus Begin(Guid recordingId, RecordingMeta meta)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(recordingId, out var existing))
            {
                if (existing.Meta.ProviderId != meta.ProviderId)
                {
                    return BeginStatus.Forbidden;
                }
                // A resume never changes the mode: the consent gate ran for the mode the buffer was opened with.
                if (existing.Meta.Mode != meta.Mode)
                {
                    return BeginStatus.ModeMismatch;
                }
                existing.Touch(clock.GetUtcNow());
                // A resume names the source it continues with: kept when new.
                existing.AddSources(meta.Sources);
                return BeginStatus.Resumed;
            }
            _entries[recordingId] = new Entry(meta, clock.GetUtcNow());
            return BeginStatus.Opened;
        }
    }

    public ChunkResult Append(Guid recordingId, Guid providerId, int seq, ReadOnlySpan<byte> chunk)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(recordingId, out var entry))
            {
                return new ChunkResult(ChunkStatus.Expired, -1);
            }
            if (entry.Meta.ProviderId != providerId)
            {
                return new ChunkResult(ChunkStatus.Forbidden, -1);
            }
            if (seq <= entry.LastSeq)
            {
                return new ChunkResult(ChunkStatus.Duplicate, entry.LastSeq);
            }
            if (seq != entry.LastSeq + 1)
            {
                return new ChunkResult(ChunkStatus.Gap, entry.LastSeq);
            }
            if (entry.Length + chunk.Length > maxAudioBytes)
            {
                return new ChunkResult(ChunkStatus.TooLong, entry.LastSeq);
            }
            entry.Write(chunk);
            entry.LastSeq = seq;
            entry.Touch(clock.GetUtcNow());
            return new ChunkResult(ChunkStatus.Accepted, seq);
        }
    }

    // Adds a source to a session recording in progress (a mid-recording switch); the buffer and the sequence are untouched.
    public SourceStatus AddSource(Guid recordingId, Guid providerId, string source)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(recordingId, out var entry))
            {
                return SourceStatus.Expired;
            }
            if (entry.Meta.ProviderId != providerId)
            {
                return SourceStatus.Forbidden;
            }
            if (entry.Meta.Mode != LiveRecordings.SessionMode)
            {
                return SourceStatus.NotSession;
            }
            entry.AddSources([source]);
            entry.Touch(clock.GetUtcNow());
            return SourceStatus.Added;
        }
    }

    // A session recording of this appointment is open (begun, not finalised, not swept; a client-side pause keeps it open).
    // Only the appointment's own provider can open one (LiveRecordings.CheckBeginAsync), so the appointment id is enough.
    public bool HasSessionFor(Guid appointmentId)
    {
        lock (_lock)
        {
            return _entries.Values.Any(e => e.Meta.AppointmentId == appointmentId && e.Meta.Mode == LiveRecordings.SessionMode);
        }
    }

    // Marks the moment: AtMs is the audio buffered so far (pauses send no audio, so they are not counted). Only the
    // recording's provider, only a session recording; another provider's recording answers NotFound.
    public MarkResult AddMark(Guid recordingId, Guid providerId, string? rawLabel, DateTimeOffset now)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(recordingId, out var entry))
            {
                return new MarkResult(MarkStatus.NotRecording);
            }
            if (entry.Meta.ProviderId != providerId)
            {
                return new MarkResult(MarkStatus.NotFound);
            }
            if (entry.Meta.Mode != LiveRecordings.SessionMode)
            {
                return new MarkResult(MarkStatus.NotRecording);
            }
            if (!SessionMarkRules.TryNormalizeLabel(rawLabel, out var label))
            {
                return new MarkResult(MarkStatus.InvalidLabel);
            }
            if (entry.Marks.Count >= SessionMarkRules.MaxMarksPerRecording)
            {
                return new MarkResult(MarkStatus.TooManyMarks);
            }
            var mark = new PendingMark(Guid.NewGuid(), (int)(entry.Length / 2L * 1000 / LiveSessionRules.SampleRate), label, now);
            entry.Marks.Add(mark);
            entry.Touch(now);
            return new MarkResult(MarkStatus.Ok, mark.Id, mark.AtMs);
        }
    }

    // Changes the label of a pending mark of the provider's open session recording; NotFound for another provider's
    // recording or an unknown mark.
    public MarkResult RelabelMark(Guid recordingId, Guid providerId, Guid markId, string? rawLabel, DateTimeOffset now)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(recordingId, out var entry))
            {
                return new MarkResult(MarkStatus.NotRecording);
            }
            if (entry.Meta.ProviderId != providerId)
            {
                return new MarkResult(MarkStatus.NotFound);
            }
            if (entry.Meta.Mode != LiveRecordings.SessionMode)
            {
                return new MarkResult(MarkStatus.NotRecording);
            }
            var index = entry.Marks.FindIndex(m => m.Id == markId);
            if (index < 0)
            {
                return new MarkResult(MarkStatus.NotFound);
            }
            if (!SessionMarkRules.TryNormalizeLabel(rawLabel, out var label))
            {
                return new MarkResult(MarkStatus.InvalidLabel);
            }
            entry.Marks[index] = entry.Marks[index] with { Label = label };
            entry.Touch(now);
            return new MarkResult(MarkStatus.Ok, markId, entry.Marks[index].AtMs);
        }
    }

    // Stores a batch of the activity timeline (design/specs/2026-12-04-speech-markers-design.md §4): slot fromSlot onwards, each
    // byte's side bits kept and marked Covered. Batches only move forward: one that starts before the end of the last one
    // (out of order, overlapping or repeated) is ignored as Gap; a forward jump leaves uncovered slots. At most 4 hours of slots.
    // Only the recording's provider.
    public ActivityStatus AppendActivity(Guid recordingId, Guid providerId, int fromSlot, ReadOnlySpan<byte> slots)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(recordingId, out var entry))
            {
                return ActivityStatus.Expired;
            }
            if (entry.Meta.ProviderId != providerId)
            {
                return ActivityStatus.Forbidden;
            }
            if (fromSlot < entry.ActivityEnd)
            {
                return ActivityStatus.Gap;
            }
            if ((long)fromSlot + slots.Length > ActivitySlots.MaxSlots)
            {
                return ActivityStatus.TooLong;
            }
            entry.WriteActivity(fromSlot, slots);
            entry.Touch(clock.GetUtcNow());
            return ActivityStatus.Accepted;
        }
    }

    public RecordingMeta? Peek(Guid recordingId, Guid providerId)
    {
        lock (_lock)
        {
            return _entries.TryGetValue(recordingId, out var entry) && entry.Meta.ProviderId == providerId ? entry.Meta : null;
        }
    }

    public TakenRecording? Take(Guid recordingId, Guid providerId)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(recordingId, out var entry) || entry.Meta.ProviderId != providerId)
            {
                return null;
            }
            _entries.Remove(recordingId);
            return new TakenRecording(entry.Meta, entry.Detach(), entry.Marks, entry.DetachActivity());
        }
    }

    // Zeroes and drops the idle buffers under the lock; returns their ids and metas so the caller can record the
    // destruction outside it.
    public IReadOnlyList<(Guid RecordingId, RecordingMeta Meta)> SweepExpired()
    {
        var cutoff = clock.GetUtcNow() - LiveSessionRules.BufferIdleTimeout;
        lock (_lock)
        {
            var expired = _entries.Where(kv => kv.Value.LastActivity < cutoff).Select(kv => (kv.Key, kv.Value.Meta)).ToList();
            foreach (var (id, _) in expired)
            {
                _entries[id].Marks.Clear();
                _entries[id].ClearActivity();
                _entries[id].Detach().Destroy();
                _entries.Remove(id);
            }
            return expired;
        }
    }

    // Test hook (F-26 proof): the live backing array of a recording in progress, so a test can check it is zeroed later.
    internal byte[]? BackingBytes(Guid recordingId)
    {
        lock (_lock)
        {
            return _entries.TryGetValue(recordingId, out var entry) ? entry.Bytes : null;
        }
    }

    // Test hook: the live activity timeline of a recording in progress, so a test can check it is cleared later.
    internal byte[]? ActivityBytes(Guid recordingId)
    {
        lock (_lock)
        {
            return _entries.TryGetValue(recordingId, out var entry) ? entry.Activity : null;
        }
    }

    private sealed class Entry(RecordingMeta meta, DateTimeOffset now)
    {
        private byte[] _bytes = new byte[64 * 1024];

        public byte[]? Activity { get; private set; }
        // The slot after the last batch received (0 before any).
        public int ActivityEnd { get; private set; }

        public void WriteActivity(int fromSlot, ReadOnlySpan<byte> slots)
        {
            var end = fromSlot + slots.Length;
            if (Activity is null || Activity.Length < end)
            {
                var grown = new byte[Math.Min(Math.Max(end, (Activity?.Length ?? 3000) * 2), ActivitySlots.MaxSlots)];
                if (Activity is not null)
                {
                    Activity.CopyTo(grown, 0);
                    Array.Clear(Activity);
                }
                Activity = grown;
            }
            for (var i = 0; i < slots.Length; i++)
            {
                Activity[fromSlot + i] = (byte)((slots[i] & (ActivitySlots.Provider | ActivitySlots.Patient)) | ActivitySlots.Covered);
            }
            ActivityEnd = end;
        }

        // Hands the timeline over, trimmed to the slots received (null without any); the live copy is cleared.
        public byte[]? DetachActivity()
        {
            if (Activity is null)
            {
                return null;
            }
            var taken = Activity.AsSpan(0, ActivityEnd).ToArray();
            ClearActivity();
            return taken;
        }

        public void ClearActivity()
        {
            if (Activity is not null)
            {
                Array.Clear(Activity);
            }
            Activity = null;
            ActivityEnd = 0;
        }

        // Replaced (never mutated) under the buffers' lock, so a meta handed out earlier stays as it was.
        public RecordingMeta Meta { get; private set; } = meta;

        public void AddSources(IEnumerable<string> sources)
        {
            var added = sources.Where(s => !Meta.Sources.Contains(s)).Distinct().ToList();
            if (added.Count > 0)
            {
                Meta = Meta with { Sources = [.. Meta.Sources, .. added] };
            }
        }
        public byte[] Bytes => _bytes;
        public List<PendingMark> Marks { get; } = [];
        public int LastSeq { get; set; } = -1;
        public int Length { get; private set; }
        public DateTimeOffset LastActivity { get; private set; } = now;

        public void Touch(DateTimeOffset at) => LastActivity = at;

        public void Write(ReadOnlySpan<byte> chunk)
        {
            if (Length + chunk.Length > _bytes.Length)
            {
                var grown = new byte[Math.Max(_bytes.Length * 2, Length + chunk.Length)];
                _bytes.AsSpan(0, Length).CopyTo(grown);
                CryptographicOperations.ZeroMemory(_bytes);
                _bytes = grown;
            }
            chunk.CopyTo(_bytes.AsSpan(Length));
            Length += chunk.Length;
        }

        public PcmAudio Detach()
        {
            var audio = new PcmAudio(_bytes, Length);
            _bytes = [];
            Length = 0;
            return audio;
        }
    }
}
