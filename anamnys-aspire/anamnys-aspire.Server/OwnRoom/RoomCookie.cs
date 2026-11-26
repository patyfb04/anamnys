using System.Globalization;
using Microsoft.AspNetCore.DataProtection;

namespace Anamnys.Server.OwnRoom;

// What the room cookie proves: the holder verified the date of birth for this room, through the link whose hash starts
// with LinkTag (RoomTokens.LinkTag), valid until the window closes. A regenerated link (new hash) or an ended room makes
// the pass worthless (RoomService.PassMatches).
public sealed record RoomPass(Guid RoomId, Guid AppointmentId, DateTimeOffset ExpiresAt, string LinkTag);

// The patient's room cookie (design/specs/2026-11-21-own-room-call-design.md §3): HttpOnly, Secure, SameSite=Strict,
// Path=/ (__Host-), its value a data-protected "roomId|appointmentId|unixExpiry|linkTag". One room at a time: verifying for
// another room replaces it. The signalling hub reads it with Read and checks it with RoomService.StateForPassAsync.
public static class RoomCookie
{
    public const string Name = "__Host-anamnys-room";
    private const string Purpose = "Anamnys.OwnRoom.RoomCookie";

    public static string Protect(IDataProtectionProvider dataProtection, RoomPass pass) =>
        dataProtection.CreateProtector(Purpose).Protect(
            $"{pass.RoomId:N}|{pass.AppointmentId:N}|{pass.ExpiresAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}|{pass.LinkTag}");

    // The pass in the value, or null when it is missing, tampered with, malformed or expired.
    public static RoomPass? Unprotect(IDataProtectionProvider dataProtection, string? value, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }
        string plain;
        try
        {
            plain = dataProtection.CreateProtector(Purpose).Unprotect(value);
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or FormatException)
        {
            return null;
        }
        var parts = plain.Split('|');
        if (parts.Length != 4 || !Guid.TryParseExact(parts[0], "N", out var roomId) || !Guid.TryParseExact(parts[1], "N", out var appointmentId)
            || !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var unix) || parts[3].Length == 0)
        {
            return null;
        }
        var expiresAt = DateTimeOffset.FromUnixTimeSeconds(unix);
        return expiresAt < now ? null : new RoomPass(roomId, appointmentId, expiresAt, parts[3]);
    }

    public static RoomPass? Read(HttpContext http, IDataProtectionProvider dataProtection, DateTimeOffset now) =>
        Unprotect(dataProtection, http.Request.Cookies[Name], now);

    public static void Append(HttpContext http, IDataProtectionProvider dataProtection, RoomPass pass) =>
        http.Response.Cookies.Append(Name, Protect(dataProtection, pass), new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Path = "/",
            Expires = pass.ExpiresAt,
            IsEssential = true,
        });
}
