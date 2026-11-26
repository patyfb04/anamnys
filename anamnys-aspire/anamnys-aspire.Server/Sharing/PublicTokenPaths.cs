namespace Anamnys.Server.Sharing;

// Keeps the patients' link tokens out of the exported traces (documentation/48-own-room-call.md, privacy). The room,
// consent, revocation, confirmation and invitation links all carry 32 random bytes as base64url, which is 43 characters
// (RoomTokens, ConsentTokens, AppointmentConfirmations, PatientInvitations). Those tokens reach request paths: the public
// APIs (/api/public/room/{token}, /api/public/recording-consents/{token}, ...) and, in published builds, the patient
// app's deep links (/patient/sala/{token}, ...). Redact replaces every path segment with that shape by {token}. A GUID is
// 36 characters and never matches. The share page (/s/{token}) is not traced at all (ShareEndpoints.IsTokenPagePath).
public static class PublicTokenPaths
{
    public const string Placeholder = "{token}";
    private const int TokenLength = 43;

    // The value with every token-shaped path segment replaced, or null when there was none (leave the value as it is).
    // Works on a bare path, on "GET /path" (a span name) and on a path with a query string (http.target).
    public static string? Redact(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }
        var queryAt = value.IndexOf('?');
        var path = queryAt < 0 ? value : value[..queryAt];
        var segments = path.Split('/');
        var changed = false;
        for (var i = 0; i < segments.Length; i++)
        {
            if (IsTokenShaped(segments[i]))
            {
                segments[i] = Placeholder;
                changed = true;
            }
        }
        return changed ? string.Join('/', segments) + (queryAt < 0 ? "" : value[queryAt..]) : null;
    }

    public static string? Redact(PathString path) => Redact(path.Value);

    private static bool IsTokenShaped(string segment) =>
        segment.Length == TokenLength && segment.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_');
}
