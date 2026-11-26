using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Anamnys.Server.OwnRoom;
using FluentAssertions;

namespace Anamnys.Tests.OwnRoom;

public class TurnCredentialsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid RoomId = Guid.Parse("6f1c2b8e-3d4a-4e5f-9a0b-1c2d3e4f5a6b");

    private static OwnRoomOptions Options(string? secret = "s3cr3t") => new()
    {
        TurnSecret = secret,
        TurnUrls = ["stun:turn.test:3478", "turn:turn.test:3478?transport=udp", "turn:turn.test:3478?transport=tcp", "turns:turn.test:443?transport=tcp"],
    };

    [Fact]
    public void Issue_ListsStunWithoutCredentials_AndTurnWithTheRestApiCredentials()
    {
        // Arrange
        var turn = new TurnCredentials(Options());

        // Act
        var servers = turn.Issue(RoomId, Now);

        // Assert
        servers.Should().HaveCount(2);
        servers[0].Urls.Should().Equal("stun:turn.test:3478");
        servers[0].Username.Should().BeNull();
        servers[0].Credential.Should().BeNull();
        servers[1].Urls.Should().Equal("turn:turn.test:3478?transport=udp", "turn:turn.test:3478?transport=tcp", "turns:turn.test:443?transport=tcp");
        var expiry = Now.AddHours(4).ToUnixTimeSeconds();
        servers[1].Username.Should().Be($"{expiry}:{RoomId}");
        servers[1].Credential.Should().Be(Convert.ToBase64String(
            HMACSHA1.HashData(Encoding.UTF8.GetBytes("s3cr3t"), Encoding.UTF8.GetBytes($"{expiry}:{RoomId}"))));
    }

    [Fact]
    public void Credential_IsCoturnsHmacSha1_OfTheUsername()
    {
        // Arrange: the published HMAC-SHA1 vector (key "key"): de7c9b85b8b78aa6bc8a7a36f70a90701c9db4d9, here in base64.
        const string username = "The quick brown fox jumps over the lazy dog";

        // Act
        var credential = TurnCredentials.Credential("key", username);

        // Assert
        credential.Should().Be("3nybhbi3iqa8ino29wqQcBydtNk=");
    }

    [Fact]
    public void Issue_ExpiryIsFourHoursAfterIssue_AndChangesWithTime()
    {
        // Arrange
        var turn = new TurnCredentials(Options());

        // Act
        var first = turn.Issue(RoomId, Now)[1];
        var later = turn.Issue(RoomId, Now.AddMinutes(1))[1];

        // Assert
        long.Parse(first.Username!.Split(':')[0]).Should().Be(Now.Add(TurnCredentials.Ttl).ToUnixTimeSeconds());
        TurnCredentials.Ttl.Should().Be(TimeSpan.FromHours(4));
        later.Username.Should().NotBe(first.Username);
        later.Credential.Should().NotBe(first.Credential);
    }

    [Fact]
    public void Issue_WithoutSecret_ListsOnlyStun()
    {
        // Arrange
        var turn = new TurnCredentials(Options(secret: null));

        // Act
        var servers = turn.Issue(RoomId, Now);

        // Assert
        servers.Should().ContainSingle().Which.Urls.Should().Equal("stun:turn.test:3478");
    }

    [Fact]
    public void IceServer_SerializesAsRtcIceServer_WithoutNullCredentials()
    {
        // Arrange
        var servers = new TurnCredentials(Options()).Issue(RoomId, Now);

        // Act
        var json = JsonSerializer.Serialize(servers, JsonSerializerOptions.Web);

        // Assert
        using var document = JsonDocument.Parse(json);
        document.RootElement[0].TryGetProperty("username", out _).Should().BeFalse();
        document.RootElement[0].GetProperty("urls").GetArrayLength().Should().Be(1);
        document.RootElement[1].GetProperty("username").GetString().Should().EndWith(RoomId.ToString());
        document.RootElement[1].GetProperty("credential").GetString().Should().NotBeEmpty();
    }

    [Fact]
    public void TransportPolicy_IsRelayOnlyWithForceRelay()
    {
        // Arrange / Act / Assert
        new TurnCredentials(new OwnRoomOptions()).TransportPolicy.Should().Be("all");
        new TurnCredentials(new OwnRoomOptions { ForceRelay = true }).TransportPolicy.Should().Be("relay");
    }

    [Fact]
    public void Problem_OutsideDevelopment_RequiresSecretAndTurnsUrl_UnlessDisabled()
    {
        // Arrange
        var complete = Options();
        var noSecret = Options(secret: " ");
        var noTls = new OwnRoomOptions { TurnSecret = "x", TurnUrls = ["stun:t:3478", "turn:t:3478"] };
        var forceRelay = Options();
        forceRelay.ForceRelay = true;
        var disabled = new OwnRoomOptions { Enabled = false };

        // Act / Assert
        OwnRoomOptions.Problem(complete, isDevelopment: false).Should().BeNull();
        OwnRoomOptions.Problem(noSecret, isDevelopment: false).Should().Contain("OwnRoom:TurnSecret");
        OwnRoomOptions.Problem(noTls, isDevelopment: false).Should().Contain("turns:");
        OwnRoomOptions.Problem(forceRelay, isDevelopment: false).Should().Contain("ForceRelay");
        OwnRoomOptions.Problem(disabled, isDevelopment: false).Should().BeNull();
        OwnRoomOptions.Problem(new OwnRoomOptions(), isDevelopment: true).Should().BeNull();
    }

    [Fact]
    public void SplitUrls_TurnsThePublishListIntoTheIceUrls_AndKeepsTheTurnsGuard()
    {
        // Arrange: the recommended production set in the one turn-public-url parameter.
        var raw = " stun:turn.example.com:3478, turn:turn.example.com:3478?transport=udp ,turn:turn.example.com:3478?transport=tcp,,"
            + "turns:turn.example.com:443?transport=tcp";

        // Act
        var urls = OwnRoomOptions.SplitUrls([raw]);
        var withoutTls = OwnRoomOptions.SplitUrls(["stun:turn.example.com:3478,turn:turn.example.com:3478?transport=udp"]);

        // Assert
        urls.Should().Equal("stun:turn.example.com:3478", "turn:turn.example.com:3478?transport=udp",
            "turn:turn.example.com:3478?transport=tcp", "turns:turn.example.com:443?transport=tcp");
        OwnRoomOptions.SplitUrls(["stun:a:3478", "turn:a:3478"]).Should().Equal("stun:a:3478", "turn:a:3478");
        OwnRoomOptions.Problem(new OwnRoomOptions { TurnSecret = "x", TurnUrls = urls }, isDevelopment: false).Should().BeNull();
        OwnRoomOptions.Problem(new OwnRoomOptions { TurnSecret = "x", TurnUrls = withoutTls }, isDevelopment: false).Should().Contain("turns:");
    }
}
