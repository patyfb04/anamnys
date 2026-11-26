using System.Net;
using System.Net.Http.Json;
using Anamnys.Server.Appointments;
using Anamnys.Server.Data;
using Anamnys.Server.Notifications;
using Anamnys.Server.OwnRoom;
using Anamnys.Tests.Auth;
using Anamnys.Tests.Notifications;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using static Anamnys.Tests.OwnRoom.RoomScene;

namespace Anamnys.Tests.OwnRoom;

// The test namespace tree contains Anamnys.Tests.Appointments; the alias wins over it.
using Appointments = Anamnys.Server.Appointments.Appointments;

// design/specs/2026-11-21-own-room-call-design.md §3 (provider side, settings, e-mail link). The routes answer 401 without
// a session through the running app; the handlers' answers (codes, shapes, scoping, audits, no-store) are checked on a
// scratch database, since the dev database the running app reaches may not have the migration applied.
[Collection(SharedAppHostCollection.Name)]
public class RoomEndpointsTests(SharedAppHostFixture fixture)
{
    private static readonly Uri ProviderBaseAddress = new("http://localhost:5273/");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string AnyId = "00000000-0000-0000-0000-000000000001";

    [Theory]
    [InlineData("GET", "appointments/" + AnyId + "/room")]
    [InlineData("POST", "appointments/" + AnyId + "/room/link")]
    [InlineData("POST", "appointments/" + AnyId + "/room/admit")]
    [InlineData("POST", "appointments/" + AnyId + "/room/end")]
    [InlineData("GET", "providers/me/room-settings")]
    [InlineData("PUT", "providers/me/room-settings")]
    public async Task Route_WithoutSession_Returns401(string method, string path)
    {
        // Arrange
        using var client = new HttpClient { BaseAddress = ProviderBaseAddress };
        await BrowserSession.WaitForDevServerAsync(client, "/provider/", Ct);
        using var request = new HttpRequestMessage(new HttpMethod(method), "/api/phi/" + path);
        if (method != "GET")
        {
            request.Content = JsonContent.Create(new { offerOwnRoom = true });
        }

        // Act
        using var response = await client.SendAsync(request, Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Link_CopyReturnsTheSameLink_StoredOnlyAsHashAndCiphertext_AndIsAuditedOnlyWhenIssued()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        Task<Answer> Link(bool regenerate, IDataProtectionProvider? dataProtection = null) => ExecuteAsync(http =>
            RoomEndpoints.LinkAsync(http, db, Options, dataProtection ?? s.DataProtection, Portal, s.Provider, s.Appointment, regenerate, BeforeWindow, Ct));

        // Act
        var first = await Link(regenerate: false);
        var copy = await Link(regenerate: false);
        // The keys were lost or rotated: the stored ciphertext no longer opens, so a new link is issued.
        var lostKeys = await Link(regenerate: false, new EphemeralDataProtectionProvider());
        var afterLoss = await Link(regenerate: false, new EphemeralDataProtectionProvider());

        // Assert
        first.Status.Should().Be(200);
        var token = Token(first);
        first.Json.GetProperty("url").GetString().Should().Be($"{Portal}/sala/{token}");
        Token(copy).Should().Be(token);
        Token(lostKeys).Should().NotBe(token);
        Token(afterLoss).Should().NotBe(Token(lostKeys));
        var room = await db.RoomSessions.AsNoTracking().SingleAsync(r => r.AppointmentId == s.Appointment, Ct);
        room.EntryTokenHash.Should().Equal(RoomTokens.Hash(Token(afterLoss)));
        room.EntryTokenProtected.Should().NotBeNull();
        room.TokenIssuedAt.Should().Be(BeforeWindow);
        (await s.CountAsync("""SELECT count(*) FROM "RoomSessions" r WHERE strpos(row_to_json(r)::text, @t) > 0""", Ct,
            ("t", Token(afterLoss)))).Should().Be(0);
        var audits = await db.AuditEntries.AsNoTracking().Where(a => a.Action == RoomService.LinkIssuedAction).ToListAsync(Ct);
        audits.Should().HaveCount(3, "the first link and the two issued after the keys were lost; the copy is not audited")
            .And.OnlyContain(a => a.ActorId == s.Provider && a.NewValue == $"{room.Id} provider" && a.FieldChanged == RoomService.AuditField);
        new[] { first, copy, lostKeys, afterLoss }.Should().OnlyContain(a => a.CacheControl == "no-store");
    }

    [Fact]
    public async Task Link_Regenerate_KillsTheOldLink_ResetsTheCount_AndIsAudited()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var old = await s.IssueLinkAsync(Ct);
        await s.Db.ExecuteAsync("""UPDATE "RoomSessions" SET "FailedBirthDateCount" = 3 WHERE "AppointmentId" = @a""", Ct, ("a", s.Appointment));
        await using var db = s.CreateDbContext();

        // Act
        var regenerated = await ExecuteAsync(http => RoomEndpoints.LinkAsync(http, db, Options, s.DataProtection, Portal, s.Provider,
            s.Appointment, true, BeforeWindow.AddMinutes(1), Ct));
        var copy = await s.IssueLinkAsync(Ct);
        var oldView = await ExecuteAsync(http => PublicRoomEndpoints.ViewAsync(http, db, Options, old, BeforeWindow, Ct));
        var oldVerify = await ExecuteAsync(http => PublicRoomEndpoints.VerifyAsync(http, db, Options, s.DataProtection, old, new(Birth), InWindow, Ct));
        var newVerify = await ExecuteAsync(http => PublicRoomEndpoints.VerifyAsync(http, db, Options, s.DataProtection, Token(regenerated),
            new(Birth), InWindow, Ct));

        // Assert
        regenerated.Status.Should().Be(200);
        Token(regenerated).Should().NotBe(old);
        copy.Should().Be(Token(regenerated));
        oldView.Status.Should().Be(410);
        oldVerify.Status.Should().Be(410);
        newVerify.Status.Should().Be(200);
        var room = await db.RoomSessions.AsNoTracking().SingleAsync(r => r.AppointmentId == s.Appointment, Ct);
        room.FailedBirthDateCount.Should().Be(0);
        room.TokenIssuedAt.Should().Be(BeforeWindow.AddMinutes(1));
        (await s.CountAsync("""SELECT count(*) FROM "AuditEntries" WHERE "Action" = 'room_link_issued'""", Ct)).Should().Be(2);
        regenerated.CacheControl.Should().Be("no-store");
    }

