namespace Anamnys.Server.OwnRoom;

// Configuration section "OwnRoom" (design/specs/2026-11-21-own-room-call-design.md §3). TurnSecret is coturn's
// static-auth-secret (the AppHost secret parameter turn-secret); TurnUrls are the stun:, turn: and turns: URLs handed to
// the browsers. Enabled (default true) turns the room on for the whole server; ForceRelay (development only) makes the
// clients use iceTransportPolicy "relay" so TURN can be exercised by hand.
public sealed class OwnRoomOptions
{
    public const string Section = "OwnRoom";

    public bool Enabled { get; set; } = true;
    public string? TurnSecret { get; set; }
    public string[] TurnUrls { get; set; } = [];
    public bool ForceRelay { get; set; }

    // Each configured entry may itself be a comma-separated list: publish mode passes the whole production set (stun:,
    // turn: over udp and tcp, turns: on 443) in the one AppHost parameter turn-public-url. A comma never occurs in an ICE URL.
    public static string[] SplitUrls(IEnumerable<string?> urls) =>
        [.. urls.SelectMany(u => (u ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))];

    // Why the server must not start, or null. Outside Development an enabled room needs a TURN secret and at least one
    // turns: (TURN over TLS) URL; ForceRelay is a development aid only.
    public static string? Problem(OwnRoomOptions options, bool isDevelopment)
    {
        if (isDevelopment || !options.Enabled)
        {
            return null;
        }
        if (string.IsNullOrWhiteSpace(options.TurnSecret))
        {
            return "OwnRoom:TurnSecret must be set outside Development when OwnRoom:Enabled is true (the coturn static-auth-secret).";
        }
        if (!options.TurnUrls.Any(u => u.StartsWith("turns:", StringComparison.OrdinalIgnoreCase)))
        {
            return "OwnRoom:TurnUrls must include a turns: URL (TURN over TLS) outside Development when OwnRoom:Enabled is true.";
        }
        if (options.ForceRelay)
        {
            return "OwnRoom:ForceRelay is a development option and must be false outside Development.";
        }
        return null;
    }
}
