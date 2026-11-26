using Anamnys.Server.OwnRoom;
using Anamnys.Server.Sharing;
using FluentAssertions;
using Microsoft.AspNetCore.Http;

namespace Anamnys.Tests.Sharing;

// The trace redaction of the patients' link tokens (Extensions.ConfigureOpenTelemetry).
public class PublicTokenPathsTests
{
    private const string Token = "AbCdEfGhIjKlMnOpQrStUvWxYz0123456789-_AbCdE";

    [Theory]
    [InlineData("/api/public/room/{0}", "/api/public/room/{{token}}")]
    [InlineData("/api/public/room/{0}/verify", "/api/public/room/{{token}}/verify")]
    [InlineData("/api/public/room/{0}/ice", "/api/public/room/{{token}}/ice")]
    [InlineData("/api/public/recording-consents/{0}", "/api/public/recording-consents/{{token}}")]
    [InlineData("/api/public/recording-consents/revoke/{0}", "/api/public/recording-consents/revoke/{{token}}")]
    [InlineData("/api/public/appointment-confirmations/{0}", "/api/public/appointment-confirmations/{{token}}")]
    [InlineData("/patient/sala/{0}", "/patient/sala/{{token}}")]
    [InlineData("/patient/confirmar/{0}", "/patient/confirmar/{{token}}")]
    [InlineData("/patient/consentimento/{0}", "/patient/consentimento/{{token}}")]
    [InlineData("/patient/consentimento/revogar/{0}", "/patient/consentimento/revogar/{{token}}")]
    [InlineData("/patient/convite/{0}", "/patient/convite/{{token}}")]
    [InlineData("GET /api/public/room/{0}", "GET /api/public/room/{{token}}")]
    [InlineData("/api/public/room/{0}?x=1", "/api/public/room/{{token}}?x=1")]
    [InlineData("https://host.test/patient/sala/{0}", "https://host.test/patient/sala/{{token}}")]
    public void Redact_ReplacesTheTokenSegment(string pathFormat, string expectedFormat)
    {
        // Arrange
        var path = string.Format(pathFormat, Token);

        // Act
        var redacted = PublicTokenPaths.Redact(path);

        // Assert
        redacted.Should().Be(string.Format(expectedFormat, Token));
        redacted.Should().NotContain(Token);
    }

    [Fact]
    public void Redact_ARealRoomToken_AndAPathString()
    {
        // Arrange
        var token = RoomTokens.NewToken();

        // Act / Assert
        PublicTokenPaths.Redact(new PathString($"/patient/sala/{token}")).Should().Be("/patient/sala/{token}");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/api/appointments/0f8fad5b-d9cb-469f-a165-70867728950e/room")]
    [InlineData("/api/public/room/AbCdEfGhIjKlMnOpQrStUvWxYz0123456789-_AbCd")]
    [InlineData("/api/public/room/AbCdEfGhIjKlMnOpQrStUvWxYz0123456789-_AbCdEf")]
    [InlineData("/api/public/room/AbCdEfGhIjKlMnOpQrStUvWxYz0123456789+/AbCdE")]
    [InlineData("GET")]
    public void Redact_LeavesEverythingElse_ReturnsNull(string? path) =>
        PublicTokenPaths.Redact(path).Should().BeNull();
}
