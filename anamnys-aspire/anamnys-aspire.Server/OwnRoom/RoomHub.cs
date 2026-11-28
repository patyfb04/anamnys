using Anamnys.Server.Auth;
using Anamnys.Server.Data;
using Anamnys.Server.Data.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Server.OwnRoom;

// One ICE candidate as the browser gives it (RTCIceCandidateInit), relayed untouched.
public sealed record RoomIceCandidate(string Candidate, string? SdpMid, int? SdpMLineIndex, string? UsernameFragment);

// Every hub method answers { status } (codes in RoomHub).
public sealed record RoomAck(string Status);

// The own room's signalling hub /hubs/room (design/specs/2026-11-21-own-room-call-design.md §3). Two credentials, one per
// role: the provider's cookie (provider realm only; another realm is no principal here, so 401), and the patient's room
// cookie with ?role=patient (RoomPassHandler: only while the room is open for that pass). The provider must own the room
// (query-level scoping); the patient's pass names its one room. SDP and ICE are relayed between the two seats of a room and
// never stored or logged, in either direction only once the patient is admitted. The call fields (PatientJoinedAt,
// StartedAt, RejoinCount, RelayUsed) are written here; AdmittedAt and EndedAt by RoomService (hub or REST), audited there.
// A participant coming back on a new connection (same provider; a patient with the same link) takes its own seat over.
[Authorize(AuthenticationSchemes = $"{AuthSchemes.ProviderCookie},{RoomPassHandler.SchemeName}")]
public sealed class RoomHub(
    AnamnysDbContext db, OwnRoomOptions options, TurnCredentials turn, RoomPresence presence, RoomSignals signals, TimeProvider clock,
    ILogger<RoomHub> logger) : Hub
{
    public const string Ok = "ok";
    public const string NotFound = "not_found";
    public const string NotOpen = "not_open";
    public const string RoomEnded = "ended";
    public const string Occupied = "occupied";
    public const string Revoked = "revoked";
    public const string NotJoined = "not_joined";
    public const string NotAdmitted = "not_admitted";
    public const string NoPeer = "no_peer";
    public const string Forbidden = "forbidden";
    public const string PatientNotWaiting = "patient_not_waiting";
    public const string RoleQuery = "role";
    public const string PatientRole = "patient";

    private const string RoleKey = "room-role";
    private const string ProviderKey = "room-provider";
    private const string PassKey = "room-pass";

    private RoomRole? Role => Context.Items.TryGetValue(RoleKey, out var role) ? (RoomRole?)role : null;
    private Guid ProviderId => (Guid)Context.Items[ProviderKey]!;
    private RoomPass Pass => (RoomPass)Context.Items[PassKey]!;
    private CancellationToken Ct => Context.ConnectionAborted;

    public override Task OnConnectedAsync()
    {
        var asPatient = string.Equals(Context.GetHttpContext()?.Request.Query[RoleQuery], PatientRole, StringComparison.Ordinal);
        if (asPatient && RoomPassHandler.PassOf(Context.User) is { } pass)
        {
            Context.Items[RoleKey] = RoomRole.Patient;
            Context.Items[PassKey] = pass;
        }
        else if (!asPatient && Context.User?.LocalIdOrNull() is { } providerId)
        {
            Context.Items[RoleKey] = RoomRole.Provider;
            Context.Items[ProviderKey] = providerId;
        }
        else
        {
            // The credential does not match the role asked for: no connection.
            Context.Abort();
        }
        return Task.CompletedTask;
    }

    // Frees the seat however far a Join got: a Join still in flight can no longer take one for this connection.
    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (presence.Disconnect(Context) is { } left)
        {
            await signals.LeftAsync(left.Room, left.Left, CancellationToken.None);
        }
    }

    // Takes this role's seat in the room. Codes: ok | not_found (unknown room, another provider's, or not the pass's room) |
    // not_open (outside the window) | ended | revoked (the patient's pass no longer works; the connection is closed) |
    // occupied (another person holds the seat). After ok the server sends the events of the room's state. A second Join on
    // the same connection answers ok and changes nothing.
    public async Task<RoomAck> Join(Guid roomId) => Role switch
    {
        RoomRole.Provider => await JoinAsProviderAsync(roomId),
        RoomRole.Patient => await JoinAsPatientAsync(roomId),
        _ => new RoomAck(Forbidden),
    };

    // Frees this connection's seat; the other side gets PeerLeft.
    public async Task<RoomAck> Leave()
    {
        if (presence.Leave(Context.ConnectionId) is not { } left)
        {
            return new RoomAck(NotJoined);
        }
        await signals.LeftAsync(left.Room, left.Left, Ct);
        return new RoomAck(Ok);
    }

    // Provider only, same rules as POST .../room/admit (a patient must be connected and waiting now):
    // ok | not_joined | not_open | patient_not_waiting | not_found | forbidden.
    public async Task<RoomAck> Admit()
    {
        if (Role != RoomRole.Provider)
        {
            return new RoomAck(Forbidden);
        }
        if (presence.Find(Context.ConnectionId) is not { } here)
        {
            return new RoomAck(NotJoined);
        }
        var appointmentId = await AppointmentOfAsync(here.Room.RoomId);
        if (appointmentId is null)
        {
            return new RoomAck(NotFound);
        }
        var now = clock.GetUtcNow();
        var result = await RoomService.AdmitAsync(db, options, turn, ProviderId, appointmentId.Value, now, Ct, presence.PatientWaiting);
        if (result.Outcome == RoomOutcome.Ok)
        {
            await signals.AdmittedAsync(db, here.Room.RoomId, now, Ct);
        }
        return new RoomAck(result.Outcome switch
        {
            RoomOutcome.Ok => Ok,
            RoomOutcome.NotOpen => NotOpen,
            RoomOutcome.PatientNotWaiting => PatientNotWaiting,
            _ => NotFound,
        });
    }

    // Provider only, same as POST .../room/end: both sides get Ended("ended") and the patient is disconnected.
    // ok | not_joined | not_found | forbidden (ending twice is ok).
    public async Task<RoomAck> End()
    {
        if (Role != RoomRole.Provider)
        {
            return new RoomAck(Forbidden);
        }
        if (presence.Find(Context.ConnectionId) is not { } here)
        {
            return new RoomAck(NotJoined);
        }
        var appointmentId = await AppointmentOfAsync(here.Room.RoomId);
        if (appointmentId is null)
        {
            return new RoomAck(NotFound);
        }
        var result = await RoomService.EndAsync(db, options, turn, ProviderId, appointmentId.Value, clock.GetUtcNow(), Ct);
        if (result.Outcome == RoomOutcome.Ok)
        {
            await signals.EndedAsync(here.Room.RoomId, Ct);
        }
        return new RoomAck(result.Outcome switch
        {
            RoomOutcome.Ok => Ok,
            _ => NotFound,
        });
    }

    // Provider only: the provider's client says whether it records the call ("Gravar sessão" running, paused or stopped).
    // The admitted patient gets Recording(bool), which is also on while a session recording of the appointment is open on
    // the server, whatever this flag says. ok | not_joined | forbidden.
    public async Task<RoomAck> SetRecording(bool recording)
    {
        if (Role != RoomRole.Provider)
        {
            return new RoomAck(Forbidden);
        }
        if (presence.Find(Context.ConnectionId) is not { } here)
        {
            return new RoomAck(NotJoined);
        }
        await signals.SetProviderRecordingAsync(here.Room.RoomId, recording, Ct);
        return new RoomAck(Ok);
    }

    // Relayed to the other seat: ok | not_joined | not_admitted (nothing crosses before admission) | no_peer. The offer
    // carries whether it is an ICE restart on the live connection (the patient then renegotiates instead of starting over).
    // SignalR binds arguments by count, so a default value does not make the flag optional: clients always send both.
    public Task<RoomAck> Offer(string sdp, bool restart) => RelayAsync(RoomEvents.Offer, sdp, restart);

    public Task<RoomAck> Answer(string sdp) => RelayAsync(RoomEvents.Answer, sdp);

    public Task<RoomAck> IceCandidate(RoomIceCandidate candidate) => RelayAsync(RoomEvents.IceCandidate, candidate);

    // Either side says it paused or resumed its outgoing video (automatic: because of the connection; otherwise by choice).
    // Relayed to the other seat only, only during a call: ok | not_joined | not_admitted. Not stored.
    public async Task<RoomAck> SetVideoPaused(bool paused, bool automatic)
    {
        if (presence.Find(Context.ConnectionId) is not { } here)
        {
            return new RoomAck(NotJoined);
        }
        if (!here.Room.Pair || here.Room.PeerOf(here.Self.Role) is not { } peer)
        {
            return new RoomAck(NotAdmitted);
        }
        await Clients.Client(peer.ConnectionId).SendAsync(RoomEvents.VideoPaused, paused, automatic, Ct);
        logger.LogInformation("room_video_paused {RoomId} paused={Paused} automatic={Automatic}", here.Room.RoomId, paused, automatic);
        return new RoomAck(Ok);
    }

    // Provider only: external = true, the provider carries on in an external tool (the room stays open and the patient gets
    // a notice); external = false, the provider is back in the room (the patient's notice clears). Relayed as
    // MovedToExternal(external). Nothing is stored: ok | not_joined | not_admitted | forbidden.
    public async Task<RoomAck> MoveToExternal(bool external)
    {
        if (Role != RoomRole.Provider)
        {
            return new RoomAck(Forbidden);
        }
        if (presence.Find(Context.ConnectionId) is not { } here)
        {
            return new RoomAck(NotJoined);
        }
        if (!here.Room.Pair || here.Room.Patient is not { } patient)
        {
            return new RoomAck(NotAdmitted);
        }
        await Clients.Client(patient.ConnectionId).SendAsync(RoomEvents.MovedToExternal, external, Ct);
        logger.LogInformation("room_moved_external {RoomId} external={External}", here.Room.RoomId, external);
        return new RoomAck(Ok);
    }

    // Either side reports that its selected candidate pair goes through the TURN relay; the room keeps RelayUsed = true.
    // Only during a call: ok | not_joined | not_admitted (no call: the provider and an admitted patient are not both here).
    public async Task<RoomAck> ReportRelay(bool relay)
    {
        if (presence.Find(Context.ConnectionId) is not { } here)
        {
            return new RoomAck(NotJoined);
        }
        if (!here.Room.Pair)
        {
            return new RoomAck(NotAdmitted);
        }
        if (relay)
        {
            await db.Database.ExecuteSqlAsync($"""
                UPDATE "RoomSessions" SET "RelayUsed" = true WHERE "Id" = {here.Room.RoomId} AND NOT "RelayUsed"
                """, Ct);
        }
        return new RoomAck(Ok);
    }

    private async Task<RoomAck> RelayAsync(string name, params object[] args)
    {
        if (presence.Find(Context.ConnectionId) is not { } here)
        {
            return new RoomAck(NotJoined);
        }
        if (!here.Room.Admitted)
        {
            return new RoomAck(NotAdmitted);
        }
        if (here.Room.PeerOf(here.Self.Role) is not { } peer)
        {
            return new RoomAck(NoPeer);
        }
        await Clients.Client(peer.ConnectionId).SendCoreAsync(name, args, Ct);
        return new RoomAck(Ok);
    }

    private async Task<RoomAck> JoinAsProviderAsync(Guid roomId)
    {
        var room = await db.RoomSessions.AsNoTracking()
            .Where(r => r.Id == roomId && r.ProviderId == ProviderId)
            .Select(r => new { r.AppointmentId, r.AdmittedAt, r.EndedAt })
            .SingleOrDefaultAsync(Ct);
        var row = room is null ? null : await RoomService.LoadAsync(db, ProviderId, room.AppointmentId, Ct);
        if (room is null || row is null)
        {
            return new RoomAck(NotFound);
        }
        if (room.EndedAt is not null)
        {
            return new RoomAck(RoomEnded);
        }
        var now = clock.GetUtcNow();
        if (RoomRules.Evaluate(RoomService.Facts(row, options), now).State != RoomState.Open)
        {
            return new RoomAck(NotOpen);
        }
        var participant = new RoomParticipant(Context.ConnectionId, Context, RoomRole.Provider, ProviderId, null);
        var (status, seat) = await TakeSeatAsync(roomId, participant, room.AdmittedAt is not null, room.AppointmentId);
        if (seat is null)
        {
            return new RoomAck(status);
        }
        return await AfterSeatAsync(roomId, async () =>
        {
            // An End that committed while this Join was on its way: the room is gone, so is the seat.
            var current = await db.RoomSessions.AsNoTracking().Where(r => r.Id == roomId).Select(r => new { r.EndedAt, r.StartedAt }).SingleAsync(Ct);
            if (current.EndedAt is not null)
            {
                return RoomEnded;
            }
            if (current.StartedAt is not null)
            {
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE "RoomSessions" SET "RejoinCount" = "RejoinCount" + 1 WHERE "Id" = {roomId}
                    """, Ct);
            }
            await signals.JoinedAsync(db, seat, RoomRole.Provider, now, Ct);
            return Ok;
        });
    }

    // The pass is checked before the seat (point in time, as on connect) and again under the room's row lock after it, so
    // a regenerate or an end that commits in between never leaves a voided pass seated: either its re-check finds the seat,
    // or this one finds the new link.
    private async Task<RoomAck> JoinAsPatientAsync(Guid roomId)
    {
        if (roomId != Pass.RoomId)
        {
            return new RoomAck(NotFound);
        }
        var now = clock.GetUtcNow();
        var state = await RoomService.StateForPassAsync(db, options, Pass, now, Ct);
        if (state is null)
        {
            Context.Abort();
            return new RoomAck(Revoked);
        }
        if (state != RoomState.Open)
        {
            return new RoomAck(NotOpen);
        }
        var admitted = await db.RoomSessions.AsNoTracking().Where(r => r.Id == roomId).Select(r => r.AdmittedAt).SingleOrDefaultAsync(Ct);
        var participant = new RoomParticipant(Context.ConnectionId, Context, RoomRole.Patient, null, Pass);
        var (status, seat) = await TakeSeatAsync(roomId, participant, admitted is not null, Pass.AppointmentId);
        if (seat is null)
        {
            return new RoomAck(status);
        }
        return await AfterSeatAsync(roomId, async () =>
        {
            // PatientJoinedAt (the first time with this link), the rejoin count once the call has started, and the audit, in
            // one transaction under the row lock a regenerate (ApplyToken) and an end also take.
            var valid = await db.InTransactionAsync(async ct =>
            {
                var room = (await db.RoomSessions.FromSql($"""SELECT * FROM "RoomSessions" WHERE "Id" = {roomId} FOR UPDATE""").ToListAsync(ct)).Single();
                if (room.EndedAt is not null || !RoomService.PassMatches(room, Pass))
                {
                    return false;
                }
                room.PatientJoinedAt ??= now;
                if (room.StartedAt is not null)
                {
                    room.RejoinCount++;
                }
                db.AuditEntries.Add(new AuditEntry
                {
                    Id = Guid.NewGuid(),
                    Action = RoomService.PatientJoinedAction,
                    FieldChanged = RoomService.AuditField,
                    NewValue = roomId.ToString(),
                    At = now,
                });
                await db.SaveChangesAsync(ct);
                return true;
            }, Ct);
            if (!valid)
            {
                await signals.RevokeAsync(participant, Ct);
                return Revoked;
            }
            await signals.JoinedAsync(db, seat, RoomRole.Patient, now, Ct);
            return Ok;
        });
    }

    // The room after taking the seat (with the ack's status), or a null room with the refusal. Joining another room first
    // leaves the current one; taking over one's own seat sends Replaced to the old connection.
    private async Task<(string Status, RoomSnapshot? Seat)> TakeSeatAsync(
        Guid roomId, RoomParticipant participant, bool admitted, Guid appointmentId)
    {
        var joined = presence.Join(roomId, participant, admitted, appointmentId);
        if (joined.LeftRoom is not null)
        {
            await signals.LeftAsync(joined.LeftRoom, participant, Ct);
        }
        switch (joined.Result)
        {
            case PresenceJoin.AlreadyIn:
                return (Ok, null);
            case PresenceJoin.Occupied:
                return (Occupied, null);
            case PresenceJoin.Gone:
                return (NotJoined, null);
            case PresenceJoin.Replaced:
                await signals.ReplacedAsync(roomId, joined.Replaced!, Ct);
                break;
        }
        await Groups.AddToGroupAsync(Context.ConnectionId, RoomSignals.Group(roomId), Ct);
        return (Ok, joined.Room);
    }

    // The work after the seat: a refusal (ended, revoked) or a failure frees the seat again, so nothing stays seated for a
    // connection whose Join did not finish.
    private async Task<RoomAck> AfterSeatAsync(Guid roomId, Func<Task<string>> work)
    {
        string status;
        try
        {
            status = await work();
        }
        catch
        {
            await FreeSeatAsync();
            throw;
        }
        if (status == RoomEnded)
        {
            await FreeSeatAsync();
        }
        return new RoomAck(status);
    }

    private async Task FreeSeatAsync()
    {
        if (presence.Leave(Context.ConnectionId) is { } left)
        {
            await signals.LeftAsync(left.Room, left.Left, CancellationToken.None);
        }
    }

    private Task<Guid?> AppointmentOfAsync(Guid roomId) =>
        db.RoomSessions.AsNoTracking()
            .Where(r => r.Id == roomId && r.ProviderId == ProviderId)
            .Select(r => (Guid?)r.AppointmentId)
            .SingleOrDefaultAsync(Ct);
}
