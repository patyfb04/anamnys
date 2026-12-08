using Anamnys.Server.Auth;
using Anamnys.Server.Data;
using Anamnys.Server.SpeechMarkers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace Anamnys.Server.LiveSession;

// design/specs/2026-10-10-live-session-transcription-design.md §4.1. Providers cookie only: any
// other realm is not an authenticated principal here (401), as on /api/phi.
[Authorize(AuthenticationSchemes = AuthSchemes.ProviderCookie)]
public sealed class TranscriptionHub(
    RecordingBuffers buffers, TranscriptionQueue queue, AnamnysDbContext db, TimeProvider clock, ILogger<TranscriptionHub> logger,
    IEnumerable<ISessionRecordingListener> listeners) : Hub
{
    private Guid ProviderId => Context.User!.LocalId();

    // A session recording of an appointment opened or closed: the listeners (the own room's badge) follow it.
    private async Task NotifyAsync(Guid? appointmentId, string mode)
    {
        if (appointmentId is not { } id || mode != LiveRecordings.SessionMode)
        {
            return;
        }
        await SessionRecordingListeners.NotifyAsync(listeners, ProviderId, id, logger, CancellationToken.None);
    }

    public async Task<BeginAck> BeginRecording(Guid recordingId, Guid patientId, Guid? appointmentId, string format, string language,
        string mode, bool dictationConfirmed, string source)
    {
        var result = await LiveRecordings.CheckBeginAsync(
            db, ProviderId, patientId, appointmentId, format, language, mode, dictationConfirmed, source, clock.GetUtcNow(),
            Context.ConnectionAborted);
        if (result.Check != BeginCheck.Ok)
        {
            return new BeginAck(result.Check switch
            {
                BeginCheck.Invalid => "invalid",
                BeginCheck.Archived => "archived",
                BeginCheck.ConsentRequired => "consent_required",
                BeginCheck.DictationNotConfirmed => "dictation_not_confirmed",
                _ => "not_found",
            }, result.Reason);
        }
        var meta = LiveRecordings.NewMeta(ProviderId, patientId, appointmentId, format, language, mode, source, clock.GetUtcNow());
        var status = buffers.Begin(recordingId, meta);
        if (status is BeginStatus.Opened or BeginStatus.Resumed)
        {
            await NotifyAsync(appointmentId, mode);
        }
        return new BeginAck(status switch
        {
            BeginStatus.Forbidden => "forbidden",
            BeginStatus.ModeMismatch => "invalid",
            _ => "ok",
        });
    }

    // Changes the call's audio method inside the same recording (design/specs/2026-11-16-transient-audio-tab-capture-design.md §2.2).
    public async Task<SwitchAck> SwitchSource(Guid recordingId, string source)
    {
        var status = await LiveRecordings.SwitchSourceAsync(
            db, buffers, ProviderId, recordingId, source, clock.GetUtcNow(), Context.ConnectionAborted);
        return new SwitchAck(status switch
        {
            SwitchStatus.Ok => "ok",
            SwitchStatus.Invalid => "invalid",
            SwitchStatus.Expired => "expired",
            _ => "forbidden",
        });
    }

    public ChunkAck SendAudioChunk(Guid recordingId, int seq, byte[] chunk)
    {
        var result = buffers.Append(recordingId, ProviderId, seq, chunk);
        Array.Clear(chunk);
        return new ChunkAck(result.Status switch
        {
            ChunkStatus.Accepted => "accepted",
            ChunkStatus.Duplicate => "duplicate",
            ChunkStatus.Gap => "gap",
            ChunkStatus.Expired => "buffer_expired",
            ChunkStatus.TooLong => "too_long",
            _ => "forbidden",
        }, result.LastSeq);
    }

    // F-47a (design/specs/2026-12-04-speech-markers-design.md §4): a batch of the speech activity timeline, one byte per 100 ms
    // slot of recorded audio (bit 0 provider, bit 1 patient), kept with the audio buffer. Same ownership check as SendAudioChunk.
    public ActivityAck SendActivity(Guid recordingId, int fromSlot, byte[] slots)
    {
        // A null batch is a client fault: answered as a gap (the client resends from the last accepted slot), never thrown.
        if (slots is null)
        {
            return new ActivityAck("gap");
        }
        var status = buffers.AppendActivity(recordingId, ProviderId, fromSlot, slots);
        Array.Clear(slots);
        return new ActivityAck(status switch
        {
            ActivityStatus.Accepted => "accepted",
            ActivityStatus.Gap => "gap",
            ActivityStatus.TooLong => "too_long",
            ActivityStatus.Expired => "buffer_expired",
            _ => "forbidden",
        });
    }

    // design/specs/2026-11-27-instrumented-room-design.md §3. Logs carry ids, AtMs and codes only, never the label.
    public MarkAck Mark(Guid recordingId, string? label)
    {
        var ack = SessionMarkService.Take(buffers, ProviderId, recordingId, label, clock.GetUtcNow());
        if (ack.Status == "ok")
        {
            logger.LogInformation("Session mark {MarkId} at {AtMs} ms on recording {RecordingId}", ack.MarkId, ack.AtMs, recordingId);
        }
        else
        {
            logger.LogInformation("Session mark refused on recording {RecordingId}: {Code}", recordingId, ack.Status);
        }
        return ack;
    }

    // Changes the label of a mark taken in this recording (the note, and so the endpoints, do not exist before finalize).
    public MarkAck RelabelMark(Guid recordingId, Guid markId, string? label)
    {
        var ack = SessionMarkService.Relabel(buffers, ProviderId, recordingId, markId, label, clock.GetUtcNow());
        logger.LogInformation("Session mark {MarkId} relabel on recording {RecordingId}: {Code}", markId, recordingId, ack.Status);
        return ack;
    }

    public async Task<FinalizeAck> FinalizeStream(Guid recordingId)
    {
        var meta = buffers.Peek(recordingId, ProviderId);
        var result = await LiveRecordings.FinalizeAsync(db, buffers, queue, ProviderId, recordingId, clock.GetUtcNow(), Context.ConnectionAborted, logger);
        if (meta is not null)
        {
            await NotifyAsync(meta.AppointmentId, meta.Mode);
        }
        return result.Status == FinalizeStatus.Ok
            ? new FinalizeAck("ok", result.NoteId)
            : new FinalizeAck("buffer_expired", null);
    }
}
