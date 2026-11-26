using Microsoft.AspNetCore.SignalR;

namespace Anamnys.Server.OwnRoom;

public enum RoomRole { Provider, Patient }

// Joined: the seat was free. AlreadyIn: this connection already holds it (nothing changes). Replaced: the same principal
// came back on a new connection and took its own seat over (the old connection is in the result). Occupied: someone else
// holds the seat. Gone: the connection closed while it was joining; it gets no seat.
public enum PresenceJoin { Joined, AlreadyIn, Replaced, Occupied, Gone }

// One hub connection in a room. Context lets the server disconnect it (a revoked, replaced or ended patient). ProviderId is
// set for the provider, Pass for the patient: they decide whether a new connection is the same principal coming back.
public sealed record RoomParticipant(string ConnectionId, HubCallerContext Context, RoomRole Role, Guid? ProviderId, RoomPass? Pass)
{
    public bool SamePrincipalAs(RoomParticipant other) =>
        Role == other.Role
        && (Role == RoomRole.Provider
            ? ProviderId is not null && ProviderId == other.ProviderId
            : Pass is not null && other.Pass is not null && Pass.RoomId == other.Pass.RoomId
                && string.Equals(Pass.LinkTag, other.Pass.LinkTag, StringComparison.Ordinal));
}

// Who is in a room right now. Pair: the provider and an admitted patient are both connected (the call can start).
// AppointmentId: the room's appointment once someone joined. ProviderRecording: the provider's own "recording" flag
// (SetRecording), cleared when the provider's seat is freed.
public sealed record RoomSnapshot(
    Guid RoomId, RoomParticipant? Provider, RoomParticipant? Patient, bool Admitted, Guid? AppointmentId = null, bool ProviderRecording = false)
{
    public bool Pair => Provider is not null && Patient is not null && Admitted;

    public RoomParticipant? PeerOf(RoomRole role) => role == RoomRole.Provider ? Patient : Provider;
}

public sealed record PresenceJoinResult(PresenceJoin Result, RoomSnapshot Room, RoomSnapshot? LeftRoom = null, RoomParticipant? Replaced = null);

// The signalling hub's live state, in memory and on this server only (design/specs/2026-11-21-own-room-call-design.md §3):
// at most one provider connection and one patient connection per room, whether the patient is admitted, and which room each
// connection is in. Nothing from SDP or ICE is kept here. Every change happens under one lock.
public sealed class RoomPresence
{
    private const string GoneKey = "room-presence-gone";
    private readonly Dictionary<Guid, Slots> _rooms = [];
    private readonly Dictionary<string, Guid> _roomOf = [];
    private readonly Lock _lock = new();

    // Takes the role's seat. A connection is in one room at a time: joining another room leaves the first (LeftRoom tells the
    // caller whom to notify). Admitted is the database's admission: it sets the room's flag when the patient joins (a
    // regenerated link cleared it there) and can only add to it when the provider joins.
    public PresenceJoinResult Join(Guid roomId, RoomParticipant participant, bool admitted, Guid? appointmentId = null)
    {
        lock (_lock)
        {
            if (participant.Context.ConnectionAborted.IsCancellationRequested || participant.Context.Items.ContainsKey(GoneKey))
            {
                return new PresenceJoinResult(PresenceJoin.Gone, Snapshot(roomId));
            }
            RoomSnapshot? left = null;
            if (_roomOf.TryGetValue(participant.ConnectionId, out var current) && current != roomId)
            {
                left = LeaveLocked(participant.ConnectionId)?.Room;
            }
            var slots = _rooms.TryGetValue(roomId, out var existing) ? existing : _rooms[roomId] = new Slots();
            var seat = participant.Role == RoomRole.Provider ? slots.Provider : slots.Patient;
            if (seat is not null && seat.ConnectionId == participant.ConnectionId)
            {
                return new PresenceJoinResult(PresenceJoin.AlreadyIn, Snapshot(roomId, slots), left);
            }
            if (seat is not null && !participant.SamePrincipalAs(seat))
            {
                return new PresenceJoinResult(PresenceJoin.Occupied, Snapshot(roomId, slots), left);
            }
            if (seat is not null)
            {
                // The replaced connection is gone from now on: in the grace before its disconnect it cannot take the seat back.
                _roomOf.Remove(seat.ConnectionId);
                seat.Context.Items[GoneKey] = true;
            }
            if (participant.Role == RoomRole.Provider)
            {
                slots.Provider = participant;
                slots.Admitted |= admitted;
            }
            else
            {
                slots.Patient = participant;
                slots.Admitted = admitted;
            }
            slots.AppointmentId ??= appointmentId;
            _roomOf[participant.ConnectionId] = roomId;
            return new PresenceJoinResult(seat is null ? PresenceJoin.Joined : PresenceJoin.Replaced, Snapshot(roomId, slots), left, seat);
        }
    }