    [Fact]
    public async Task Link_RefusesWhatHasNoRoom_AndAnotherProvidersAppointmentIs404()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var inPerson = await s.AddAppointmentAsync(s.Provider, s.Patient, StartsAt.AddHours(2), Ct, modality: "presencial");
        var cancelled = await s.AddAppointmentAsync(s.Provider, s.Patient, StartsAt.AddHours(4), Ct, status: "cancelled");
        var attended = await s.AddAppointmentAsync(s.Provider, s.Patient, StartsAt.AddHours(6), Ct, status: "attended");
        var past = await s.AddAppointmentAsync(s.Provider, s.Patient, StartsAt.AddDays(-1), Ct);
        await using var db = s.CreateDbContext();
        Task<Answer> Link(Guid appointment, Guid? provider = null) =>
            ExecuteAsync(http => RoomEndpoints.LinkAsync(http, db, Options, s.DataProtection, Portal, provider ?? s.Provider, appointment, false,
                BeforeWindow, Ct));

        // Act
        var foreign = await Link(s.StrangerAppointment);
        var unknown = await Link(Guid.NewGuid());
        var notOnline = await Link(inPerson);
        var cancelledAnswer = await Link(cancelled);
        var attendedAnswer = await Link(attended);
        var pastAnswer = await Link(past);
        await s.SetPatientAsync(s.Patient, "benedita@example.test", null, Ct);
        var noBirth = await Link(s.Appointment);
        await s.SetOfferAsync(s.Provider, false, Ct);
        var off = await Link(s.Appointment);
        var serverOff = await ExecuteAsync(http => RoomEndpoints.LinkAsync(http, db, new OwnRoomOptions { Enabled = false }, s.DataProtection,
            Portal, s.OtherProvider, s.StrangerAppointment, false, BeforeWindow, Ct));

