using System.Security.Cryptography;
using System.Text;
using Anamnys.Server.Patients;
using Microsoft.AspNetCore.DataProtection;

namespace Anamnys.Server.OwnRoom;

// The patient's room link token (design/specs/2026-11-21-own-room-call-design.md §3): 32 random bytes as base64url
// (43 characters). Stored as its SHA-256 (lookup) and as Data Protection ciphertext (re-sending the same link); never in
// clear. Nothing identifying is in the link.
public static class RoomTokens
{
    private const int TokenLength = 43;

    public static string NewToken() => PatientInvitationTokens.NewToken();

    public static byte[] Hash(string token) => PatientInvitationTokens.Hash(token);

    public static bool IsWellFormed(string? token) =>
        token is { Length: TokenLength } && token.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_');

    public static Uri Link(Uri portalBaseUrl, string token) => new($"{portalBaseUrl.ToString().TrimEnd('/')}/sala/{token}");

    // Which link a room pass was verified with: the first 8 bytes of the token's SHA-256, hex. Not the token, and no use
    // without the data-protected cookie that carries it.
    public static string LinkTag(byte[] hash) => Convert.ToHexString(hash, 0, 8);

    // The stored, encrypted copy of the token (RoomSessions.EntryTokenProtected), so the same link can be sent again.
    public const string ProtectionPurpose = "Anamnys.OwnRoom.EntryToken.v1";

    public static byte[] Protect(IDataProtectionProvider dataProtection, string token) =>
        dataProtection.CreateProtector(ProtectionPurpose).Protect(Encoding.UTF8.GetBytes(token));

    // The token, or null when there is none or it can no longer be decrypted (key rotated or lost), or it does not match
    // the stored hash.
    public static string? TryUnprotect(IDataProtectionProvider dataProtection, byte[]? protectedToken, byte[]? hash)
    {
        if (protectedToken is null || hash is null)
        {
            return null;
        }
        try
        {
            var token = Encoding.UTF8.GetString(dataProtection.CreateProtector(ProtectionPurpose).Unprotect(protectedToken));
            return IsWellFormed(token) && Hash(token).SequenceEqual(hash) ? token : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