    // The connection's room and its seat, or null when it is in none.
    public (RoomSnapshot Room, RoomParticipant Self)? Find(string connectionId)
    {
        lock (_lock)
        {
            if (!_roomOf.TryGetValue(connectionId, out var roomId) || !_rooms.TryGetValue(roomId, out var slots))
            {
                return null;
            }
            var self = slots.Provider?.ConnectionId == connectionId ? slots.Provider : slots.Patient!;
            return (Snapshot(roomId, slots), self);
        }
    }

    public RoomSnapshot? Get(Guid roomId)
    {
        lock (_lock)
        {
            return _rooms.TryGetValue(roomId, out var slots) ? Snapshot(roomId, slots) : null;
        }
    }

    // A patient is connected to the room and not admitted yet (the admission's precondition).
    public bool PatientWaiting(Guid roomId)
    {
        lock (_lock)
        {
            return _rooms.TryGetValue(roomId, out var slots) && slots.Patient is not null && !slots.Admitted;
        }
    }

    // Frees the connection's seat; returns the room as it is after (with who left), or null when it was in none.
    public (RoomSnapshot Room, RoomParticipant Left)? Leave(string connectionId)
    {
        lock (_lock)
        {
            return LeaveLocked(connectionId);
        }
    }

    // The connection closed: it leaves its seat and can never take one again, even from a Join still in flight.
    public (RoomSnapshot Room, RoomParticipant Left)? Disconnect(HubCallerContext context)
    {
        lock (_lock)
        {
            context.Items[GoneKey] = true;
            return LeaveLocked(context.ConnectionId);
        }
    }

    // An empty room keeps nothing: the next join reads the admission from the database.
    public RoomSnapshot SetAdmitted(Guid roomId, bool admitted)
    {
        lock (_lock)
        {
            if (!_rooms.TryGetValue(roomId, out var slots))
            {
                return new RoomSnapshot(roomId, null, null, admitted);
            }
            slots.Admitted = admitted;
            return Snapshot(roomId, slots);
        }
    }

    // The provider's own recording flag (hub SetRecording). Returns null when nobody is in the room.
    public RoomSnapshot? SetProviderRecording(Guid roomId, bool recording)
    {
        lock (_lock)
        {
            if (!_rooms.TryGetValue(roomId, out var slots))
            {
                return null;
            }
            slots.ProviderRecording = recording;
            return Snapshot(roomId, slots);
        }
    }

    // The room of an appointment, while someone is in it.
    public RoomSnapshot? FindByAppointment(Guid appointmentId)
    {
        lock (_lock)
        {
            return _rooms.Where(kv => kv.Value.AppointmentId == appointmentId).Select(kv => Snapshot(kv.Key, kv.Value)).FirstOrDefault();
        }
    }

    // Empties the room (ended); returns who was in it.
    public RoomSnapshot? Clear(Guid roomId)
    {
        lock (_lock)
        {
            if (!_rooms.Remove(roomId, out var slots))
            {
                return null;
            }
            foreach (var participant in new[] { slots.Provider, slots.Patient })
            {
                if (participant is not null)
                {
                    _roomOf.Remove(participant.ConnectionId);
                }
            }
            return Snapshot(roomId, slots);
        }
    }

    private (RoomSnapshot Room, RoomParticipant Left)? LeaveLocked(string connectionId)
    {
        if (!_roomOf.Remove(connectionId, out var roomId) || !_rooms.TryGetValue(roomId, out var slots))
        {
            return null;
        }
        RoomParticipant left;
        if (slots.Provider?.ConnectionId == connectionId)
        {
            left = slots.Provider;
            slots.Provider = null;
            slots.ProviderRecording = false;
        }
        else
        {
            left = slots.Patient!;
            slots.Patient = null;
        }
        var snapshot = Snapshot(roomId, slots);
        if (slots.Provider is null && slots.Patient is null)
        {
            _rooms.Remove(roomId);
        }
        return (snapshot, left);
    }

    private RoomSnapshot Snapshot(Guid roomId) =>
        _rooms.TryGetValue(roomId, out var slots) ? Snapshot(roomId, slots) : new RoomSnapshot(roomId, null, null, false);

    private static RoomSnapshot Snapshot(Guid roomId, Slots slots) =>
        new(roomId, slots.Provider, slots.Patient, slots.Admitted, slots.AppointmentId, slots.ProviderRecording);

    private sealed class Slots
    {
        public Guid? AppointmentId { get; set; }
        public bool ProviderRecording { get; set; }
        public RoomParticipant? Provider { get; set; }
        public RoomParticipant? Patient { get; set; }
        public bool Admitted { get; set; }
    }
}
