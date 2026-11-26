using System.Globalization;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Anamnys.Server.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace Anamnys.Server.OwnRoom;

// The patient's credential on the signalling hub (design/specs/2026-11-21-own-room-call-design.md §3): the room cookie
// (RoomCookie), accepted only while RoomService.StateForPassAsync says the room is open for it. A pass from a regenerated
// link, for an ended room or outside the window is no principal at all, so the hub's negotiate answers 401. The principal
// carries the pass's ids only; it never reaches any other endpoint (no group lists this scheme). Only requests with
// ?role=patient are looked at. On WebSockets this runs at negotiate and connect; a long-polling or SSE client is
// re-authenticated on every request, so for it a revoked pass ends the connection at the next poll (401).
public sealed class RoomPassHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    IDataProtectionProvider dataProtection, TimeProvider clock)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "room-pass";
    private const string RoomClaim = "anamnys:room";
    private const string AppointmentClaim = "anamnys:room_appointment";
    private const string ExpiresClaim = "anamnys:room_expires";
    private const string LinkTagClaim = "anamnys:room_link";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        // Only a connection that asks for the patient role reads the pass: a provider whose browser also holds a room cookie
        // costs no database read here.
        if (!string.Equals(Request.Query[RoomHub.RoleQuery], RoomHub.PatientRole, StringComparison.Ordinal))
        {
            return AuthenticateResult.NoResult();
        }
        var now = clock.GetUtcNow();
        if (RoomCookie.Read(Context, dataProtection, now) is not { } pass)
        {
            return AuthenticateResult.NoResult();
        }
        var db = Context.RequestServices.GetRequiredService<AnamnysDbContext>();
        var roomOptions = Context.RequestServices.GetRequiredService<OwnRoomOptions>();
        if (await RoomService.StateForPassAsync(db, roomOptions, pass, now, Context.RequestAborted) != RoomState.Open)
        {
            return AuthenticateResult.NoResult();
        }
        var identity = new ClaimsIdentity(
        [
            new Claim(RoomClaim, pass.RoomId.ToString()),
            new Claim(AppointmentClaim, pass.AppointmentId.ToString()),
            new Claim(ExpiresClaim, pass.ExpiresAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
            new Claim(LinkTagClaim, pass.LinkTag),
        ], SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    // The pass a room-pass principal was built from, or null for any other principal.
    public static RoomPass? PassOf(ClaimsPrincipal? user)
    {
        if (user is null
            || !Guid.TryParse(user.FindFirstValue(RoomClaim), out var roomId)
            || !Guid.TryParse(user.FindFirstValue(AppointmentClaim), out var appointmentId)
            || !long.TryParse(user.FindFirstValue(ExpiresClaim), NumberStyles.None, CultureInfo.InvariantCulture, out var unix)
            || user.FindFirstValue(LinkTagClaim) is not { Length: > 0 } tag)
        {
            return null;
        }
        return new RoomPass(roomId, appointmentId, DateTimeOffset.FromUnixTimeSeconds(unix), tag);
    }
}
