using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Anamnys.Server.Data;
using Anamnys.Server.OwnRoom;
using Anamnys.Tests.Auth;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Anamnys.Tests.OwnRoom.RoomScene;

namespace Anamnys.Tests.OwnRoom;

// design/specs/2026-11-21-own-room-call-design.md §3 (the patient's link). A malformed link answers 410 through the running
// app; the handlers' answers (states, the date-of-birth check, the cookie, the ICE servers, no-store) are checked on a
// scratch database.
[Collection(SharedAppHostCollection.Name)]
public class PublicRoomEndpointsTests(SharedAppHostFixture fixture)
{
    private static readonly Uri ProviderBaseAddress = new("http://localhost:5273/");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly DateOnly Wrong = new(1991, 5, 4);

    // A malformed token is refused before any database read, so this runs against the dev database as it is.
    [Theory]
    [InlineData("GET", "short")]
    [InlineData("POST", "short/verify")]
    [InlineData("GET", "short/ice")]
    public async Task Route_MalformedLink_Returns410_NoStore(string method, string path)
    {
        // Arrange
        using var client = new HttpClient { BaseAddress = ProviderBaseAddress };
        await BrowserSession.WaitForDevServerAsync(client, "/provider/", Ct);
        using var request = new HttpRequestMessage(new HttpMethod(method), "/api/public/room/" + path);
        if (method == "POST")
        {
            request.Content = JsonContent.Create(new { birthDate = "1990-05-04" });
        }

        // Act
        using var response = await client.SendAsync(request, Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Gone);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        body.GetProperty("message").GetString().Should().Be(PublicRoomEndpoints.GoneMessage);
    }

    [Fact]
    public async Task PublicRoutes_CarryThePublicRateLimitPolicy_AndAllowNoAuthentication()
    {
        // Arrange
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddDbContext<AnamnysDbContext>(o => o.UseNpgsql("Host=unused"));
        builder.Services.AddSingleton(Options);
        builder.Services.AddSingleton(Turn);
        builder.Services.AddDataProtection();
        builder.Services.AddSingleton(TimeProvider.System);
        await using var app = builder.Build();
        app.MapPublicRoomEndpoints();

        // Act
        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(d => d.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api/public/room"))
            .ToList();

        // Assert
        endpoints.Should().HaveCount(3);
        endpoints.Should().OnlyContain(e => e.Metadata.GetMetadata<EnableRateLimitingAttribute>()!.PolicyName == "public");
        endpoints.Should().OnlyContain(e => e.Metadata.GetMetadata<IAuthorizeData>() == null);
    }

    [Fact]
    public async Task View_ShowsStateAndProviderName_NothingAboutThePatient()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var token = await s.IssueLinkAsync(Ct);
        await using var db = s.CreateDbContext();

        // Act
        var early = await ExecuteAsync(http => PublicRoomEndpoints.ViewAsync(http, db, Options, token, BeforeWindow, Ct));
        var open = await ExecuteAsync(http => PublicRoomEndpoints.ViewAsync(http, db, Options, token, InWindow, Ct));
        var late = await ExecuteAsync(http => PublicRoomEndpoints.ViewAsync(http, db, Options, token, EndsAt.AddMinutes(31), Ct));
        var unknown = await ExecuteAsync(http => PublicRoomEndpoints.ViewAsync(http, db, Options, RoomTokens.NewToken(), InWindow, Ct));

        // Assert
        early.Status.Should().Be(200);
        early.Json.GetProperty("state").GetString().Should().Be("not_yet_open");
        early.Json.GetProperty("opensAt").GetDateTimeOffset().Should().Be(StartsAt.AddMinutes(-15));
        early.Json.GetProperty("providerName").GetString().Should().Be("Dra. Teste");
        open.Json.GetProperty("state").GetString().Should().Be("open");
        late.Json.GetProperty("state").GetString().Should().Be("expired");
        var text = System.Text.Encoding.UTF8.GetString(open.Body);
        text.Should().NotContain("Benedita").And.NotContain("1990").And.NotContain(s.Patient.ToString());
        open.Json.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("state", "opensAt", "providerName");
        unknown.Status.Should().Be(410);
        new[] { early, open, late, unknown }.Should().OnlyContain(a => a.CacheControl == "no-store");
    }

