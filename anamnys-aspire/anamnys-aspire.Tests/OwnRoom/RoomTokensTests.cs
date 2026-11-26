using System.Security.Cryptography;
using System.Text;
using Anamnys.Server.OwnRoom;
using FluentAssertions;
using Microsoft.AspNetCore.DataProtection;

namespace Anamnys.Tests.OwnRoom;

public class RoomTokensTests
{
    [Fact]
    public void NewToken_Is43Base64UrlCharacters_AndDifferentEachTime()
    {
        // Arrange / Act
        var tokens = Enumerable.Range(0, 20).Select(_ => RoomTokens.NewToken()).ToList();

        // Assert
        tokens.Should().OnlyContain(t => t.Length == 43 && RoomTokens.IsWellFormed(t));
        tokens.Distinct().Should().HaveCount(20);
    }

    [Fact]
    public void Hash_IsTheSha256OfTheToken_AndNeverTheTokenItself()
    {
        // Arrange
        var token = RoomTokens.NewToken();

        // Act
        var hash = RoomTokens.Hash(token);

        // Assert
        hash.Should().Equal(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        hash.Should().HaveCount(32);
        Encoding.UTF8.GetString(hash).Should().NotContain(token);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA+")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA/")]
    public void IsWellFormed_WrongLengthOrAlphabet_ReturnsFalse(string? token) =>
        RoomTokens.IsWellFormed(token).Should().BeFalse();

    [Fact]
    public void Protect_RoundTripsWithTheSameKeys_AndFailsClosedWithOtherKeysOrAnotherHash()
    {
        // Arrange
        var keys = new EphemeralDataProtectionProvider();
        var token = RoomTokens.NewToken();

        // Act
        var stored = RoomTokens.Protect(keys, token);

        // Assert
        Encoding.UTF8.GetString(stored).Should().NotContain(token);
        RoomTokens.TryUnprotect(keys, stored, RoomTokens.Hash(token)).Should().Be(token);
        RoomTokens.TryUnprotect(new EphemeralDataProtectionProvider(), stored, RoomTokens.Hash(token)).Should().BeNull();
        RoomTokens.TryUnprotect(keys, stored, RoomTokens.Hash(RoomTokens.NewToken())).Should().BeNull();
        RoomTokens.TryUnprotect(keys, null, RoomTokens.Hash(token)).Should().BeNull();
        RoomTokens.TryUnprotect(keys, stored, null).Should().BeNull();
    }

    [Fact]
    public void Link_IsThePatientAppRoomRoute_WithOnlyTheToken()
    {
        // Arrange
        var token = RoomTokens.NewToken();

        // Act
        var link = RoomTokens.Link(new Uri("https://portal.test/patient/"), token);

        // Assert
        link.ToString().Should().Be($"https://portal.test/patient/sala/{token}");
    }
}
