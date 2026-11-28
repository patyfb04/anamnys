using System.Net;
using Anamnys.Server.OwnRoom;
using Anamnys.Tests.Auth;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using static Anamnys.Tests.OwnRoom.RoomScene;

namespace Anamnys.Tests.OwnRoom;

// design/specs/2026-11-21-own-room-call-design.md §3 (signalling hub /hubs/room) and §6. The realm checks run against the
// running app (no database read happens before them); the room behaviour runs a real SignalR client against the hub on an
// in-process Kestrel host over a scratch database (RoomHubHost).
[Collection(SharedAppHostCollection.Name)]
public class RoomHubTests(SharedAppHostFixture fixture)
{
    private static readonly Uri ProviderBaseAddress = new("http://localhost:5273/");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string PatientOffer = "v=0 o=- patient-offer-marker";

    [Theory]
    [InlineData("/hubs/room/negotiate?negotiateVersion=1")]
    [InlineData("/hubs/room/negotiate?negotiateVersion=1&role=patient")]
    public async Task Negotiate_WithoutSessionOrRoomCookie_Returns401(string path)
    {
        // Arrange
        using var client = new HttpClient { BaseAddress = ProviderBaseAddress };
        await BrowserSession.WaitForDevServerAsync(client, "/provider/", Ct);

        // Act
        using var response = await client.PostAsync(path, null, Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Negotiate_WithOwnersRealmCookie_Returns401()
    {
        // Arrange: a live owners session (positive control on /api/admin/probe).
        using var session = await BrowserSession.LoginAsync(
            new Uri("http://localhost:5276/"), "/admin/", "owner", "dev.owner@anamnys.local", "SupportStaff!2026Dev", Ct);
        using var probe = await session.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/admin/probe"), Ct);
        probe.StatusCode.Should().Be(HttpStatusCode.OK);

        // Act
        using var response = await session.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/hubs/room/negotiate?negotiateVersion=1"), Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Connect_PatientWithoutAValidPass_IsRejected_AndAProviderCannotJoinAnotherProvidersRoom()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var (roomId, pass) = await PassAsync(s);
        var strangerRoom = await StrangerRoomAsync(s);
        await using var host = await RoomHubHost.StartAsync(s, InWindow, Ct);
        var forged = RoomCookie.Protect(s.DataProtection, new RoomPass(roomId, s.Appointment, EndsAt.AddMinutes(30), "0000000000000000"));

        // Act
        var noCookie = async () => await host.PatientAsync(null, Ct);
        var wrongTag = async () => await host.PatientAsync(forged, Ct);
        var otherKeys = async () => await host.PatientAsync(RoomCookie.Protect(new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider(),
            RoomCookie.Unprotect(s.DataProtection, pass, InWindow)!), Ct);
        await using var stranger = await host.ProviderAsync(s.OtherProvider, Ct);
        var foreignJoin = await stranger.AckAsync("Join", Ct, roomId);
        var unknownJoin = await stranger.AckAsync("Join", Ct, Guid.NewGuid());
        var ownJoin = await stranger.AckAsync("Join", Ct, strangerRoom);
        await using var patient = await host.PatientAsync(pass, Ct);
        var otherRoomJoin = await patient.AckAsync("Join", Ct, strangerRoom);

        // Assert
        (await noCookie.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await wrongTag.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await otherKeys.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        foreignJoin.Should().Be("not_found");
        unknownJoin.Should().Be("not_found");
        ownJoin.Should().Be("ok");
        otherRoomJoin.Should().Be("not_found");
    }

    [Fact]
    public async Task Connect_ProviderSessionAsPatient_IsDisconnected_AndAPatientPassWithoutTheRole_Is401()
    {
        // Arrange: each credential on the other role's connection.
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var (_, pass) = await PassAsync(s);
        await using var host = await RoomHubHost.StartAsync(s, InWindow, Ct);

        // Act
        await using var providerAsPatient = await RoomClient.ConnectAsync(new Uri(host.BaseAddress, "/hubs/room?role=patient"),
            o => o.Headers[RoomHubHost.ProviderHeader] = s.Provider.ToString(), Ct);
        var patientAsProvider = async () => await RoomClient.ConnectAsync(new Uri(host.BaseAddress, "/hubs/room"),
            o => o.Headers["Cookie"] = $"{RoomCookie.Name}={pass}", Ct);

        // Assert: the room pass is read only with ?role=patient, so without it there is no principal at all.
        await providerAsPatient.WaitClosedAsync(Ct);
        (await patientAsProvider.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task PatientSignalling_IsNotRelayedBeforeAdmission_ThenFlowsBothWays_AndTheCallFieldsAreSet()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var (roomId, pass) = await PassAsync(s);
        await using var host = await RoomHubHost.StartAsync(s, InWindow, Ct);
        await using var provider = await host.ProviderAsync(s.Provider, Ct);
        await using var patient = await host.PatientAsync(pass, Ct);

        // Act: the provider is in the room; the patient joins and tries to signal before being admitted.
        var providerJoin = await provider.AckAsync("Join", Ct, roomId);
        var patientJoin = await patient.AckAsync("Join", Ct, roomId);
        await provider.WaitAsync("PatientWaiting", Ct);
        var earlyOffer = await patient.AckAsync("Offer", Ct, PatientOffer, false);
        var earlyIce = await patient.AckAsync("IceCandidate", Ct, new RoomIceCandidate("candidate:1 1 udp 1 192.0.2.1 5000 typ host", "0", 0, null));
        var providerEarly = await provider.AckAsync("Offer", Ct, "v=0 provider-early", false);
        var afterAdmitClock = InWindow.AddMinutes(1);
        host.Clock.SetUtcNow(afterAdmitClock);
        var admit = await provider.AckAsync("Admit", Ct);
        await patient.WaitAsync("Admitted", Ct);
        var providerSawPatient = await provider.WaitAsync("PeerJoined", Ct);
        var patientSawProvider = await patient.WaitAsync("PeerJoined", Ct);
        var offer = await provider.AckAsync("Offer", Ct, "v=0 provider-offer", false);
        var answer = await patient.AckAsync("Answer", Ct, "v=0 patient-answer");
        var ice = await patient.AckAsync("IceCandidate", Ct, new RoomIceCandidate("candidate:2 1 udp 1 192.0.2.2 5001 typ relay", "0", 0, "frag"));
        var relay = await patient.AckAsync("ReportRelay", Ct, true);

        // Assert
        (providerJoin, patientJoin).Should().Be(("ok", "ok"));
        earlyOffer.Should().Be("not_admitted");
        earlyIce.Should().Be("not_admitted");
        providerEarly.Should().Be("not_admitted");
        admit.Should().Be("ok");
        (providerSawPatient, patientSawProvider).Should().Be(("patient", "provider"));
        (offer, answer, ice, relay).Should().Be(("ok", "ok", "ok", "ok"));
        (await patient.WaitAsync("Offer", Ct)).Should().Be("v=0 provider-offer");
        (await provider.WaitAsync("Answer", Ct)).Should().Be("v=0 patient-answer");
        (await provider.WaitAsync("IceCandidate", Ct)).Should().Contain("typ relay").And.Contain("\"usernameFragment\":\"frag\"");
        provider.Names.Should().NotContain("Offer", "the patient's offer before admission is dropped")
            .And.ContainSingle(n => n == "IceCandidate");
        patient.Names.Count(n => n == "Offer").Should().Be(1, "the provider's offer before admission is dropped too");
        await using var db = s.CreateDbContext();
        var room = await db.RoomSessions.AsNoTracking().SingleAsync(r => r.Id == roomId, Ct);
        room.PatientJoinedAt.Should().Be(InWindow);
        room.AdmittedAt.Should().Be(afterAdmitClock);
        room.StartedAt.Should().Be(afterAdmitClock);
        room.RelayUsed.Should().BeTrue();
        room.RejoinCount.Should().Be(0);
        var audits = (await db.AuditEntries.AsNoTracking().Where(a => a.Action.StartsWith("room_")).OrderBy(a => a.At).ToListAsync(Ct))
            .Select(a => $"{a.Action} {a.NewValue} {a.ActorId}");
        audits.Should().Equal($"room_link_issued {roomId} provider {s.Provider}", $"room_patient_joined {roomId} ",
            $"room_patient_admitted {roomId} {s.Provider}");
        (await s.CountAsync("""SELECT count(*) FROM "RoomSessions" r WHERE strpos(row_to_json(r)::text, 'marker') > 0""", Ct)).Should().Be(0);
        (await s.CountAsync("""SELECT count(*) FROM "AuditEntries" a WHERE strpos(row_to_json(a)::text, 'v=0') > 0""", Ct)).Should().Be(0);
    }

    // Another person in a held seat gets "occupied": RoomPresenceTests (a second valid pass with another link cannot exist).
    [Fact]
    public async Task ReturningParticipants_TakeTheirOwnSeatsOver_TheOldConnectionsGetReplaced_AndTheAdmittedPatientIsReadmitted()
    {
        // Arrange: a started call; then each side opens a new connection (a reload, a network switch) before the old one died.
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var (roomId, pass) = await PassAsync(s);
        await using var host = await RoomHubHost.StartAsync(s, InWindow, Ct);
        await using var provider = await host.ProviderAsync(s.Provider, Ct);
        await using var patient = await host.PatientAsync(pass, Ct);
        await provider.AckAsync("Join", Ct, roomId);
        await patient.AckAsync("Join", Ct, roomId);
        await provider.AckAsync("Admit", Ct);
        await provider.WaitAsync("PeerJoined", Ct);
        await using var patientAgain = await host.PatientAsync(pass, Ct);
        await using var providerAgain = await host.ProviderAsync(s.Provider, Ct);

        // Act
        var patientTakeover = await patientAgain.AckAsync("Join", Ct, roomId);
        await patient.WaitAsync("Replaced", Ct);
        await patient.WaitClosedAsync(host.Clock, Ct);
        await patientAgain.WaitAsync("Admitted", Ct);
        var providerSawNewPatient = await provider.WaitAsync("PeerJoined", Ct, occurrence: 2);
        var providerTakeover = await providerAgain.AckAsync("Join", Ct, roomId);
        await provider.WaitAsync("Replaced", Ct);
        var newPairForPatient = await patientAgain.WaitAsync("PeerJoined", Ct, occurrence: 2);
        var offer = await providerAgain.AckAsync("Offer", Ct, "v=0 offer-after-takeover", false);
        var oldProviderOffer = await provider.AckAsync("Offer", Ct, "v=0 stale", false);

        // Assert
        patientTakeover.Should().Be("ok");
        providerSawNewPatient.Should().Be("patient");
        providerTakeover.Should().Be("ok");
        newPairForPatient.Should().Be("provider");
        offer.Should().Be("ok");
        (await patientAgain.WaitAsync("Offer", Ct)).Should().Be("v=0 offer-after-takeover");
        oldProviderOffer.Should().Be("not_joined");
        patientAgain.Names.Should().NotContain("Replaced");
        provider.Names.Should().NotContain("PeerLeft", "the takeover is not a departure");
        await using var db = s.CreateDbContext();
        (await db.RoomSessions.AsNoTracking().SingleAsync(r => r.Id == roomId, Ct)).RejoinCount.Should().Be(2);
    }

    [Fact]
    public async Task AdmissionThenRegeneratedLink_TheNewPassHolderWaitsAgain_AndNothingIsRelayed()
    {
        // Arrange: a started call with the first link.
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var (roomId, pass) = await PassAsync(s);
        await using var host = await RoomHubHost.StartAsync(s, InWindow, Ct);
        await using var provider = await host.ProviderAsync(s.Provider, Ct);
        await using var patient = await host.PatientAsync(pass, Ct);
        await provider.AckAsync("Join", Ct, roomId);
        await patient.AckAsync("Join", Ct, roomId);
        await provider.AckAsync("Admit", Ct);
        await provider.WaitAsync("PeerJoined", Ct);
        await using var db = s.CreateDbContext();

        // Act: the provider regenerates the link; whoever verifies with the new one joins.
        var regenerated = await ExecuteAsync(http => RoomEndpoints.LinkAsync(http, db, Options, s.DataProtection, Portal, s.Provider, s.Appointment,
            true, InWindow, Ct, host.Signals));
        await patient.WaitAsync("Ended", Ct);
        var fresh = regenerated.Json.GetProperty("url").GetString()!.Split('/')[^1];
        var newPass = RoomCookie.Protect(s.DataProtection, new RoomPass(roomId, s.Appointment, EndsAt.AddMinutes(30), RoomTokens.LinkTag(RoomTokens.Hash(fresh))));
        await using var stranger = await host.PatientAsync(newPass, Ct);
        var join = await stranger.AckAsync("Join", Ct, roomId);
        await provider.WaitAsync("PatientWaiting", Ct, occurrence: 2);
        var offer = await stranger.AckAsync("Offer", Ct, PatientOffer, false);
        var providerOffer = await provider.AckAsync("Offer", Ct, "v=0 provider", false);
        var relay = await stranger.AckAsync("ReportRelay", Ct, true);

        // Assert
        join.Should().Be("ok");
        (offer, providerOffer, relay).Should().Be(("not_admitted", "not_admitted", "not_admitted"));
        stranger.Names.Should().NotContain("Admitted").And.NotContain("PeerJoined").And.NotContain("Offer");
        var room = await db.RoomSessions.AsNoTracking().SingleAsync(r => r.Id == roomId, Ct);
        room.AdmittedAt.Should().BeNull();
        room.StartedAt.Should().Be(InWindow, "the call's history stays");
        room.RelayUsed.Should().BeFalse();
    }

    [Fact]
    public async Task Admit_WhenThePatientLeft_IsPatientNotWaiting_OnTheHubAndTheRestRoute_SoNobodyIsPreAdmitted()
    {
        // Arrange: the patient joined (PatientJoinedAt is set) and left before the provider admitted.
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var (roomId, pass) = await PassAsync(s);
        await using var host = await RoomHubHost.StartAsync(s, InWindow, Ct);
        await using var provider = await host.ProviderAsync(s.Provider, Ct);
        var patient = await host.PatientAsync(pass, Ct);
        await provider.AckAsync("Join", Ct, roomId);
        await patient.AckAsync("Join", Ct, roomId);
        await patient.DisposeAsync();
        await provider.WaitAsync("PeerLeft", Ct);
        await using var db = s.CreateDbContext();

        // Act
        var hubAdmit = await provider.AckAsync("Admit", Ct);
        var restAdmit = await ExecuteAsync(http => RoomEndpoints.AdmitAsync(http, db, Options, Turn, s.Provider, s.Appointment, InWindow, Ct, host.Signals));

        // Assert
        hubAdmit.Should().Be("patient_not_waiting");
        restAdmit.Code.Should().Be((409, "patient_not_waiting"));
        (await db.RoomSessions.AsNoTracking().SingleAsync(r => r.Id == roomId, Ct)).AdmittedAt.Should().BeNull();
    }

    [Fact]
    public async Task Recording_ReachesTheAdmittedPatient_FromTheProviderAndFromTheServersOpenRecording_WhichTheClientCannotTurnOff()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var (roomId, pass) = await PassAsync(s);
        await using var host = await RoomHubHost.StartAsync(s, InWindow, Ct);
        await using var provider = await host.ProviderAsync(s.Provider, Ct);
        await using var patient = await host.PatientAsync(pass, Ct);
        await provider.AckAsync("Join", Ct, roomId);
        await patient.AckAsync("Join", Ct, roomId);
        async Task ServerRecordingChangedAsync()
        {
            // What TranscriptionHub (begin, finalise) and the buffer sweeper do once a session recording opens or closes.
            foreach (var listener in host.RecordingListeners)
            {
                await listener.RecordingChangedAsync(s.Provider, s.Appointment, Ct);
            }
        }

        // Act
        var beforeAdmission = await provider.AckAsync("SetRecording", Ct, true);
        await provider.AckAsync("Admit", Ct);
        var onAdmission = await patient.WaitAsync("Recording", Ct);
        await provider.AckAsync("SetRecording", Ct, false);
        var providerOff = await patient.WaitAsync("Recording", Ct, occurrence: 2);
        var recordingId = Guid.NewGuid();
        host.Buffers.Begin(recordingId, Anamnys.Server.LiveSession.LiveRecordings.NewMeta(s.Provider, s.Patient, s.Appointment, "DAP", "pt",
            "session", Anamnys.Server.LiveSession.RecordingSources.Room, InWindow));
        await ServerRecordingChangedAsync();
        var serverOn = await patient.WaitAsync("Recording", Ct, occurrence: 3);
        await provider.AckAsync("SetRecording", Ct, false);
        var bypass = await patient.WaitAsync("Recording", Ct, occurrence: 4);
        await using var back = await host.PatientAsync(pass, Ct);
        await back.AckAsync("Join", Ct, roomId);
        await back.WaitAsync("Admitted", Ct);
        var onRejoin = await back.WaitAsync("Recording", Ct);
        host.Buffers.Take(recordingId, s.Provider)!.Audio.Destroy();
        await ServerRecordingChangedAsync();
        var finalised = await back.WaitAsync("Recording", Ct, occurrence: 2);
        var patientSets = await back.AckAsync("SetRecording", Ct, true);

        // Assert
        beforeAdmission.Should().Be("ok");
        patient.Events.TakeWhile(e => e.Name != "Admitted").Should().NotContain(e => e.Name == "Recording", "a waiting patient is told nothing");
        (onAdmission, providerOff, serverOn, bypass).Should().Be(("true", "false", "true", "true"));
        (onRejoin, finalised).Should().Be(("true", "false"));
        patientSets.Should().Be("forbidden");
    }

    [Fact]
    public async Task CopyingTheLinkDuringACall_StoresNothing_AndNeverTouchesTheRoomsAdmission()
    {
        // Arrange: a started call. The database's AdmittedAt is then blanked behind the hub's back: the state a copy racing an
        // admit could read (the copy read null, the admit committed after). Only a stored token may re-sync admission.
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var (roomId, pass) = await PassAsync(s);
        await using var host = await RoomHubHost.StartAsync(s, InWindow, Ct);
        await using var provider = await host.ProviderAsync(s.Provider, Ct);
        await using var patient = await host.PatientAsync(pass, Ct);
        await provider.AckAsync("Join", Ct, roomId);
        await patient.AckAsync("Join", Ct, roomId);
        await provider.AckAsync("Admit", Ct);
        await patient.WaitAsync("PeerJoined", Ct);
        await s.Db.ExecuteAsync("""UPDATE "RoomSessions" SET "AdmittedAt" = NULL WHERE "Id" = @r""", Ct, ("r", roomId));
        await using var db = s.CreateDbContext();

        // Act
        var copy = await ExecuteAsync(http => RoomEndpoints.LinkAsync(http, db, Options, s.DataProtection, Portal, s.Provider, s.Appointment, false,
            InWindow, Ct, host.Signals));
        var offer = await provider.AckAsync("Offer", Ct, "v=0 after-copy", false);

        // Assert
        copy.Status.Should().Be(200);
        offer.Should().Be("ok", "a copy stored no token, so the call keeps its admission");
        (await patient.WaitAsync("Offer", Ct)).Should().Be("v=0 after-copy");
        patient.Names.Should().NotContain("Ended");
        (await s.CountAsync("""SELECT count(*) FROM "AuditEntries" WHERE "Action" = 'room_link_issued'""", Ct)).Should().Be(1);
    }

    [Fact]
    public async Task SmallEdges_PatientCannotAdmitOrEnd_LeaveWithoutSeat_RepeatedJoinChangesNothing_RelayNeedsACall()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var (roomId, pass) = await PassAsync(s);
        await using var host = await RoomHubHost.StartAsync(s, InWindow, Ct);
        await using var provider = await host.ProviderAsync(s.Provider, Ct);
        await using var patient = await host.PatientAsync(pass, Ct);

        // Act
        var leaveFirst = await patient.AckAsync("Leave", Ct);
        var providerRelayAlone = await provider.AckAsync("Join", Ct, roomId) is "ok" ? await provider.AckAsync("ReportRelay", Ct, true) : "join failed";
        var joins = new[] { await patient.AckAsync("Join", Ct, roomId), await patient.AckAsync("Join", Ct, roomId) };
        await provider.WaitAsync("PatientWaiting", Ct);
        var patientAdmit = await patient.AckAsync("Admit", Ct);
        var patientEnd = await patient.AckAsync("End", Ct);
        await provider.AckAsync("Admit", Ct);
        await provider.WaitAsync("PeerJoined", Ct);
        var joinDuringCall = await patient.AckAsync("Join", Ct, roomId);
        var providerJoinAgain = await provider.AckAsync("Join", Ct, roomId);
        var relayInCall = await patient.AckAsync("ReportRelay", Ct, false);

        // Assert
        leaveFirst.Should().Be("not_joined");
        providerRelayAlone.Should().Be("not_admitted");
        joins.Should().Equal("ok", "ok");
        (patientAdmit, patientEnd).Should().Be(("forbidden", "forbidden"));
        (joinDuringCall, providerJoinAgain, relayInCall).Should().Be(("ok", "ok", "ok"));
        provider.Names.Count(n => n == "PeerJoined").Should().Be(1, "a repeated Join sends nothing");
        provider.Names.Count(n => n == "PatientWaiting").Should().Be(1);
        (await s.CountAsync("""SELECT count(*) FROM "AuditEntries" WHERE "Action" = 'room_patient_joined'""", Ct)).Should().Be(1);
        await using var db = s.CreateDbContext();
        var room = await db.RoomSessions.AsNoTracking().SingleAsync(r => r.Id == roomId, Ct);
        (room.RejoinCount, room.RelayUsed).Should().Be((0, false));
    }

    [Fact]
    public async Task PatientLeavesAndRejoins_AfterTheStart_TheProviderSeesIt_AndTheRejoinIsCounted()
    {
        // Arrange: a started call (admitted through the REST endpoint, which signals the hub too).
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var (roomId, pass) = await PassAsync(s);
        await using var host = await RoomHubHost.StartAsync(s, InWindow, Ct);
        await using var provider = await host.ProviderAsync(s.Provider, Ct);
        var patient = await host.PatientAsync(pass, Ct);
        await provider.AckAsync("Join", Ct, roomId);
        await patient.AckAsync("Join", Ct, roomId);
        await using (var db = s.CreateDbContext())
        {
            (await ExecuteAsync(http => RoomEndpoints.AdmitAsync(http, db, Options, Turn, s.Provider, s.Appointment, InWindow, Ct, host.Signals)))
                .Status.Should().Be(200);
        }
        await provider.WaitAsync("PeerJoined", Ct);

        // Act: the patient closes the tab, then comes back with the same pass.
        await patient.DisposeAsync();
        var left = await provider.WaitAsync("PeerLeft", Ct);
        await using var back = await host.PatientAsync(pass, Ct);
        var rejoin = await back.AckAsync("Join", Ct, roomId);
        await back.WaitAsync("Admitted", Ct);
        var again = await provider.WaitAsync("PeerJoined", Ct, occurrence: 2);
        var providerLeave = await provider.AckAsync("Leave", Ct);
        var patientSawLeave = await back.WaitAsync("PeerLeft", Ct);

        // Assert
        left.Should().Be("patient");
        rejoin.Should().Be("ok");
        again.Should().Be("patient");
        providerLeave.Should().Be("ok");
        patientSawLeave.Should().Be("provider");
        await using var check = s.CreateDbContext();
        var room = await check.RoomSessions.AsNoTracking().SingleAsync(r => r.Id == roomId, Ct);
        room.RejoinCount.Should().Be(1);
        room.PatientJoinedAt.Should().Be(InWindow);
        (await s.CountAsync("""SELECT count(*) FROM "AuditEntries" WHERE "Action" = 'room_patient_joined'""", Ct)).Should().Be(2);
    }

    [Fact]
    public async Task RegeneratingTheLink_SendsEndedRevokedToThePatient_AndDisconnectsIt()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var (roomId, pass) = await PassAsync(s);
        await using var host = await RoomHubHost.StartAsync(s, InWindow, Ct);
        await using var provider = await host.ProviderAsync(s.Provider, Ct);
        await using var patient = await host.PatientAsync(pass, Ct);
        await provider.AckAsync("Join", Ct, roomId);
        await patient.AckAsync("Join", Ct, roomId);

        // Act: a plain copy changes nothing; a regenerate revokes the patient's pass.
        await using var db = s.CreateDbContext();
        var copy = await ExecuteAsync(http => RoomEndpoints.LinkAsync(http, db, Options, s.DataProtection, Portal, s.Provider, s.Appointment, false,
            InWindow, Ct, host.Signals));
        var copiedOffer = await patient.AckAsync("Offer", Ct, PatientOffer, false);
        var regenerated = await ExecuteAsync(http => RoomEndpoints.LinkAsync(http, db, Options, s.DataProtection, Portal, s.Provider, s.Appointment,
            true, InWindow, Ct, host.Signals));
        var reason = await patient.WaitAsync("Ended", Ct);
        await patient.WaitClosedAsync(host.Clock, Ct);
        var providerSaw = await provider.WaitAsync("PeerLeft", Ct);
        var reconnect = async () => await host.PatientAsync(pass, Ct);

        // Assert
        (copy.Status, regenerated.Status).Should().Be((200, 200));
        copiedOffer.Should().Be("not_admitted", "the copy left the patient in the room");
        reason.Should().Be("revoked");
        providerSaw.Should().Be("patient");
        (await reconnect.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task EndingTheRoom_SendsEndedToBoth_DisconnectsThePatient_AndNoOneCanJoinAgain()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var (roomId, pass) = await PassAsync(s);
        await using var host = await RoomHubHost.StartAsync(s, InWindow, Ct);
        await using var provider = await host.ProviderAsync(s.Provider, Ct);
        await using var patient = await host.PatientAsync(pass, Ct);
        await provider.AckAsync("Join", Ct, roomId);
        await patient.AckAsync("Join", Ct, roomId);
        await provider.AckAsync("Admit", Ct);
        await provider.WaitAsync("PeerJoined", Ct);

        // Act
        var end = await provider.AckAsync("End", Ct);
        var patientReason = await patient.WaitAsync("Ended", Ct);
        var providerReason = await provider.WaitAsync("Ended", Ct);
        await patient.WaitClosedAsync(host.Clock, Ct);
        var providerRejoin = await provider.AckAsync("Join", Ct, roomId);
        var reconnect = async () => await host.PatientAsync(pass, Ct);

        // Assert
        end.Should().Be("ok");
        (patientReason, providerReason).Should().Be(("ended", "ended"));
        providerRejoin.Should().Be("ended");
        (await reconnect.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        await using var db = s.CreateDbContext();
        (await db.RoomSessions.AsNoTracking().SingleAsync(r => r.Id == roomId, Ct)).EndedAt.Should().Be(InWindow);
        (await s.CountAsync("""SELECT count(*) FROM "AuditEntries" WHERE "Action" = 'room_ended'""", Ct)).Should().Be(1);
    }

    [Fact]
    public async Task Join_BeforeTheWindowOpens_IsNotOpen_ForTheProvider_AndThePatientCannotConnect()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var (roomId, pass) = await PassAsync(s);
        await using var host = await RoomHubHost.StartAsync(s, BeforeWindow, Ct);
        await using var provider = await host.ProviderAsync(s.Provider, Ct);

        // Act
        var early = await provider.AckAsync("Join", Ct, roomId);
        var patient = async () => await host.PatientAsync(pass, Ct);
        var admit = await provider.AckAsync("Admit", Ct);

        // Assert
        early.Should().Be("not_open");
        admit.Should().Be("not_joined");
        (await patient.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Offer_RestartTrue_RelaysRestartFlag()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var (roomId, pass) = await PassAsync(s);
        await using var host = await RoomHubHost.StartAsync(s, InWindow, Ct);
        await using var provider = await host.ProviderAsync(s.Provider, Ct);
        await using var patient = await host.PatientAsync(pass, Ct);
        await PairAsync(provider, patient, roomId);

        // Act
        var ack = await provider.AckAsync("Offer", Ct, "v=0 restart-offer", true);

        // Assert
        ack.Should().Be("ok");
        (await patient.WaitAsync("Offer", Ct)).Should().Be("v=0 restart-offer");
        (await patient.WaitAsync("OfferRestart", Ct)).Should().Be("true");
    }

    [Fact]
    public async Task Offer_RestartFalse_RelaysRestartFalse()
    {
        // Arrange: a first offer, not a restart. (SignalR binds by argument count: a call with the SDP alone fails on the
        // server, so the client sends the flag explicitly.)
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var (roomId, pass) = await PassAsync(s);
        await using var host = await RoomHubHost.StartAsync(s, InWindow, Ct);
        await using var provider = await host.ProviderAsync(s.Provider, Ct);
        await using var patient = await host.PatientAsync(pass, Ct);
        await PairAsync(provider, patient, roomId);

        // Act
        var ack = await provider.AckAsync("Offer", Ct, "v=0 plain-offer", false);

        // Assert
        ack.Should().Be("ok");
        (await patient.WaitAsync("Offer", Ct)).Should().Be("v=0 plain-offer");
        (await patient.WaitAsync("OfferRestart", Ct)).Should().Be("false");
    }

    [Fact]
    public async Task SetVideoPaused_Paired_RelaysToOtherSeat()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var (roomId, pass) = await PassAsync(s);
        await using var host = await RoomHubHost.StartAsync(s, InWindow, Ct);
        await using var provider = await host.ProviderAsync(s.Provider, Ct);
        await using var patient = await host.PatientAsync(pass, Ct);
        await PairAsync(provider, patient, roomId);

        // Act
        var fromPatient = await patient.AckAsync("SetVideoPaused", Ct, true, true);
        var fromProvider = await provider.AckAsync("SetVideoPaused", Ct, true, false);

        // Assert
        (fromPatient, fromProvider).Should().Be(("ok", "ok"));
        (await provider.WaitAsync("VideoPaused", Ct)).Should().Be("true,true");
        (await patient.WaitAsync("VideoPaused", Ct)).Should().Be("true,false");
        provider.Names.Count(n => n == "VideoPaused").Should().Be(1, "the sender gets no echo");
        patient.Names.Count(n => n == "VideoPaused").Should().Be(1);
    }

    [Fact]
    public async Task SetVideoPaused_PatientNotAdmitted_ReturnsNotAdmitted()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var (roomId, pass) = await PassAsync(s);
        await using var host = await RoomHubHost.StartAsync(s, InWindow, Ct);
        await using var provider = await host.ProviderAsync(s.Provider, Ct);
        await using var patient = await host.PatientAsync(pass, Ct);
        await provider.AckAsync("Join", Ct, roomId);
        await patient.AckAsync("Join", Ct, roomId);
        await provider.WaitAsync("PatientWaiting", Ct);

        // Act
        var fromPatient = await patient.AckAsync("SetVideoPaused", Ct, true, true);
        var fromProvider = await provider.AckAsync("SetVideoPaused", Ct, true, false);

        // Assert
        (fromPatient, fromProvider).Should().Be(("not_admitted", "not_admitted"));
        provider.Names.Should().NotContain("VideoPaused");
        patient.Names.Should().NotContain("VideoPaused");
    }

    [Fact]
    public async Task MoveToExternal_Provider_RelaysToPatient()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var (roomId, pass) = await PassAsync(s);
        await using var host = await RoomHubHost.StartAsync(s, InWindow, Ct);
        await using var provider = await host.ProviderAsync(s.Provider, Ct);
        await using var patient = await host.PatientAsync(pass, Ct);
        await PairAsync(provider, patient, roomId);

        // Act
        var ack = await provider.AckAsync("MoveToExternal", Ct, true);

        // Assert
        ack.Should().Be("ok");
        (await patient.WaitAsync("MovedToExternal", Ct)).Should().Be("true");
        provider.Names.Should().NotContain("MovedToExternal");
    }

