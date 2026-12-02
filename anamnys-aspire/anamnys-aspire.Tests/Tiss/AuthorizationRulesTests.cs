using Anamnys.Server.Data.Entities;
using Anamnys.Server.Tiss;
using FluentAssertions;

namespace Anamnys.Tests.Tiss;

// AuthorizationRules (design/specs/2026-12-02-insurer-authorizations-design.md §1, §3): the balance, the status with its
// thresholds (2 sessions, 15 days) and whether an authorization covers a code on a date.
public class AuthorizationRulesTests
{
    private static readonly DateOnly Today = new(2026, 11, 10);

    [Theory]
    [InlineData(12, 0, 12)]
    [InlineData(12, 10, 2)]
    [InlineData(12, 12, 0)]
    public void Balance_AuthorizedMinusPerformed_ReturnsTheDifference(int authorized, int performed, int expected)
    {
        // Arrange

        // Act
        var balance = AuthorizationRules.Balance(authorized, performed);

        // Assert
        balance.Should().Be(expected);
    }

    [Fact]
    public void Thresholds_AreTwoSessionsAndFifteenDays()
    {
        // Arrange

        // Act
        var sessions = AuthorizationRules.AlertBalanceSessions;
        var days = AuthorizationRules.AlertDaysToEnd;

        // Assert
        sessions.Should().Be(2);
        days.Should().Be(15);
    }

    [Theory]
    [InlineData(12, 60, "ativa")]
    [InlineData(4, 60, "ativa")]
    [InlineData(3, 60, "ativa")]
    [InlineData(2, 60, "alerta")]
    [InlineData(1, 60, "alerta")]
    [InlineData(0, 60, "encerrada")]
    [InlineData(-1, 60, "encerrada")]
    [InlineData(12, 16, "ativa")]
    [InlineData(12, 15, "alerta")]
    [InlineData(12, 1, "alerta")]
    [InlineData(12, 0, "alerta")]
    [InlineData(12, -1, "encerrada")]
    [InlineData(0, 0, "encerrada")]
    [InlineData(2, 15, "alerta")]
    [InlineData(3, 16, "ativa")]
    public void Status_BalanceAndDaysToTheEndOfValidity_AppliesTheBoundaries(int balance, int daysToEnd, string expected)
    {
        // Arrange
        var validUntil = Today.AddDays(daysToEnd);

        // Act
        var status = AuthorizationRules.Status(balance, validUntil, Today);

        // Assert
        status.Should().Be(expected);
    }

    [Fact]
    public void Status_TwelveSessionsTenPerformedFifteenDaysLeft_IsAlerta()
    {
        // Arrange
        var balance = AuthorizationRules.Balance(12, 10);

        // Act
        var status = AuthorizationRules.Status(balance, Today.AddDays(15), Today);

        // Assert
        status.Should().Be("alerta");
    }

    [Theory]
    [InlineData("50000470", "2026-11-01", true)]
    [InlineData("50000470", "2026-12-31", true)]
    [InlineData("50000470", "2026-10-31", false)]
    [InlineData("50000470", "2027-01-01", false)]
    [InlineData("50001183", "2026-11-15", false)]
    [InlineData(null, "2026-11-15", false)]
    public void Covers_CodeAndValidityBoundsInclusive_ReturnsWhetherTheAuthorizationApplies(string? code, string date, bool expected)
    {
        // Arrange
        var authorization = new InsurerAuthorization { ProcedureCode = "50000470", ValidFrom = new DateOnly(2026, 11, 1), ValidUntil = new DateOnly(2026, 12, 31) };

        // Act
        var covers = AuthorizationRules.Covers(authorization, code, DateOnly.Parse(date));

        // Assert
        covers.Should().Be(expected);
    }
}
