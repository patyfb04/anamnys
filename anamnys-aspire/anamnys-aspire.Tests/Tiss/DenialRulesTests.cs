using Anamnys.Server.Tiss;
using FluentAssertions;

namespace Anamnys.Tests.Tiss;

// design/specs/2026-12-03-denial-history-design.md §1 "Total / partial" and "Appeal": the status that follows from the amounts and
// the appeal transitions (none to sent to recovered or kept, and sent back to none).
public class DenialRulesTests
{
    [Theory]
    [InlineData(150, 0, "paid")]
    [InlineData(150, 0.01, "paid")]
    [InlineData(150, 149.99, "paid")]
    [InlineData(150, 150, "denied")]
    [InlineData(300, 300, "denied")]
    public void StatusFor_TotalAndDeniedSum_ReturnsDeniedOnlyWhenEverythingIsDenied(double total, double denied, string expected)
    {
        // Arrange
        var (value, sum) = ((decimal)total, (decimal)denied);

        // Act
        var status = DenialRules.StatusFor(value, sum);

        // Assert
        status.Should().Be(expected);
    }

    [Fact]
    public void PaidAmount_IsTheGuideValueMinusTheDeniedSum()
    {
        // Arrange / Act
        var partial = DenialRules.PaidAmount(150m, 50m);
        var total = DenialRules.PaidAmount(150m, 150m);

        // Assert
        partial.Should().Be(100m);
        total.Should().Be(0m);
    }

    [Theory]
    [InlineData(1, 3, 33.33)]
    [InlineData(25, 220, 11.36)]
    [InlineData(0, 100, 0)]
    [InlineData(5, 0, 0)]
    public void Percent_RoundsToTwoDecimals_AndIsZeroWithoutADenominator(double part, double whole, double expected) =>
        DenialRules.Percent((decimal)part, (decimal)whole).Should().Be((decimal)expected);

    [Theory]
    [InlineData("none", "sent", true)]
    [InlineData("sent", "recovered", true)]
    [InlineData("sent", "kept", true)]
    [InlineData("sent", "none", true)]
    [InlineData("none", "recovered", false)]
    [InlineData("none", "kept", false)]
    [InlineData("none", "none", false)]
    [InlineData("sent", "sent", false)]
    [InlineData("recovered", "none", false)]
    [InlineData("recovered", "sent", false)]
    [InlineData("kept", "none", false)]
    [InlineData("kept", "recovered", false)]
    public void CanMove_AppealTransitions_OnlyTheAllowedOnes(string from, string to, bool allowed) =>
        DenialRules.CanMove(from, to).Should().Be(allowed);
}
