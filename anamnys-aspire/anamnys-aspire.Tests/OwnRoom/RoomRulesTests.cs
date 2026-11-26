using Anamnys.Server.OwnRoom;
using FluentAssertions;

namespace Anamnys.Tests.OwnRoom;

public class RoomRulesTests
{
    private static readonly DateTimeOffset StartsAt = new(2026, 11, 23, 13, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset EndsAt = StartsAt.AddMinutes(50);

    private static RoomFacts Facts(string status = "scheduled", string modality = "online", bool offer = true,
        DateTimeOffset? endedAt = null, int failed = 0) =>
        new(StartsAt, EndsAt, status, modality, offer, endedAt, failed);

    [Fact]
    public void Evaluate_BeforeTheWindow_IsNotYetOpen_WithTheOpeningTime()
    {
        // Arrange / Act
        var evaluation = RoomRules.Evaluate(Facts(), StartsAt.AddMinutes(-15).AddSeconds(-1));

        // Assert
        evaluation.State.Should().Be(RoomState.NotYetOpen);
        evaluation.OpensAt.Should().Be(StartsAt.AddMinutes(-15));
    }

    [Theory]
    [InlineData(-15)]
    [InlineData(0)]
    [InlineData(50)]
    [InlineData(80)]
    public void Evaluate_InsideTheWindowBothEndsIncluded_IsOpen(int minutesFromStart)
    {
        // Arrange / Act
        var evaluation = RoomRules.Evaluate(Facts(), StartsAt.AddMinutes(minutesFromStart));

        // Assert
        evaluation.State.Should().Be(RoomState.Open);
        evaluation.OpensAt.Should().BeNull();
    }

    [Fact]
    public void Evaluate_AfterEndsAtPlus30Minutes_IsExpired() =>
        RoomRules.Evaluate(Facts(), EndsAt.AddMinutes(30).AddSeconds(1)).State.Should().Be(RoomState.Expired);

    [Theory]
    [InlineData("cancelled")]
    [InlineData("attended")]
    [InlineData("no_show")]
    public void Evaluate_CancelledOrCompletedAppointment_IsExpired(string status) =>
        RoomRules.Evaluate(Facts(status: status), StartsAt).State.Should().Be(RoomState.Expired);

    [Theory]
    [InlineData("scheduled")]
    [InlineData("confirmed")]
    public void Evaluate_ScheduledOrConfirmed_IsOpenInTheWindow(string status) =>
        RoomRules.Evaluate(Facts(status: status), StartsAt).State.Should().Be(RoomState.Open);

    [Fact]
    public void Evaluate_SettingOff_IsExpired() =>
        RoomRules.Evaluate(Facts(offer: false), StartsAt).State.Should().Be(RoomState.Expired);

    [Fact]
    public void Evaluate_InPersonAppointment_IsExpired() =>
        RoomRules.Evaluate(Facts(modality: "presencial"), StartsAt).State.Should().Be(RoomState.Expired);

    [Fact]
    public void Evaluate_EndedRoom_IsExpired() =>
        RoomRules.Evaluate(Facts(endedAt: StartsAt.AddMinutes(10)), StartsAt.AddMinutes(20)).State.Should().Be(RoomState.Expired);

    [Fact]
    public void Evaluate_FiveFailedBirthDates_IsBlocked_EvenBeforeTheWindow()
    {
        // Arrange / Act
        var inWindow = RoomRules.Evaluate(Facts(failed: 5), StartsAt);
        var before = RoomRules.Evaluate(Facts(failed: 5), StartsAt.AddHours(-2));
        var four = RoomRules.Evaluate(Facts(failed: 4), StartsAt);

        // Assert
        inWindow.State.Should().Be(RoomState.Blocked);
        before.State.Should().Be(RoomState.Blocked);
        four.State.Should().Be(RoomState.Open);
    }

    [Fact]
    public void Evaluate_BlockedAndCancelled_IsExpired() =>
        RoomRules.Evaluate(Facts(status: "cancelled", failed: 5), StartsAt).State.Should().Be(RoomState.Expired);

    [Theory]
    [InlineData(RoomState.NotYetOpen, "not_yet_open")]
    [InlineData(RoomState.Open, "open")]
    [InlineData(RoomState.Expired, "expired")]
    [InlineData(RoomState.Blocked, "blocked")]
    public void ApiState_IsTheSnakeCaseName(RoomState state, string expected) => RoomRules.ApiState(state).Should().Be(expected);
}
