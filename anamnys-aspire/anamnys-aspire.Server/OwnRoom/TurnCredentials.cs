using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace Anamnys.Server.OwnRoom;

// One RTCIceServer as the browser takes it. STUN entries carry no credentials.
public sealed record IceServer(
    string[] Urls,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Username = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Credential = null);

// TURN REST API credentials for coturn's use-auth-secret (design/specs/2026-11-21-own-room-call-design.md §3): username
// "{unixExpiry}:{roomId}", credential base64(HMAC-SHA1(secret, username)), valid 4 hours. Handed only to the room's
// participants. Without a secret only the STUN URLs are listed.
public sealed class TurnCredentials(OwnRoomOptions options)
{
    public static readonly TimeSpan Ttl = TimeSpan.FromHours(4);

    public IceServer[] Issue(Guid roomId, DateTimeOffset now)
    {
        var stun = options.TurnUrls.Where(u => u.StartsWith("stun:", StringComparison.OrdinalIgnoreCase)).ToArray();
        var turn = options.TurnUrls.Where(u => u.StartsWith("turn:", StringComparison.OrdinalIgnoreCase)
            || u.StartsWith("turns:", StringComparison.OrdinalIgnoreCase)).ToArray();
        List<IceServer> servers = [];
        if (stun.Length > 0)
        {
            servers.Add(new IceServer(stun));
        }
        if (turn.Length > 0 && !string.IsNullOrEmpty(options.TurnSecret))
        {
            var username = Username(roomId, now + Ttl);
            servers.Add(new IceServer(turn, username, Credential(options.TurnSecret, username)));
        }
        return [.. servers];
    }

    // "all", or "relay" with OwnRoom:ForceRelay (development).
    public string TransportPolicy => options.ForceRelay ? "relay" : "all";

    public static string Username(Guid roomId, DateTimeOffset expiresAt) => $"{expiresAt.ToUnixTimeSeconds()}:{roomId}";

    public static string Credential(string secret, string username) =>
        Convert.ToBase64String(HMACSHA1.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(username)));
}