    [Fact]
    public async Task Verify_RightBirthDate_SetsTheRoomCookie_ScopedToThisRoomUntilTheWindowCloses()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var token = await s.IssueLinkAsync(Ct);
        await using var db = s.CreateDbContext();

        // Act
        var missing = await ExecuteAsync(http => PublicRoomEndpoints.VerifyAsync(http, db, Options, s.DataProtection, token, new(null), InWindow, Ct));
        var early = await ExecuteAsync(http => PublicRoomEndpoints.VerifyAsync(http, db, Options, s.DataProtection, token, new(Birth), BeforeWindow, Ct));
        var verified = await ExecuteAsync(http => PublicRoomEndpoints.VerifyAsync(http, db, Options, s.DataProtection, token, new(Birth), InWindow, Ct));

        // Assert
        missing.Code.Should().Be((400, "birthdate_required"));
        early.Code.Should().Be((409, "not_yet_open"));
        early.Json.GetProperty("opensAt").GetDateTimeOffset().Should().Be(StartsAt.AddMinutes(-15));
        early.SetCookie.Should().BeEmpty();
        verified.Status.Should().Be(200);
        var roomId = await db.RoomSessions.AsNoTracking().Where(r => r.AppointmentId == s.Appointment).Select(r => r.Id).SingleAsync(Ct);
        verified.Json.GetProperty("roomId").GetGuid().Should().Be(roomId);
        verified.Json.EnumerateObject().Select(p => p.Name).Should().Equal("roomId");
        var cookie = verified.SetCookie.ToLowerInvariant();
        cookie.Should().StartWith(RoomCookie.Name.ToLowerInvariant() + "=")
            .And.Contain("path=/").And.Contain("secure").And.Contain("samesite=strict").And.Contain("httponly")
            .And.NotContain("domain=");
        var pass = RoomCookie.Unprotect(s.DataProtection, CookieValue(verified), InWindow);
        pass.Should().Be(new RoomPass(roomId, s.Appointment, EndsAt.AddMinutes(30), RoomTokens.LinkTag(RoomTokens.Hash(token))));
        RoomCookie.Unprotect(s.DataProtection, CookieValue(verified), EndsAt.AddMinutes(31)).Should().BeNull();
        RoomCookie.Unprotect(new EphemeralDataProtectionProvider(), CookieValue(verified), InWindow).Should().BeNull();
        CookieValue(verified).Should().NotContain(roomId.ToString("N")).And.NotContain(token);
        new[] { missing, early, verified }.Should().OnlyContain(a => a.CacheControl == "no-store");
    }

    [Fact]
    public async Task Verify_WrongBirthDate_CountsDown_FifthBlocks_UntilTheProviderReissuesTheLink()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var token = await s.IssueLinkAsync(Ct);
        await using var db = s.CreateDbContext();
        Task<Answer> Verify(string t, DateOnly birth) =>
            ExecuteAsync(http => PublicRoomEndpoints.VerifyAsync(http, db, Options, s.DataProtection, t, new(birth), InWindow, Ct));

        // Act
        List<Answer> wrong = [];
        for (var i = 0; i < 5; i++)
        {
            wrong.Add(await Verify(token, Wrong));
        }
        var rightButBlocked = await Verify(token, Birth);
        var view = await ExecuteAsync(http => PublicRoomEndpoints.ViewAsync(http, db, Options, token, InWindow, Ct));
        var providerView = await ExecuteAsync(http => RoomEndpoints.GetAsync(http, db, Options, Turn, s.Provider, s.Appointment, InWindow, Ct));
        var copied = await s.IssueLinkAsync(Ct, now: InWindow);
        var reissued = await s.IssueLinkAsync(Ct, now: InWindow, regenerate: true);
        var oldLink = await Verify(token, Birth);
        var newLink = await Verify(reissued, Birth);

        // Assert
        wrong.Take(4).Select(a => (a.Code, a.Json.GetProperty("remainingAttempts").GetInt32()))
            .Should().Equal(((400, "birthdate_mismatch"), 4), ((400, "birthdate_mismatch"), 3), ((400, "birthdate_mismatch"), 2),
                ((400, "birthdate_mismatch"), 1));
        wrong[4].Code.Should().Be((409, "blocked"));
        rightButBlocked.Code.Should().Be((409, "blocked"));
        rightButBlocked.SetCookie.Should().BeEmpty();
        view.Json.GetProperty("state").GetString().Should().Be("blocked");
        providerView.Json.GetProperty("state").GetString().Should().Be("blocked");
        copied.Should().Be(token, "copying the link does not unblock it; regenerating does");
        reissued.Should().NotBe(token);
        oldLink.Status.Should().Be(410);
        newLink.Status.Should().Be(200);
        (await db.RoomSessions.AsNoTracking().SingleAsync(r => r.AppointmentId == s.Appointment, Ct)).FailedBirthDateCount.Should().Be(0);
        wrong.Concat([rightButBlocked, oldLink, newLink]).Should().OnlyContain(a => a.CacheControl == "no-store");
    }

    [Fact]
    public async Task Ice_NeedsThisRoomsCookie_AndAnOpenWindow()
    {
        // Arrange: a verified patient of this room, and a pass for another room.
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var token = await s.IssueLinkAsync(Ct);
        var second = await s.AddAppointmentAsync(s.Provider, s.Patient, StartsAt.AddHours(2), Ct);
        await s.IssueLinkAsync(Ct, appointment: second);
        await using var db = s.CreateDbContext();
        var verified = await ExecuteAsync(http => PublicRoomEndpoints.VerifyAsync(http, db, Options, s.DataProtection, token, new(Birth), InWindow, Ct));
        var cookie = CookieValue(verified);
        var secondRoom = await db.RoomSessions.AsNoTracking().SingleAsync(r => r.AppointmentId == second, Ct);
        var otherCookie = RoomCookie.Protect(s.DataProtection,
            new RoomPass(secondRoom.Id, second, EndsAt.AddHours(3), RoomTokens.LinkTag(secondRoom.EntryTokenHash!)));
        Task<Answer> Ice(string? c, DateTimeOffset now) =>
            ExecuteAsync(http => PublicRoomEndpoints.IceAsync(http, db, Options, Turn, s.DataProtection, token, now, Ct), c);

        // Act
        var noCookie = await Ice(null, InWindow);
        var tampered = await Ice(cookie[..^4] + "AAAA", InWindow);
        var otherRoom = await Ice(otherCookie, InWindow);
        var ok = await Ice(cookie, InWindow);
        await using (var provider = s.CreateDbContext())
        {
            await RoomService.EndAsync(provider, Options, Turn, s.Provider, s.Appointment, InWindow.AddMinutes(10), Ct);
        }
        var afterEnd = await Ice(cookie, InWindow.AddMinutes(11));

        // Assert
        noCookie.Status.Should().Be(401);
        tampered.Status.Should().Be(401);
        otherRoom.Status.Should().Be(401);
        ok.Status.Should().Be(200);
        var roomId = verified.Json.GetProperty("roomId").GetGuid();
        ok.Json.GetProperty("iceServers")[1].GetProperty("username").GetString().Should().Be($"{InWindow.AddHours(4).ToUnixTimeSeconds()}:{roomId}");
        ok.Json.GetProperty("iceTransportPolicy").GetString().Should().Be("all");
        afterEnd.Code.Should().Be((409, "expired"));
        new[] { noCookie, tampered, otherRoom, ok, afterEnd }.Should().OnlyContain(a => a.CacheControl == "no-store");
    }

    [Fact]
    public async Task Pass_FromTheOldLink_IsRejectedAfterRegenerate_AndEveryPassAfterTheRoomEnds()
    {
        // Arrange: a patient verified through the first link.
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var token = await s.IssueLinkAsync(Ct);
        await using var db = s.CreateDbContext();
        var oldCookie = CookieValue(await ExecuteAsync(http =>
            PublicRoomEndpoints.VerifyAsync(http, db, Options, s.DataProtection, token, new(Birth), InWindow, Ct)));
        var oldPass = RoomCookie.Unprotect(s.DataProtection, oldCookie, InWindow)!;
        var before = await RoomService.StateForPassAsync(db, Options, oldPass, InWindow, Ct);

        // Act: the provider regenerates the link; the patient verifies again with the new one; then the room is ended.
        var fresh = await s.IssueLinkAsync(Ct, now: InWindow, regenerate: true);
        var oldIce = await ExecuteAsync(http => PublicRoomEndpoints.IceAsync(http, db, Options, Turn, s.DataProtection, fresh, InWindow, Ct), oldCookie);
        var oldState = await RoomService.StateForPassAsync(db, Options, oldPass, InWindow, Ct);
        var newCookie = CookieValue(await ExecuteAsync(http =>
            PublicRoomEndpoints.VerifyAsync(http, db, Options, s.DataProtection, fresh, new(Birth), InWindow, Ct)));
        var newPass = RoomCookie.Unprotect(s.DataProtection, newCookie, InWindow)!;
        var newIce = await ExecuteAsync(http => PublicRoomEndpoints.IceAsync(http, db, Options, Turn, s.DataProtection, fresh, InWindow, Ct), newCookie);
        var newState = await RoomService.StateForPassAsync(db, Options, newPass, InWindow, Ct);
        await using (var provider = s.CreateDbContext())
        {
            await RoomService.EndAsync(provider, Options, Turn, s.Provider, s.Appointment, InWindow.AddMinutes(1), Ct);
        }
        var endedState = await RoomService.StateForPassAsync(db, Options, newPass, InWindow.AddMinutes(2), Ct);

        // Assert
        before.Should().Be(RoomState.Open);
        oldIce.Status.Should().Be(401);
        oldState.Should().BeNull();
        newIce.Status.Should().Be(200);
        newState.Should().Be(RoomState.Open);
        endedState.Should().BeNull();
    }

    [Fact]
    public async Task VerifiedPass_StillGetsIce_AfterTheSameLinkIsBlockedByWrongDates()
    {
        // Arrange: the patient verified; someone else then tries five wrong dates on the same link.
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var token = await s.IssueLinkAsync(Ct);
        await using var db = s.CreateDbContext();
        var cookie = CookieValue(await ExecuteAsync(http =>
            PublicRoomEndpoints.VerifyAsync(http, db, Options, s.DataProtection, token, new(Birth), InWindow, Ct)));
        for (var i = 0; i < 5; i++)
        {
            await ExecuteAsync(http => PublicRoomEndpoints.VerifyAsync(http, db, Options, s.DataProtection, token, new(Wrong), InWindow, Ct));
        }

        // Act
        var view = await ExecuteAsync(http => PublicRoomEndpoints.ViewAsync(http, db, Options, token, InWindow, Ct));
        var ice = await ExecuteAsync(http => PublicRoomEndpoints.IceAsync(http, db, Options, Turn, s.DataProtection, token, InWindow, Ct), cookie);
        var state = await RoomService.StateForPassAsync(db, Options, RoomCookie.Unprotect(s.DataProtection, cookie, InWindow)!, InWindow, Ct);

        // Assert: the link is blocked for new verifications, the verified pass is not (same link, not regenerated).
        view.Json.GetProperty("state").GetString().Should().Be("blocked");
        ice.Status.Should().Be(200);
        state.Should().Be(RoomState.Open);
    }

    [Fact]
    public async Task View_WithThisLinksPass_AddsRoomIdAndConsentPending_NeverWithoutOrWithAnotherLinksPass()
    {
        // Arrange: a verified patient (no recording consent yet) and a pass for another room.
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var token = await s.IssueLinkAsync(Ct);
        await using var db = s.CreateDbContext();
        var verified = await ExecuteAsync(http => PublicRoomEndpoints.VerifyAsync(http, db, Options, s.DataProtection, token, new(Birth), InWindow, Ct));
        var cookie = CookieValue(verified);
        var roomId = verified.Json.GetProperty("roomId").GetGuid();
        var second = await s.AddAppointmentAsync(s.Provider, s.Patient, StartsAt.AddHours(2), Ct);
        await s.IssueLinkAsync(Ct, appointment: second);
        var secondRoom = await db.RoomSessions.AsNoTracking().SingleAsync(r => r.AppointmentId == second, Ct);
        var otherCookie = RoomCookie.Protect(s.DataProtection,
            new RoomPass(secondRoom.Id, second, EndsAt.AddHours(3), RoomTokens.LinkTag(secondRoom.EntryTokenHash!)));
        Task<Answer> View(string t, string? c, DateTimeOffset now) =>
            ExecuteAsync(http => PublicRoomEndpoints.ViewAsync(http, db, Options, t, now, Ct, s.DataProtection), c);

        // Act
        var anonymous = await View(token, null, InWindow);
        var withPass = await View(token, cookie, InWindow);
        var otherRoomsPass = await View(token, otherCookie, InWindow);
        var forged = await View(token, cookie[..^4] + "AAAA", InWindow);
        await s.SignConsentAsync(InWindow, Ct);
        var afterConsent = await View(token, cookie, InWindow.AddMinutes(2));
        var fresh = await s.IssueLinkAsync(Ct, now: InWindow.AddMinutes(3), regenerate: true);
        var oldPassOnNewLink = await View(fresh, cookie, InWindow.AddMinutes(3));

        // Assert
        anonymous.Json.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("state", "opensAt", "providerName");
        withPass.Json.GetProperty("roomId").GetGuid().Should().Be(roomId);
        withPass.Json.GetProperty("recordingConsentPending").GetBoolean().Should().BeTrue();
        withPass.Json.EnumerateObject().Select(p => p.Name).Should()
            .BeEquivalentTo("state", "opensAt", "providerName", "roomId", "recordingConsentPending");
        otherRoomsPass.Json.TryGetProperty("roomId", out _).Should().BeFalse();
        forged.Json.TryGetProperty("roomId", out _).Should().BeFalse();
        afterConsent.Json.GetProperty("recordingConsentPending").GetBoolean().Should().BeFalse();
        oldPassOnNewLink.Status.Should().Be(200);
        oldPassOnNewLink.Json.TryGetProperty("roomId", out _).Should().BeFalse();
        oldPassOnNewLink.Json.TryGetProperty("recordingConsentPending", out _).Should().BeFalse();
        new[] { anonymous, withPass, otherRoomsPass, forged, afterConsent, oldPassOnNewLink }.Should().OnlyContain(a => a.CacheControl == "no-store");
    }

    [Fact]
    public async Task GetRoom_CookieAndAdmitted_ReturnsReturningTrue()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var (token, cookie) = await VerifiedAsync(s);
        await s.Db.ExecuteAsync("""UPDATE "RoomSessions" SET "AdmittedAt" = @at WHERE "AppointmentId" = @a""", Ct,
            ("a", s.Appointment), ("at", InWindow.ToUniversalTime()));
        await using var db = s.CreateDbContext();

        // Act
        var view = await ExecuteAsync(http => PublicRoomEndpoints.ViewAsync(http, db, Options, token, InWindow, Ct, s.DataProtection), cookie);

        // Assert
        view.Json.GetProperty("returning").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task GetRoom_CookieNotAdmitted_OmitsReturning()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var (token, cookie) = await VerifiedAsync(s);
        await using var db = s.CreateDbContext();

        // Act
        var view = await ExecuteAsync(http => PublicRoomEndpoints.ViewAsync(http, db, Options, token, InWindow, Ct, s.DataProtection), cookie);

        // Assert
        view.Json.TryGetProperty("roomId", out _).Should().BeTrue();
        view.Json.TryGetProperty("returning", out _).Should().BeFalse();
    }

    [Fact]
    public async Task GetRoom_RoomEnded_OmitsReturning()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var (token, cookie) = await VerifiedAsync(s);
        await s.Db.ExecuteAsync("""UPDATE "RoomSessions" SET "AdmittedAt" = @at WHERE "AppointmentId" = @a""", Ct,
            ("a", s.Appointment), ("at", InWindow.ToUniversalTime()));
        await using var db = s.CreateDbContext();
        Task<Answer> View() =>
            ExecuteAsync(http => PublicRoomEndpoints.ViewAsync(http, db, Options, token, InWindow, Ct, s.DataProtection), cookie);
        var beforeEnd = await View();
        await s.Db.ExecuteAsync("""UPDATE "RoomSessions" SET "EndedAt" = @at WHERE "AppointmentId" = @a""", Ct,
            ("a", s.Appointment), ("at", InWindow.ToUniversalTime()));

        // Act
        var afterEnd = await View();

        // Assert: the same cookie gave returning before the end, so the cookie path was exercised and only the end removes it.
        beforeEnd.Json.GetProperty("returning").GetBoolean().Should().BeTrue();
        afterEnd.Json.TryGetProperty("returning", out _).Should().BeFalse();
    }

    [Fact]
    public async Task GetRoom_NoCookie_OmitsReturning()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var (token, _) = await VerifiedAsync(s);
        await s.Db.ExecuteAsync("""UPDATE "RoomSessions" SET "AdmittedAt" = @at WHERE "AppointmentId" = @a""", Ct,
            ("a", s.Appointment), ("at", InWindow.ToUniversalTime()));
        await using var db = s.CreateDbContext();

        // Act
        var view = await ExecuteAsync(http => PublicRoomEndpoints.ViewAsync(http, db, Options, token, InWindow, Ct, s.DataProtection));

        // Assert
        view.Json.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("state", "opensAt", "providerName");
    }

    private static async Task<(string Token, string Cookie)> VerifiedAsync(RoomScene s)
    {
        var token = await s.IssueLinkAsync(Ct);
        await using var db = s.CreateDbContext();
        var verified = await ExecuteAsync(http => PublicRoomEndpoints.VerifyAsync(http, db, Options, s.DataProtection, token, new(Birth), InWindow, Ct));
        return (token, CookieValue(verified));
    }

    [Fact]
    public async Task Verify_AfterTheWindowCloses_Is409Expired()
    {
        // Arrange
        await using var s = await RoomScene.CreateAsync(fixture, Ct);
        var token = await s.IssueLinkAsync(Ct);
        await using var db = s.CreateDbContext();

        // Act
        var late = await ExecuteAsync(http =>
            PublicRoomEndpoints.VerifyAsync(http, db, Options, s.DataProtection, token, new(Birth), EndsAt.AddMinutes(31), Ct));

        // Assert
        late.Code.Should().Be((409, "expired"));
        late.Json.GetProperty("state").GetString().Should().Be("expired");
        late.SetCookie.Should().BeEmpty();
        late.CacheControl.Should().Be("no-store");
    }

    private static string CookieValue(Answer answer)
    {
        var header = answer.SetCookie;
        var start = header.IndexOf('=') + 1;
        return header[start..header.IndexOf(';', start)];
    }
}
