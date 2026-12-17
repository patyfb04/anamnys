using Anamnys.Server.Availability;
using Anamnys.Server.Data.Entities;
using Anamnys.Server.Finance;
using FluentAssertions;

namespace Anamnys.Tests.Finance;

// design/specs/2026-12-15-session-finance-design.md §2. Pure: no database.
public class SessionFinanceTests
{
    private static readonly Guid Provider = Guid.NewGuid();
    private static readonly Guid Patient = Guid.NewGuid();
    private static readonly TimeZoneInfo Zone = AvailabilityTime.Provider;
    // 2026-12-15 15:00 in São Paulo (UTC-3).
    private static readonly DateTimeOffset StartsAt = new(2026, 12, 15, 18, 0, 0, TimeSpan.Zero);

    private static Appointment Appointment(string status, string? billingType = null, bool chargeNoShow = false, Guid? sessionId = null) =>
        new()
        {
            Id = Guid.NewGuid(), ProviderId = Provider, PatientId = Patient, Status = status, BillingType = billingType,
            ChargeNoShow = chargeNoShow, StartsAt = StartsAt, EndsAt = StartsAt.AddMinutes(50), SessionId = sessionId,
        };

    private static TissGuide Guide(DateOnly serviceDate, Guid? sessionId = null, Guid? provider = null, Guid? patient = null, string status = "draft") =>
        new()
        {
            Id = Guid.NewGuid(), ProviderId = provider ?? Provider, PatientId = patient ?? Patient, SessionId = sessionId,
            ServiceDate = serviceDate, Status = status, CreatedAt = StartsAt,
        };

    [Fact]
    public void IsBillable_Attended_IsTrue()
    {
        // Arrange
        var a = Appointment("attended");

        // Act
        var billable = SessionFinance.IsBillable(a);

        // Assert
        billable.Should().BeTrue();
    }

    [Fact]
    public void IsBillable_NoShowChargedAsParticular_IsTrue()
    {
        // Arrange
        var a = Appointment("no_show", "particular", chargeNoShow: true);

        // Act
        var billable = SessionFinance.IsBillable(a);

        // Assert
        billable.Should().BeTrue();
    }

    [Theory]
    [InlineData("no_show", null, true)]
    [InlineData("no_show", "convenio", true)]
    [InlineData("no_show", "particular", false)]
    [InlineData("cancelled", "particular", true)]
    [InlineData("scheduled", "particular", true)]
    [InlineData("confirmed", "particular", false)]
    public void IsBillable_OtherCases_IsFalse(string status, string? billingType, bool chargeNoShow)
    {
        // Arrange
        var a = Appointment(status, billingType, chargeNoShow);

        // Act
        var billable = SessionFinance.IsBillable(a);

        // Assert
        billable.Should().BeFalse();
    }

    [Fact]
    public void FillOnEntry_PatientPriceAndDefault_PatientPriceWins()
    {
        // Arrange
        var a = Appointment("attended");

        // Act
        SessionFinance.FillOnEntry(a, 18000, 15000, hasActivePlan: false);

        // Assert
        (a.BillingType, a.PriceCentsSnapshot, a.PaymentStatus).Should().Be(("particular", 18000, "pending"));
    }

    [Fact]
    public void FillOnEntry_NoPatientPrice_UsesTheProviderDefault()
    {
        // Arrange
        var a = Appointment("attended");

        // Act
        SessionFinance.FillOnEntry(a, null, 15000, hasActivePlan: false);

        // Assert
        (a.BillingType, a.PriceCentsSnapshot, a.PaymentStatus).Should().Be(("particular", 15000, "pending"));
    }

    [Fact]
    public void FillOnEntry_NoPriceAtAll_IsSemValorAndPending()
    {
        // Arrange
        var a = Appointment("attended");

        // Act
        SessionFinance.FillOnEntry(a, null, null, hasActivePlan: false);

        // Assert
        (a.BillingType, a.PriceCentsSnapshot, a.PaymentStatus).Should().Be(("particular", null, "pending"));
    }

    [Fact]
    public void FillOnEntry_ActivePlan_IsConvenioWithoutPriceOrPayment()
    {
        // Arrange
        var a = Appointment("attended");

        // Act
        SessionFinance.FillOnEntry(a, 18000, 15000, hasActivePlan: true);

        // Assert
        (a.BillingType, a.PriceCentsSnapshot, a.PaymentStatus, a.PaidOn, a.PaymentMethod).Should().Be(("convenio", null, null, null, null));
    }

    [Fact]
    public void FillOnEntry_NoShowWithActivePlan_IsAlwaysParticular()
    {
        // Arrange
        var a = Appointment("no_show", chargeNoShow: true);

        // Act
        SessionFinance.FillOnEntry(a, null, 15000, hasActivePlan: true);

        // Assert
        (a.BillingType, a.PriceCentsSnapshot, a.PaymentStatus).Should().Be(("particular", 15000, "pending"));
    }