    [Fact]
    public async Task MoveToExternal_False_RelaysFalse()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var (roomId, pass) = await PassAsync(s);
        await using var host = await RoomHubHost.StartAsync(s, InWindow, Ct);
        await using var provider = await host.ProviderAsync(s.Provider, Ct);
        await using var patient = await host.PatientAsync(pass, Ct);
        await PairAsync(provider, patient, roomId);
        await provider.AckAsync("MoveToExternal", Ct, true);
        await patient.WaitAsync("MovedToExternal", Ct);

        // Act
        var ack = await provider.AckAsync("MoveToExternal", Ct, false);

        // Assert
        ack.Should().Be("ok");
        (await patient.WaitAsync("MovedToExternal", Ct, occurrence: 2)).Should().Be("false");
        provider.Names.Should().NotContain("MovedToExternal");
    }

    [Fact]
    public async Task MoveToExternal_Patient_ReturnsForbidden()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var (roomId, pass) = await PassAsync(s);
        await using var host = await RoomHubHost.StartAsync(s, InWindow, Ct);
        await using var provider = await host.ProviderAsync(s.Provider, Ct);
        await using var patient = await host.PatientAsync(pass, Ct);
        await PairAsync(provider, patient, roomId);

        // Act
        var ack = await patient.AckAsync("MoveToExternal", Ct, true);

        // Assert
        ack.Should().Be("forbidden");
        provider.Names.Should().NotContain("MovedToExternal");
        patient.Names.Should().NotContain("MovedToExternal");
    }

    // Both sides joined and the patient admitted: the call has started (both got PeerJoined).
    private static async Task PairAsync(RoomClient provider, RoomClient patient, Guid roomId)
    {
        await provider.AckAsync("Join", Ct, roomId);
        await patient.AckAsync("Join", Ct, roomId);
        await provider.AckAsync("Admit", Ct);
        await provider.WaitAsync("PeerJoined", Ct);
        await patient.WaitAsync("PeerJoined", Ct);
    }

    // A verified patient's pass for the scene's appointment (the room cookie's value), and the room id.
    private static async Task<(Guid RoomId, string Pass)> PassAsync(RoomScene s)
    {
        var token = await s.IssueLinkAsync(Ct);
        await using var db = s.CreateDbContext();
        var roomId = await db.RoomSessions.AsNoTracking().Where(r => r.AppointmentId == s.Appointment).Select(r => r.Id).SingleAsync(Ct);
        return (roomId, RoomCookie.Protect(s.DataProtection,
            new RoomPass(roomId, s.Appointment, EndsAt.AddMinutes(30), RoomTokens.LinkTag(RoomTokens.Hash(token)))));
    }

    private static async Task<Guid> StrangerRoomAsync(RoomScene s)
    {
        await using var db = s.CreateDbContext();
        var view = await RoomService.GetAsync(db, Options, Turn, s.OtherProvider, s.StrangerAppointment, InWindow, Ct);
        return view!.RoomId!.Value;
    }
}
