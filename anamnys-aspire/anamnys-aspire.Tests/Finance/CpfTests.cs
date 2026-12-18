using Anamnys.Server.Finance;
using FluentAssertions;

namespace Anamnys.Tests.Finance;

// design/specs/2026-12-17-session-receipts-design.md §1: 11 digits after stripping `.`/`-`/spaces, not all equal, both check digits valid.
public class CpfTests
{
    [Theory]
    [InlineData("52998224725", "52998224725")]
    [InlineData("529.982.247-25", "52998224725")]
    [InlineData(" 529 982 247 25 ", "52998224725")]
    [InlineData("111.444.777-35", "11144477735")]
    [InlineData("11144477735", "11144477735")]
    public void Normalize_ValidCpf_ReturnsTheBareDigits(string text, string expected)
    {
        // Arrange

        // Act
        var normalized = Cpf.Normalize(text);

        // Assert
        normalized.Should().Be(expected);
    }

    [Theory]
    [InlineData("52998224726")]
    [InlineData("52998224735")]
    [InlineData("11111111111")]
    [InlineData("000.000.000-00")]
    [InlineData("5299822472")]
    [InlineData("529982247255")]
    [InlineData("5299822472a")]
    [InlineData("")]
    [InlineData(null)]
    public void Normalize_InvalidCpf_ReturnsNull(string? text)
    {
        // Arrange

        // Act
        var normalized = Cpf.Normalize(text);

        // Assert
        normalized.Should().BeNull();
        Cpf.IsValid(text).Should().BeFalse();
    }

    [Fact]
    public void Format_BareDigits_ReturnsTheMaskedCpf()
    {
        // Arrange

        // Act
        var formatted = Cpf.Format("52998224725");

        // Assert
        formatted.Should().Be("529.982.247-25");
    }
}