    [Fact]
    public void FillOnEntry_AlreadyFilled_LeavesEverythingUntouched()
    {
        // Arrange
        var a = Appointment("attended", "particular");
        a.PriceCentsSnapshot = 9000;
        a.PaymentStatus = "paid";
        a.PaidOn = new DateOnly(2026, 12, 1);
        a.PaymentMethod = "pix";

        // Act
        SessionFinance.FillOnEntry(a, 18000, 15000, hasActivePlan: true);

        // Assert
        (a.BillingType, a.PriceCentsSnapshot, a.PaymentStatus, a.PaidOn, a.PaymentMethod)
            .Should().Be(("particular", 9000, "paid", new DateOnly(2026, 12, 1), "pix"));
    }

    [Fact]
    public void MatchGuide_SameSessionId_ReturnsThatGuide_EvenOnAnotherDate()
    {
        // Arrange
        var session = Guid.NewGuid();
        var a = Appointment("attended", "convenio", sessionId: session);
        var bySession = Guide(new DateOnly(2026, 12, 20), session);
        var byDate = Guide(new DateOnly(2026, 12, 15));

        // Act
        var match = SessionFinance.MatchGuide(a, [byDate, bySession], Zone);

        // Assert
        match.Should().BeSameAs(bySession);
    }

    [Fact]
    public void MatchGuide_NoSessionMatch_FallsBackToTheLocalServiceDate()
    {
        // Arrange
        var a = Appointment("attended", "convenio", sessionId: Guid.NewGuid());
        var other = Guide(new DateOnly(2026, 12, 14), Guid.NewGuid());
        var byDate = Guide(new DateOnly(2026, 12, 15));

        // Act
        var match = SessionFinance.MatchGuide(a, [other, byDate], Zone);

        // Assert
        match.Should().BeSameAs(byDate);
    }

    [Fact]
    public void MatchGuide_OnlyAGuideOfAnotherSessionOnTheSameDate_IsNull()
    {
        // Arrange
        var a = Appointment("attended", "convenio", sessionId: Guid.NewGuid());
        var ofAnotherSession = Guide(new DateOnly(2026, 12, 15), Guid.NewGuid());

        // Act
        var match = SessionFinance.MatchGuide(a, [ofAnotherSession], Zone);

        // Assert
        match.Should().BeNull();
    }

    [Fact]
    public void MatchGuide_LateEveningLocalTime_UsesTheLocalDateNotTheUtcDate()
    {
        // Arrange
        var a = Appointment("attended", "convenio");
        a.StartsAt = new DateTimeOffset(2026, 12, 16, 1, 30, 0, TimeSpan.Zero);
        var local = Guide(new DateOnly(2026, 12, 15));
        var utc = Guide(new DateOnly(2026, 12, 16));

        // Act
        var match = SessionFinance.MatchGuide(a, [utc, local], Zone);

        // Assert
        match.Should().BeSameAs(local);
    }

    [Fact]
    public void MatchGuide_NoGuideOfTheDay_IsNull()
    {
        // Arrange
        var a = Appointment("attended", "convenio");

        // Act
        var match = SessionFinance.MatchGuide(a, [Guide(new DateOnly(2026, 12, 14))], Zone);

        // Assert
        match.Should().BeNull();
    }

    [Fact]
    public void MatchGuide_GuideOfAnotherProviderOrPatient_IsIgnored()
    {
        // Arrange
        var session = Guid.NewGuid();
        var a = Appointment("attended", "convenio", sessionId: session);
        var foreignProvider = Guide(new DateOnly(2026, 12, 15), session, provider: Guid.NewGuid());
        var foreignPatient = Guide(new DateOnly(2026, 12, 15), session, patient: Guid.NewGuid());

        // Act
        var match = SessionFinance.MatchGuide(a, [foreignProvider, foreignPatient], Zone);

        // Assert
        match.Should().BeNull();
    }

    [Fact]
    public void GuideCents_UnitValueTimesQuantity_InCents()
    {
        // Arrange
        var g = Guide(new DateOnly(2026, 12, 15));
        g.UnitValue = 12.5m;
        g.Quantity = 2;

        // Act
        var cents = SessionFinance.GuideCents(g);

        // Assert
        cents.Should().Be(2500);
    }

    [Fact]
    public void GuideCents_LargestTissValueTimesLargestQuantity_DoesNotOverflow()
    {
        // Arrange
        var g = Guide(new DateOnly(2026, 12, 15));
        g.UnitValue = 99_999_999.99m;
        g.Quantity = 99;

        // Act
        var cents = SessionFinance.GuideCents(g);

        // Assert
        cents.Should().Be(989_999_999_901L);
    }

    [Fact]
    public void GuideCents_HalfCent_RoundsAwayFromZero()
    {
        // Arrange
        var g = Guide(new DateOnly(2026, 12, 15));
        g.UnitValue = 33.335m;
        g.Quantity = 1;

        // Act
        var cents = SessionFinance.GuideCents(g);

        // Assert
        cents.Should().Be(3334);
    }

    [Fact]
    public void GuideCents_WithoutUnitValue_IsNull()
    {
        // Arrange
        var g = Guide(new DateOnly(2026, 12, 15));
        g.UnitValue = null;

        // Act
        var cents = SessionFinance.GuideCents(g);

        // Assert
        cents.Should().BeNull();
    }
}