        // Assert
        foreign.Status.Should().Be(404);
        unknown.Status.Should().Be(404);
        notOnline.Code.Should().Be((409, "not_online"));
        cancelledAnswer.Code.Should().Be((409, "room_closed"));
        attendedAnswer.Code.Should().Be((409, "room_closed"));
        pastAnswer.Code.Should().Be((409, "room_closed"));
        noBirth.Code.Should().Be((400, "patient_birthdate_missing"));
        off.Code.Should().Be((409, "room_disabled"));
        serverOff.Code.Should().Be((409, "room_disabled"));
        (await s.CountAsync("""SELECT count(*) FROM "RoomSessions" """, Ct)).Should().Be(0);
        (await s.CountAsync("""SELECT count(*) FROM "AuditEntries" WHERE "Action" LIKE 'room\_%'""", Ct)).Should().Be(0);
        new[] { foreign, unknown, notOnline, cancelledAnswer, attendedAnswer, pastAnswer, noBirth, off, serverOff }
            .Should().OnlyContain(a => a.CacheControl == "no-store");
    }

    [Fact]
    public async Task Get_CreatesTheRoom_WithTurnCredentialsForIt_AndAnExpiredAppointmentGetsNoRoom()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var cancelled = await s.AddAppointmentAsync(s.Provider, s.Patient, StartsAt.AddHours(2), Ct, status: "cancelled");
        await using var db = s.CreateDbContext();

        // Act
        var early = await ExecuteAsync(http => RoomEndpoints.GetAsync(http, db, Options, Turn, s.Provider, s.Appointment, BeforeWindow, Ct));
        var open = await ExecuteAsync(http => RoomEndpoints.GetAsync(http, db, Options, Turn, s.Provider, s.Appointment, InWindow, Ct));
        var expired = await ExecuteAsync(http => RoomEndpoints.GetAsync(http, db, Options, Turn, s.Provider, cancelled, InWindow, Ct));
        var foreign = await ExecuteAsync(http => RoomEndpoints.GetAsync(http, db, Options, Turn, s.Provider, s.StrangerAppointment, InWindow, Ct));

        // Assert
        early.Status.Should().Be(200);
        early.Json.GetProperty("state").GetString().Should().Be("not_yet_open");
        early.Json.GetProperty("opensAt").GetDateTimeOffset().Should().Be(StartsAt.AddMinutes(-15));
        var roomId = early.Json.GetProperty("roomId").GetGuid();
        open.Json.GetProperty("roomId").GetGuid().Should().Be(roomId);
        open.Json.GetProperty("state").GetString().Should().Be("open");
        open.Json.GetProperty("patientWaiting").GetBoolean().Should().BeFalse();
        open.Json.GetProperty("iceTransportPolicy").GetString().Should().Be("all");
        var ice = open.Json.GetProperty("iceServers");
        ice.GetArrayLength().Should().Be(2);
        ice[1].GetProperty("username").GetString().Should().Be($"{InWindow.AddHours(4).ToUnixTimeSeconds()}:{roomId}");
        expired.Status.Should().Be(200);
        expired.Json.GetProperty("state").GetString().Should().Be("expired");
        expired.Json.GetProperty("roomId").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        expired.Json.GetProperty("iceServers").GetArrayLength().Should().Be(0);
        foreign.Status.Should().Be(404);
        (await s.CountAsync("""SELECT count(*) FROM "RoomSessions" """, Ct)).Should().Be(1);
        new[] { early, open, expired, foreign }.Should().OnlyContain(a => a.CacheControl == "no-store");
    }

    [Fact]
    public async Task AdmitAndEnd_NeedAWaitingPatientAndAnOpenRoom_AreAuditedOnce_AndEndingExpiresTheRoom()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var token = await s.IssueLinkAsync(Ct);
        await using var db = s.CreateDbContext();
        Task<Answer> Admit(DateTimeOffset now, Guid? provider = null) =>
            ExecuteAsync(http => RoomEndpoints.AdmitAsync(http, db, Options, Turn, provider ?? s.Provider, s.Appointment, now, Ct));
        Task<Answer> End(Guid? provider = null) =>
            ExecuteAsync(http => RoomEndpoints.EndAsync(http, db, Options, Turn, provider ?? s.Provider, s.Appointment, InWindow.AddMinutes(30), Ct));

        // Act
        var early = await Admit(BeforeWindow);
        var notWaiting = await Admit(InWindow);
        await s.MarkPatientJoinedAsync(s.Appointment, InWindow, Ct);
        var waiting = await ExecuteAsync(http => RoomEndpoints.GetAsync(http, db, Options, Turn, s.Provider, s.Appointment, InWindow, Ct));
        var foreignAdmit = await Admit(InWindow, s.OtherProvider);
        var admitted = await Admit(InWindow);
        var again = await Admit(InWindow.AddMinutes(1));
        var foreignEnd = await End(s.OtherProvider);
        var ended = await End();
        var endedAgain = await End();
        var publicView = await ExecuteAsync(http => PublicRoomEndpoints.ViewAsync(http, db, Options, token, InWindow.AddMinutes(31), Ct));
        var relink = await ExecuteAsync(http => RoomEndpoints.LinkAsync(http, db, Options, s.DataProtection, Portal, s.Provider, s.Appointment,
            true, InWindow.AddMinutes(31), Ct));

        // Assert
        early.Code.Should().Be((409, "room_not_open"));
        notWaiting.Code.Should().Be((409, "patient_not_waiting"));
        waiting.Json.GetProperty("patientWaiting").GetBoolean().Should().BeTrue();
        foreignAdmit.Status.Should().Be(404);
        admitted.Status.Should().Be(200);
        admitted.Json.GetProperty("admittedAt").GetDateTimeOffset().Should().Be(InWindow);
        admitted.Json.GetProperty("patientWaiting").GetBoolean().Should().BeFalse();
        again.Json.GetProperty("admittedAt").GetDateTimeOffset().Should().Be(InWindow);
        foreignEnd.Status.Should().Be(404);
        ended.Status.Should().Be(200);
        ended.Json.GetProperty("state").GetString().Should().Be("expired");
        ended.Json.GetProperty("endedAt").GetDateTimeOffset().Should().Be(InWindow.AddMinutes(30));
        ended.Json.GetProperty("iceServers").GetArrayLength().Should().Be(0);
        endedAgain.Status.Should().Be(200);
        publicView.Json.GetProperty("state").GetString().Should().Be("expired");
        relink.Code.Should().Be((409, "room_closed"));
        var roomId = admitted.Json.GetProperty("roomId").GetGuid();
        var audits = (await db.AuditEntries.AsNoTracking().Where(a => a.Action == RoomService.AdmittedAction || a.Action == RoomService.EndedAction)
            .OrderBy(a => a.At).ToListAsync(Ct)).Select(a => $"{a.Action} {a.NewValue} {a.ActorId}");
        audits.Should().Equal($"room_patient_admitted {roomId} {s.Provider}", $"room_ended {roomId} provider {s.Provider}");
        new[] { early, notWaiting, waiting, foreignAdmit, admitted, again, foreignEnd, ended, endedAgain }
            .Should().OnlyContain(a => a.CacheControl == "no-store");
    }

    [Fact]
    public async Task Settings_DefaultOff_PutTurnsItOn_NullIs400_UnknownProviderIs404()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var fresh = await s.Db.AddProviderAsync(Ct);
        await using var db = s.CreateDbContext();

        // Act
        var initial = await ExecuteAsync(http => RoomEndpoints.GetSettingsAsync(http, db, fresh, Ct));
        var on = await ExecuteAsync(http => RoomEndpoints.PutSettingsAsync(http, db, fresh, new RoomSettingsRequest(true), InWindow, Ct));
        var same = await ExecuteAsync(http => RoomEndpoints.PutSettingsAsync(http, db, fresh, new RoomSettingsRequest(true), InWindow, Ct));
        var read = await ExecuteAsync(http => RoomEndpoints.GetSettingsAsync(http, db, fresh, Ct));
        var invalid = await ExecuteAsync(http => RoomEndpoints.PutSettingsAsync(http, db, fresh, new RoomSettingsRequest(null), InWindow, Ct));
        var unknownGet = await ExecuteAsync(http => RoomEndpoints.GetSettingsAsync(http, db, Guid.NewGuid(), Ct));
        var unknownPut = await ExecuteAsync(http => RoomEndpoints.PutSettingsAsync(http, db, Guid.NewGuid(), new RoomSettingsRequest(true), InWindow, Ct));

        // Assert
        initial.Json.GetProperty("offerOwnRoom").GetBoolean().Should().BeFalse();
        on.Json.GetProperty("offerOwnRoom").GetBoolean().Should().BeTrue();
        same.Status.Should().Be(200);
        read.Json.GetProperty("offerOwnRoom").GetBoolean().Should().BeTrue();
        var audit = await db.AuditEntries.AsNoTracking().SingleAsync(a => a.Action == RoomService.SettingsChangedAction, Ct);
        (audit.ActorId, audit.FieldChanged, audit.PreviousValue, audit.NewValue).Should().Be((fresh, "offer_own_room", "off", "on"));
        invalid.Code.Should().Be((400, "invalid"));
        unknownGet.Status.Should().Be(404);
        unknownPut.Status.Should().Be(404);
        new[] { initial, on, read, invalid, unknownGet, unknownPut }.Should().OnlyContain(a => a.CacheControl == "no-store");
    }

    [Fact]
    public async Task ConfirmationEmail_CarriesTheRoomLinkOnlyWhenTheSettingIsOn_AndStoresOnlyItsHash()
    {
        // Arrange: two online appointments created through the real code path (the outbox hooks queue the e-mails).
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var now = StartsAt;
        await using var db = s.CreateDbContext();
        var (_, withRoom) = await Appointments.CreateAsync(db, s.Provider,
            new CreateAppointmentRequest(s.Patient, StartsAt.AddDays(1), 50, "online", AcknowledgeOutsideAvailability: true), now, Ct);
        var (_, withoutRoom) = await Appointments.CreateAsync(db, s.OtherProvider,
            new CreateAppointmentRequest(await StrangerAsync(s), StartsAt.AddDays(1), 50, "online", AcknowledgeOutsideAvailability: true), now, Ct);
        await s.SetOfferAsync(s.OtherProvider, false, Ct);
        var sender = new RecordingEmailSender();

        // Act
        await NotificationWorkerSteps.SendDueAsync(db, sender, Portal, now, Ct, providerId: s.Provider, room: Options, dataProtection: s.DataProtection);
        await NotificationWorkerSteps.SendDueAsync(db, sender, Portal, now, Ct, providerId: s.OtherProvider, room: Options, dataProtection: s.DataProtection);

        // Assert
        var on = sender.Sent.Single(m => m.ToEmail == "benedita@example.test");
        var off = sender.Sent.Single(m => m.ToEmail == "estranha@example.test");
        on.Text.Should().Contain(AppointmentEmails.RoomIntro).And.Contain($"{Portal}/sala/");
        on.Html.Should().Contain("Entrar na sala");
        off.Text.Should().NotContain("/sala/");
        off.Html.Should().NotContain("Entrar na sala");
        var marker = $"{Portal}/sala/";
        var start = on.Text.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        var token = on.Text[start..on.Text.IndexOf('\n', start)];
        var room = await db.RoomSessions.AsNoTracking().SingleAsync(r => r.AppointmentId == withRoom!.Value, Ct);
        room.EntryTokenHash.Should().Equal(RoomTokens.Hash(token));
        (await db.RoomSessions.AsNoTracking().AnyAsync(r => r.AppointmentId == withoutRoom!.Value, Ct)).Should().BeFalse();
        var audit = await db.AuditEntries.AsNoTracking().SingleAsync(a => a.Action == RoomService.LinkIssuedAction, Ct);
        audit.ActorId.Should().BeNull();
        audit.NewValue.Should().Be($"{room.Id} email");
    }

    [Fact]
    public async Task ConfirmationThenReminderThenCopy_CarryTheSameLink_WhichStillVerifies()
    {
        // Arrange: an online appointment tomorrow, created through the real code path.
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var now = StartsAt;
        var startsAt = StartsAt.AddDays(1);
        await using var db = s.CreateDbContext();
        var (_, appointment) = await Appointments.CreateAsync(db, s.Provider,
            new CreateAppointmentRequest(s.Patient, startsAt, 50, "online", AcknowledgeOutsideAvailability: true), now, Ct);
        var sender = new RecordingEmailSender();

        // Act: the confirmation now, the 1-hour reminder later, then the provider copies the link.
        await NotificationWorkerSteps.SendDueAsync(db, sender, Portal, now, Ct, providerId: s.Provider, room: Options, dataProtection: s.DataProtection);
        await NotificationWorkerSteps.SendDueAsync(db, sender, Portal, startsAt.AddHours(-1), Ct, providerId: s.Provider, room: Options,
            dataProtection: s.DataProtection);
        var copied = await s.IssueLinkAsync(Ct, appointment: appointment!.Value, now: startsAt.AddMinutes(-30));
        var verified = await ExecuteAsync(http => PublicRoomEndpoints.VerifyAsync(http, db, Options, s.DataProtection, copied, new(Birth),
            startsAt.AddMinutes(-5), Ct));

        // Assert
        sender.Sent.Should().HaveCount(2);
        var links = sender.Sent.Select(m => RoomLinkIn(m.Text)).ToList();
        links[0].Should().NotBeNull();
        links[1].Should().Be(links[0]);
        links[0].Should().Be($"{Portal}/sala/{copied}");
        verified.Status.Should().Be(200);
        (await s.CountAsync("""SELECT count(*) FROM "AuditEntries" WHERE "Action" = 'room_link_issued'""", Ct)).Should().Be(1);
    }

    [Theory]
    [InlineData("GET", "appointments/" + AnyId + "/room")]
    [InlineData("POST", "appointments/" + AnyId + "/room/link")]
    [InlineData("POST", "appointments/" + AnyId + "/room/admit")]
    [InlineData("POST", "appointments/" + AnyId + "/room/end")]
    [InlineData("GET", "providers/me/room-settings")]
    [InlineData("PUT", "providers/me/room-settings")]
    public async Task Route_WithOwnersRealmCookie_Returns401(string method, string path)
    {
        // Arrange: a live owners session (positive control on /api/admin/probe).
        using var session = await BrowserSession.LoginAsync(
            new Uri("http://localhost:5276/"), "/admin/", "owner", "dev.owner@anamnys.local", "SupportStaff!2026Dev", Ct);
        using var probe = await session.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/admin/probe"), Ct);
        probe.StatusCode.Should().Be(HttpStatusCode.OK);
        using var request = new HttpRequestMessage(new HttpMethod(method), "/api/phi/" + path);
        if (method != "GET")
        {
            request.Content = JsonContent.Create(new { offerOwnRoom = true });
        }

        // Act
        using var response = await session.SendAsync(request, Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public void AddOwnRoom_OutsideDevelopment_WithoutTurnSecret_Throws()
    {
        // Arrange
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Configuration["OwnRoom:TurnUrls:0"] = "turns:turn.test:443?transport=tcp";

        // Act
        var act = () => builder.AddOwnRoom();

        // Assert
        act.Should().Throw<InvalidOperationException>().WithMessage("*OwnRoom:TurnSecret*");
    }

    [Fact]
    public async Task Link_WithoutAConfiguredPortal_Is503_NeverTheHostHeader()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var answer = await ExecuteAsync(http =>
            RoomEndpoints.LinkAsync(http, db, Options, s.DataProtection, null, s.Provider, s.Appointment, false, BeforeWindow, Ct));

        // Assert
        answer.Code.Should().Be((503, "portal_not_configured"));
        (await s.CountAsync("""SELECT count(*) FROM "RoomSessions" """, Ct)).Should().Be(0);
    }

    [Fact]
    public async Task Link_TwoFirstCopiesAtOnce_BothSucceedWithTheSameLink()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);

        // Act
        var links = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => s.IssueLinkAsync(Ct)));

        // Assert
        links.Distinct().Should().ContainSingle();
        (await s.CountAsync("""SELECT count(*) FROM "RoomSessions" """, Ct)).Should().Be(1);
        (await s.CountAsync("""SELECT count(*) FROM "AuditEntries" WHERE "Action" = 'room_link_issued'""", Ct)).Should().Be(1);
    }

    [Fact]
    public async Task ConfirmationEmail_WithTheRoomDisabledForTheServer_HasNoRoomLink()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        await Appointments.CreateAsync(db, s.Provider,
            new CreateAppointmentRequest(s.Patient, StartsAt.AddDays(1), 50, "online", AcknowledgeOutsideAvailability: true), StartsAt, Ct);
        var sender = new RecordingEmailSender();

        // Act
        await NotificationWorkerSteps.SendDueAsync(db, sender, Portal, StartsAt, Ct, providerId: s.Provider,
            room: new OwnRoomOptions { Enabled = false }, dataProtection: s.DataProtection);

        // Assert
        sender.Sent.Should().ContainSingle().Which.Text.Should().NotContain("/sala/");
        (await s.CountAsync("""SELECT count(*) FROM "RoomSessions" """, Ct)).Should().Be(0);
    }

    [Fact]
    public async Task EmailWorker_NeverOverwritesALinkTheProviderIssuedWhileTheEmailWasBeingSent()
    {
        // Arrange: the e-mail worker holds the room row (inside its transaction) when the provider regenerates.
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        await using var worker = s.CreateDbContext();
        var appointment = await worker.Appointments.AsNoTracking().SingleAsync(a => a.Id == s.Appointment, Ct);
        EmailRoomToken? emailed = null;
        Task<string>? regenerate = null;
        var waited = false;

        // Act: the provider's regenerate waits for the worker's lock; the worker stores the e-mailed link and commits.
        await worker.InTransactionAsync(async ct =>
        {
            emailed = await RoomService.EmailTokenAsync(worker, Options, s.DataProtection, appointment, BeforeWindow, ct);
            regenerate = s.IssueLinkAsync(Ct, now: BeforeWindow.AddMinutes(1), regenerate: true);
            await Task.Delay(500, ct);
            waited = !regenerate.IsCompleted;
            await RoomService.ApplyTokenAsync(worker, s.DataProtection, s.Appointment, s.Provider, emailed!.Token, null, RoomService.ViaEmail,
                BeforeWindow, ct);
            await worker.SaveChangesAsync(ct);
            return true;
        }, Ct);
        var regenerated = await regenerate!;

        // Assert: the provider's link is the one in force; the e-mailed one was superseded, not the other way round.
        emailed!.IsNew.Should().BeTrue();
        waited.Should().BeTrue();
        regenerated.Should().NotBe(emailed.Token);
        await using var check = s.CreateDbContext();
        var room = await check.RoomSessions.AsNoTracking().SingleAsync(r => r.AppointmentId == s.Appointment, Ct);
        room.EntryTokenHash.Should().Equal(RoomTokens.Hash(regenerated));
    }

    private static string? RoomLinkIn(string text)
    {
        var marker = $"{Portal}/sala/";
        var start = text.IndexOf(marker, StringComparison.Ordinal);
        return start < 0 ? null : text[start..text.IndexOf('\n', start)];
    }

    private static async Task<Guid> StrangerAsync(RoomScene s)
    {
        await using var db = s.CreateDbContext();
        return await db.Patients.AsNoTracking().Where(p => p.ProviderId == s.OtherProvider).Select(p => p.Id).SingleAsync(Ct);
    }

    private static string Token(Answer answer)
    {
        var url = answer.Json.GetProperty("url").GetString()!;
        return url[(url.LastIndexOf('/') + 1)..];
    }
}
