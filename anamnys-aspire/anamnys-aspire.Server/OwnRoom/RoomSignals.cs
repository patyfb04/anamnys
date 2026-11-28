using Anamnys.Server.Data;
using Anamnys.Server.LiveSession;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Server.OwnRoom;

// The hub's server-to-client events (design/specs/2026-11-21-own-room-call-design.md §3). Roles: "provider" | "patient".
// Ended reasons: "ended" (the provider ended the room) | "revoked" (the patient's pass no longer works: the link was
// regenerated, or the room closed for it).
public static class RoomEvents
{
    public const string PatientWaiting = "PatientWaiting";
    public const string Admitted = "Admitted";
    public const string PeerJoined = "PeerJoined";
    public const string PeerLeft = "PeerLeft";
    public const string Ended = "Ended";
    public const string Replaced = "Replaced";
    public const string Recording = "Recording";
    public const string Offer = "Offer";
    public const string Answer = "Answer";
    public const string IceCandidate = "IceCandidate";
    public const string VideoPaused = "VideoPaused";
    public const string MovedToExternal = "MovedToExternal";

    public const string EndedReason = "ended";
    public const string RevokedReason = "revoked";

    public static string Code(RoomRole role) => role == RoomRole.Provider ? "provider" : "patient";
}

// Tells the room's connections what changed, from the hub and from the provider's REST endpoints (admit, end, link). A
// connection that loses its place (revoked, ended, replaced by the same person on a new connection) gets its event first
// and is then disconnected. Nothing here logs or keeps SDP or ICE.
public sealed class RoomSignals(
    IHubContext<RoomHub> hub, RoomPresence presence, TimeProvider clock, RecordingBuffers buffers, ILogger<RoomSignals> logger)
    : ISessionRecordingListener
{
    // The grace between the event and the disconnect, so the event reaches the page first.
    public static readonly TimeSpan DisconnectGrace = TimeSpan.FromMilliseconds(500);

    public static string Group(Guid roomId) => $"room:{roomId}";

    // A patient is connected to the room's hub and not admitted yet (what an admission needs).
    public bool PatientWaiting(Guid roomId) => presence.PatientWaiting(roomId);

    // After a join: the provider learns that a patient waits; an admitted patient learns it is admitted; a complete pair
    // starts the call (StartedAt, the first time) and both get PeerJoined.
    public async Task JoinedAsync(AnamnysDbContext db, RoomSnapshot room, RoomRole joiner, DateTimeOffset now, CancellationToken ct)
    {
        if (room.Patient is not null && !room.Admitted && room.Provider is not null)
        {
            await SendAsync(room.Provider, RoomEvents.PatientWaiting, ct);
        }
        if (joiner == RoomRole.Patient && room.Admitted && room.Patient is not null)
        {
            await SendAsync(room.Patient, RoomEvents.Admitted, ct);
            await SendRecordingAsync(room, ct);
        }
        await StartIfPairAsync(db, room, now, ct);
    }

    // The patient was admitted (hub or REST): it learns so (and whether it is being recorded), and the call starts when both
    // are connected.
    public async Task AdmittedAsync(AnamnysDbContext db, Guid roomId, DateTimeOffset now, CancellationToken ct)
    {
        var room = presence.SetAdmitted(roomId, true);
        if (room.Patient is not null)
        {
            await SendAsync(room.Patient, RoomEvents.Admitted, ct);
            await SendRecordingAsync(room, ct);
        }
        await StartIfPairAsync(db, room, now, ct);
    }

    // Someone left (Leave, a closed tab, a lost connection): the one still there gets PeerLeft with the leaver's role. A
    // provider leaving drops its own recording flag, so the patient gets the recording state again.
    public async Task LeftAsync(RoomSnapshot after, RoomParticipant left, CancellationToken ct)
    {
        await hub.Groups.RemoveFromGroupAsync(left.ConnectionId, Group(after.RoomId), ct);
        if (after.PeerOf(left.Role) is { } peer)
        {
            await hub.Clients.Client(peer.ConnectionId).SendAsync(RoomEvents.PeerLeft, RoomEvents.Code(left.Role), ct);
        }
        if (left.Role == RoomRole.Provider)
        {
            await SendRecordingAsync(after, ct);
        }
    }

    // The patient's "Gravando para transcrição" badge: on while the provider says so (SetRecording) or while a session
    // recording of this appointment is open on the server (begun, not finalised or swept). The server side cannot be turned
    // off by the client; a client-side pause keeps the recording open, so the badge stays on during a pause.
    public bool IsRecording(RoomSnapshot room) =>
        room.ProviderRecording || (room.AppointmentId is { } appointmentId && buffers.HasSessionFor(appointmentId));

    // The provider's SetRecording: the admitted patient gets the resulting state. False when nobody is in the room.
    public async Task<bool> SetProviderRecordingAsync(Guid roomId, bool recording, CancellationToken ct)
    {
        if (presence.SetProviderRecording(roomId, recording) is not { } room)
        {
            return false;
        }
        await SendRecordingAsync(room, ct);
        return true;
    }

    // A session recording of an appointment opened or closed (TranscriptionHub, the buffer sweeper).
    public async Task RecordingChangedAsync(Guid providerId, Guid appointmentId, CancellationToken ct)
    {
        try
        {
            if (presence.FindByAppointment(appointmentId) is { } room)
            {
                await SendRecordingAsync(room, ct);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The badge is refreshed again on the next change, admission or rejoin; the recording itself must not fail. The
            // badge is a promise to the patient, so a failure is logged (ids and the exception type only, never the message).
            logger.LogWarning("Room recording signal failed for appointment {AppointmentId}: {ExceptionType}", appointmentId, e.GetType().Name);
        }
    }

    private async Task SendRecordingAsync(RoomSnapshot room, CancellationToken ct)
    {
        if (room.Patient is not null && room.Admitted)
        {
            await hub.Clients.Client(room.Patient.ConnectionId).SendAsync(RoomEvents.Recording, IsRecording(room), ct);
        }
    }

    // The same person took its seat over on a new connection: the old one gets Replaced and is disconnected.
    public async Task ReplacedAsync(Guid roomId, RoomParticipant old, CancellationToken ct)
    {
        await hub.Groups.RemoveFromGroupAsync(old.ConnectionId, Group(roomId), ct);
        await SendAsync(old, RoomEvents.Replaced, ct);
        DisconnectSoon(old);
    }

    // The provider ended the room: both get Ended("ended"), the room is emptied and the patient disconnected.
    public async Task EndedAsync(Guid roomId, CancellationToken ct)
    {
        if (presence.Clear(roomId) is not { } room)
        {
            return;
        }
        await hub.Clients.Group(Group(roomId)).SendAsync(RoomEvents.Ended, RoomEvents.EndedReason, ct);
        foreach (var participant in new[] { room.Provider, room.Patient })
        {
            if (participant is not null)
            {
                await hub.Groups.RemoveFromGroupAsync(participant.ConnectionId, Group(roomId), ct);
            }
        }
        if (room.Patient is not null)
        {
            DisconnectSoon(room.Patient);
        }
    }

    // After a link was issued: the connected patient's pass is checked again (one that no longer opens the room gets
    // Ended("revoked") and is disconnected), and the room's admission follows the database (a new link cleared it).
    public async Task RecheckPatientAsync(
        AnamnysDbContext db, OwnRoomOptions options, Guid roomId, DateTimeOffset now, CancellationToken ct)
    {
        if (presence.Get(roomId)?.Patient is { Pass: { } pass } patient
            && await RoomService.StateForPassAsync(db, options, pass, now, ct) != RoomState.Open)
        {
            await RevokeAsync(patient, ct);
        }
        var admittedAt = await db.RoomSessions.AsNoTracking().Where(r => r.Id == roomId).Select(r => r.AdmittedAt).SingleOrDefaultAsync(ct);
        if (admittedAt is null)
        {
            presence.SetAdmitted(roomId, false);
        }
    }

    // The patient's pass no longer works: Ended("revoked"), its seat is freed (the provider gets PeerLeft), the room's
    // admission is cleared (whoever comes next waits), and the connection is closed.
    public async Task RevokeAsync(RoomParticipant patient, CancellationToken ct)
    {
        await SendAsync(patient, RoomEvents.Ended, RoomEvents.RevokedReason, ct);
        if (presence.Leave(patient.ConnectionId) is { } left)
        {
            presence.SetAdmitted(left.Room.RoomId, false);
            await LeftAsync(left.Room, left.Left, ct);
        }
        DisconnectSoon(patient);
    }

    private async Task StartIfPairAsync(AnamnysDbContext db, RoomSnapshot room, DateTimeOffset now, CancellationToken ct)
    {
        if (!room.Pair)
        {
            return;
        }
        await db.Database.ExecuteSqlAsync($"""
            UPDATE "RoomSessions" SET "StartedAt" = {now.ToUniversalTime()} WHERE "Id" = {room.RoomId} AND "StartedAt" IS NULL
            """, ct);
        await SendAsync(room.Provider!, RoomEvents.PeerJoined, RoomEvents.Code(RoomRole.Patient), ct);
        await SendAsync(room.Patient!, RoomEvents.PeerJoined, RoomEvents.Code(RoomRole.Provider), ct);
    }

    private Task SendAsync(RoomParticipant to, string name, CancellationToken ct) =>
        hub.Clients.Client(to.ConnectionId).SendAsync(name, ct);

    private Task SendAsync(RoomParticipant to, string name, string arg, CancellationToken ct) =>
        hub.Clients.Client(to.ConnectionId).SendAsync(name, arg, ct);

    // Detached on purpose: the request that caused it returns at once, and the connection closes after the grace. Abort on a
    // connection that is already gone does nothing; the continuation observes its own exceptions.
    private void DisconnectSoon(RoomParticipant participant) =>
        _ = Task.Delay(DisconnectGrace, clock, CancellationToken.None).ContinueWith(_ =>
        {
            try
            {
                participant.Context.Abort();
            }
            catch (ObjectDisposedException)
            {
                // The connection was already torn down.
            }
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
}
