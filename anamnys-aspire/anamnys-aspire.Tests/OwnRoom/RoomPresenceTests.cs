using System.Security.Claims;
using Anamnys.Server.OwnRoom;
using FluentAssertions;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;

namespace Anamnys.Tests.OwnRoom;

// The hub's seats (design/specs/2026-11-21-own-room-call-design.md §3): one provider and one patient per room; the same
// person coming back takes its own seat over; anyone else gets Occupied; a connection that closed never gets a seat.
public class RoomPresenceTests
{
    private static readonly Guid Room = Guid.NewGuid();
    private static readonly Guid ProviderId = Guid.NewGuid();
    private static readonly RoomPass LinkA = new(Room, Guid.NewGuid(), DateTimeOffset.UtcNow.AddHours(1), "aaaaaaaaaaaaaaaa");

    [Fact]
    public void Join_AnotherPersonInAHeldSeat_IsOccupied_ForEitherRole()
    {
        // Arrange
        var presence = new RoomPresence();
        presence.Join(Room, Provider(ProviderId), false);
        presence.Join(Room, Patient(LinkA), false);

        // Act
        var otherProvider = presence.Join(Room, Provider(Guid.NewGuid()), false);
        var otherLink = presence.Join(Room, Patient(LinkA with { LinkTag = "bbbbbbbbbbbbbbbb" }), false);
        var otherRoomsPass = presence.Join(Room, Patient(LinkA with { RoomId = Guid.NewGuid() }), false);

        // Assert
        new[] { otherProvider, otherLink, otherRoomsPass }.Should().OnlyContain(j => j.Result == PresenceJoin.Occupied);
        presence.Get(Room)!.Provider!.ProviderId.Should().Be(ProviderId);
    }

    [Fact]
    public void Join_SamePersonOnANewConnection_ReplacesTheOldOne_WhoseLeaveThenChangesNothing()
    {
        // Arrange
        var presence = new RoomPresence();
        var oldProvider = Provider(ProviderId);
        var oldPatient = Patient(LinkA);
        presence.Join(Room, oldProvider, false);
        presence.Join(Room, oldPatient, true);

        // Act
        var provider = presence.Join(Room, Provider(ProviderId), false);
        var patient = presence.Join(Room, Patient(LinkA), true);
        // In the grace before their disconnect, the replaced connections try to take the seats back.
        var oldPatientBack = presence.Join(Room, oldPatient, true);
        var oldProviderBack = presence.Join(Room, oldProvider, false);
        var lateLeave = presence.Disconnect(oldPatient.Context);

        // Assert
        (provider.Result, provider.Replaced).Should().Be((PresenceJoin.Replaced, oldProvider));
        (patient.Result, patient.Replaced).Should().Be((PresenceJoin.Replaced, oldPatient));
        (oldPatientBack.Result, oldProviderBack.Result).Should().Be((PresenceJoin.Gone, PresenceJoin.Gone));
        presence.Find(oldPatient.ConnectionId).Should().BeNull();
        lateLeave.Should().BeNull();
        presence.Get(Room)!.Pair.Should().BeTrue();
    }

    [Fact]
    public void Join_TheSameConnectionAgain_IsAlreadyIn()
    {
        // Arrange
        var presence = new RoomPresence();
        var patient = Patient(LinkA);
        presence.Join(Room, patient, false);

        // Act
        var again = presence.Join(Room, patient, false);

        // Assert
        again.Result.Should().Be(PresenceJoin.AlreadyIn);
    }

    [Fact]
    public void Join_AfterTheConnectionClosed_IsGone_AndLeavesNoSeat()
    {
        // Arrange: the disconnect ran while the Join was still reading the database.
        var presence = new RoomPresence();
        var patient = Patient(LinkA);
        presence.Disconnect(patient.Context);
        var aborted = Provider(ProviderId, aborted: true);

        // Act
        var late = presence.Join(Room, patient, false);
        var abortedJoin = presence.Join(Room, aborted, false);

        // Assert
        late.Result.Should().Be(PresenceJoin.Gone);
        abortedJoin.Result.Should().Be(PresenceJoin.Gone);
        presence.Get(Room).Should().BeNull();
        presence.Join(Room, Patient(LinkA), false).Result.Should().Be(PresenceJoin.Joined);
    }

    [Fact]
    public void Admission_FollowsThePatientsJoin_AndARevokeClearsIt()
    {
        // Arrange
        var presence = new RoomPresence();
        presence.Join(Room, Provider(ProviderId), false);
        var first = Patient(LinkA);
        presence.Join(Room, first, false);

        // Act
        var waiting = presence.PatientWaiting(Room);
        presence.SetAdmitted(Room, true);
        var admittedWaiting = presence.PatientWaiting(Room);
        presence.Leave(first.ConnectionId);
        presence.SetAdmitted(Room, false);
        var next = presence.Join(Room, Patient(LinkA with { LinkTag = "cccccccccccccccc" }), false);

        // Assert
        waiting.Should().BeTrue();
        admittedWaiting.Should().BeFalse();
        next.Room.Admitted.Should().BeFalse();
        presence.PatientWaiting(Room).Should().BeTrue();
    }

    private static RoomParticipant Provider(Guid providerId, bool aborted = false)
    {
        var context = new FakeContext(aborted);
        return new RoomParticipant(context.ConnectionId, context, RoomRole.Provider, providerId, null);
    }

    private static RoomParticipant Patient(RoomPass pass)
    {
        var context = new FakeContext(false);
        return new RoomParticipant(context.ConnectionId, context, RoomRole.Patient, null, pass);
    }

    private sealed class FakeContext(bool aborted) : HubCallerContext
    {
        public override string ConnectionId { get; } = Guid.NewGuid().ToString("N");
        public override string? UserIdentifier => null;
        public override ClaimsPrincipal? User => null;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features { get; } = new FeatureCollection();
        public override CancellationToken ConnectionAborted => aborted ? new CancellationToken(true) : CancellationToken.None;

        public override void Abort()
        {
        }
    }
}
