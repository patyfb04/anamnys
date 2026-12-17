using System.Data.Common;
using Anamnys.Server.Appointments;
using Anamnys.Server.Data;
using Anamnys.Server.Data.Entities;
using Anamnys.Server.Finance;
using Anamnys.Tests.Tiss;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Anamnys.Tests.Finance;

using Appointments = Anamnys.Server.Appointments.Appointments;

// design/specs/2026-12-15-session-finance-design.md §2, §3, §5 on a scratch database from the bootstrap script: the fill on
// entry through the appointment status change, leaving and re-entering finance, the single-session changes with their
// AppointmentHistory rows, and provider scoping. Now is Tuesday 2026-11-10, 12:00 in São Paulo; the sessions are three days earlier.
[Collection(SharedAppHostCollection.Name)]
public class FinanceServiceTests(SharedAppHostFixture fixture)
{
    private static readonly DateTimeOffset Now = TissScene.Now;
    private static readonly DateTimeOffset Session = Now.AddDays(-3);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<Guid> AddAppointmentAsync(TissScene s, string status, DateTimeOffset? startsAt = null) =>
        s.Db.AddAppointmentAsync(s.Provider, s.Patient, startsAt ?? Session, status, Ct);

    private static async Task SetStatusAsync(TissScene s, Guid id, string status, DateTimeOffset? now = null)
    {
        await using var db = s.CreateDbContext();
        var outcome = await Appointments.SetStatusAsync(db, s.Provider, id, new ChangeAppointmentStatusRequest(status, null), now ?? Now, Ct);
        outcome.Should().Be(AppointmentOutcome.Ok);
    }

    private static async Task<Guid> AttendedAsync(TissScene s, DateTimeOffset? startsAt = null)
    {
        var id = await AddAppointmentAsync(s, "scheduled", startsAt);
        await SetStatusAsync(s, id, "attended");
        return id;
    }

    private static async Task<Appointment> LoadAsync(TissScene s, Guid id)
    {
        await using var db = s.CreateDbContext();
        return await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == id, Ct);
    }

    private static async Task<List<AppointmentHistoryEntry>> FinanceHistoryAsync(TissScene s, Guid id)
    {
        await using var db = s.CreateDbContext();
        return await db.AppointmentHistory.AsNoTracking()
            .Where(h => h.AppointmentId == id && (h.Action == "price_changed" || h.Action == "payment_changed" || h.Action == "billing_type_changed"))
            .OrderBy(h => h.At).ThenBy(h => h.Action)
            .ToListAsync(Ct);
    }

    private static async Task<FinanceResult> UpdateAsync(
        TissScene s, Guid id, FinanceUpdate update, DateTimeOffset? now = null, Guid? provider = null)
    {
        await using var db = s.CreateDbContext();
        return await FinanceService.UpdateAsync(db, provider ?? s.Provider, id, update, now ?? Now, Ct);
    }

    private static async Task<FinanceResult> ChargeAsync(TissScene s, Guid id, bool charge, DateTimeOffset? now = null, Guid? provider = null)
    {
        await using var db = s.CreateDbContext();
        return await FinanceService.ChargeNoShowAsync(db, provider ?? s.Provider, id, charge, now ?? Now, Ct);
    }

    private static Task SetDefaultPriceAsync(TissScene s, int? cents) =>
        s.Db.ExecuteAsync("""UPDATE "Providers" SET "DefaultSessionPriceCents" = @c WHERE "Id" = @p""", Ct,
            ("c", (object?)cents ?? DBNull.Value), ("p", s.Provider));

    private static Task SetPatientPriceAsync(TissScene s, int? cents) =>
        s.Db.ExecuteAsync("""UPDATE "Patients" SET "SessionPriceCents" = @c WHERE "Id" = @p""", Ct,
            ("c", (object?)cents ?? DBNull.Value), ("p", s.Patient));

    private static FinanceUpdate Pay(string method = "pix", string paidOn = "2026-11-10") =>
        new(null, null, "paid", DateOnly.Parse(paidOn), method);

    // ---- Filling on entry, through the appointment status change ----

    [Fact]
    public async Task SetStatus_Attended_FillsParticularWithTheProviderDefaultAndPending()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await SetDefaultPriceAsync(s, 15000);

        // Act
        var id = await AttendedAsync(s);

        // Assert
        var a = await LoadAsync(s, id);
        (a.BillingType, a.PriceCentsSnapshot, a.PaymentStatus, a.PaidOn, a.PaymentMethod, a.ChargeNoShow)
            .Should().Be(("particular", 15000, "pending", null, null, false));
    }

    [Fact]
    public async Task SetStatus_Attended_PatientPriceWinsOverTheDefault()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await SetDefaultPriceAsync(s, 15000);
        await SetPatientPriceAsync(s, 20000);

        // Act
        var id = await AttendedAsync(s);

        // Assert
        (await LoadAsync(s, id)).PriceCentsSnapshot.Should().Be(20000);
    }

    [Fact]
    public async Task SetStatus_AttendedWithoutAnyPrice_IsSemValorAndPending()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);

        // Act
        var id = await AttendedAsync(s);

        // Assert
        var a = await LoadAsync(s, id);
        (a.BillingType, a.PriceCentsSnapshot, a.PaymentStatus).Should().Be(("particular", null, "pending"));
    }

    [Fact]
    public async Task SetStatus_AttendedWithAPlanWithoutEndDate_FillsConvenioWithoutPriceOrPayment()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await SetDefaultPriceAsync(s, 15000);
        await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);

        // Act
        var id = await AttendedAsync(s);

        // Assert
        var a = await LoadAsync(s, id);
        (a.BillingType, a.PriceCentsSnapshot, a.PaymentStatus).Should().Be(("convenio", null, null));
    }

    [Fact]
    public async Task SetStatus_AttendedWithAPlanEndingThatLocalDay_IsConvenio_AndWithOneEndedBefore_IsParticular()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var sessionDay = new DateOnly(2026, 11, 7);
        await s.Db.ExecuteAsync("""UPDATE "PatientPlans" SET "ValidUntil" = @d WHERE "Id" = @p""", Ct, ("d", sessionDay), ("p", plan));
        var endingThatDay = await AttendedAsync(s);
        await s.Db.ExecuteAsync("""UPDATE "PatientPlans" SET "ValidUntil" = @d WHERE "Id" = @p""", Ct, ("d", sessionDay.AddDays(-1)), ("p", plan));

        // Act
        var endedBefore = await AttendedAsync(s, Session.AddDays(1));

        // Assert
        (await LoadAsync(s, endingThatDay)).BillingType.Should().Be("convenio");
        (await LoadAsync(s, endedBefore)).BillingType.Should().Be("particular");
    }

    [Fact]
    public async Task SetStatus_AttendedWithAPlanOfAnotherPatientOrProvider_IsParticular()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await s.AddPlanAsync(s.OtherProvider, s.OtherPatient, s.OtherInsurer, true, Ct);

        // Act
        var id = await AttendedAsync(s);

        // Assert
        (await LoadAsync(s, id)).BillingType.Should().Be("particular");
    }

    [Fact]
    public async Task SetStatus_NoShow_DoesNotFillAnything()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await SetDefaultPriceAsync(s, 15000);
        var id = await AddAppointmentAsync(s, "scheduled");

        // Act
        await SetStatusAsync(s, id, "no_show");

        // Assert
        var a = await LoadAsync(s, id);
        (a.BillingType, a.PriceCentsSnapshot, a.PaymentStatus, a.ChargeNoShow).Should().Be((null, null, null, false));
    }

    [Fact]
    public async Task SetStatus_UndoAttendedAndAttendAgain_KeepsTheColumnsAndReusesThemWhateverTheDefaultBecame()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await SetDefaultPriceAsync(s, 15000);
        var id = await AttendedAsync(s);
        (await UpdateAsync(s, id, Pay())).Outcome.Should().Be(FinanceOutcome.Ok);

        // Act
        await SetStatusAsync(s, id, "scheduled");
        var undone = await LoadAsync(s, id);
        var whileUndone = await UpdateAsync(s, id, new FinanceUpdate(null, 1, null, null, null));
        await SetDefaultPriceAsync(s, 99000);
        await SetStatusAsync(s, id, "attended");
        var again = await LoadAsync(s, id);

        // Assert
        (undone.BillingType, undone.PriceCentsSnapshot, undone.PaymentStatus, undone.PaidOn, undone.PaymentMethod)
            .Should().Be(("particular", 15000, "paid", new DateOnly(2026, 11, 10), "pix"));
        SessionFinance.IsBillable(undone).Should().BeFalse();
        whileUndone.Outcome.Should().Be(FinanceOutcome.NotBillable);
        (again.BillingType, again.PriceCentsSnapshot, again.PaymentStatus, again.PaidOn, again.PaymentMethod)
            .Should().Be(("particular", 15000, "paid", new DateOnly(2026, 11, 10), "pix"));
        SessionFinance.IsBillable(again).Should().BeTrue();
    }

    // ---- Cobrar falta / Não cobrar ----

    [Fact]
    public async Task ChargeNoShow_OnANoShow_FillsParticularPendingEvenWithAPlan_AndMakesItBillable()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await SetDefaultPriceAsync(s, 15000);
        await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var id = await AddAppointmentAsync(s, "no_show");

        // Act
        var result = await ChargeAsync(s, id, true);

        // Assert
        result.Outcome.Should().Be(FinanceOutcome.Ok);
        var a = await LoadAsync(s, id);
        (a.BillingType, a.PriceCentsSnapshot, a.PaymentStatus, a.ChargeNoShow).Should().Be(("particular", 15000, "pending", true));
        SessionFinance.IsBillable(a).Should().BeTrue();
        result.Finance.Should().Be(new AppointmentFinance(id, "particular", 15000, "pending", null, null, true, null));
        var row = (await FinanceHistoryAsync(s, id)).Should().ContainSingle().Subject;
        (row.ActorType, row.Action, row.FromPayment, row.ToPayment, row.Detail, row.At).Should()
            .Be(("provider", "payment_changed", null, "pending", "no_show_charged", Now));
    }

    [Fact]
    public async Task ChargeNoShow_Twice_WritesOneHistoryRow()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var id = await AddAppointmentAsync(s, "no_show");

        // Act
        await ChargeAsync(s, id, true);
        var second = await ChargeAsync(s, id, true, Now.AddMinutes(1));

        // Assert
        second.Outcome.Should().Be(FinanceOutcome.Ok);
        (await FinanceHistoryAsync(s, id)).Should().ContainSingle();
    }

    [Fact]
    public async Task ChargeNoShow_NaoCobrar_KeepsTheOtherColumnsAndDropsOutOfFinance()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await SetDefaultPriceAsync(s, 15000);
        var id = await AddAppointmentAsync(s, "no_show");
        await ChargeAsync(s, id, true);

        // Act
        var result = await ChargeAsync(s, id, false, Now.AddMinutes(1));

        // Assert
        result.Outcome.Should().Be(FinanceOutcome.Ok);
        var a = await LoadAsync(s, id);
        (a.BillingType, a.PriceCentsSnapshot, a.PaymentStatus, a.ChargeNoShow).Should().Be(("particular", 15000, "pending", false));
        SessionFinance.IsBillable(a).Should().BeFalse();
        var rows = await FinanceHistoryAsync(s, id);
        rows.Select(r => (r.Action, r.FromPayment, r.ToPayment, r.Detail)).Should().Equal(
            ("payment_changed", null, "pending", "no_show_charged"), ("payment_changed", "pending", null, "no_show_waived"));
    }

    [Fact]
    public async Task ChargeNoShow_NaoCobrarAfterItWasPaid_IsRefusedWithAFieldError()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await SetDefaultPriceAsync(s, 15000);
        var id = await AddAppointmentAsync(s, "no_show");
        await ChargeAsync(s, id, true);
        (await UpdateAsync(s, id, Pay(), Now.AddMinutes(1))).Outcome.Should().Be(FinanceOutcome.Ok);

        // Act
        var result = await ChargeAsync(s, id, false, Now.AddMinutes(2));

        // Assert
        result.Outcome.Should().Be(FinanceOutcome.Invalid);
        result.Errors.Should().ContainKey("charge");
        (await LoadAsync(s, id)).ChargeNoShow.Should().BeTrue();
    }

    [Fact]
    public async Task ChargeNoShow_OnANoShowThatWasConvenio_BecomesParticularAndRecordsTheTypeChange()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await SetDefaultPriceAsync(s, 15000);
        await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var id = await AttendedAsync(s);
        await SetStatusAsync(s, id, "scheduled", Now.AddMinutes(1));
        await SetStatusAsync(s, id, "no_show", Now.AddMinutes(2));

        // Act
        var result = await ChargeAsync(s, id, true, Now.AddMinutes(3));

        // Assert
        result.Outcome.Should().Be(FinanceOutcome.Ok);
        var a = await LoadAsync(s, id);
        (a.BillingType, a.PriceCentsSnapshot, a.PaymentStatus, a.ChargeNoShow).Should().Be(("particular", 15000, "pending", true));
        (await FinanceHistoryAsync(s, id)).Select(r => (r.Action, r.Detail)).Should().BeEquivalentTo(
            [("billing_type_changed", "convenio→particular"), ("payment_changed", "no_show_charged")]);
    }

    [Fact]
    public async Task ChargeNoShow_OnAnAttendedAppointment_IsNotBillable()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var id = await AttendedAsync(s);

        // Act
        var result = await ChargeAsync(s, id, true);

        // Assert
        result.Outcome.Should().Be(FinanceOutcome.NotBillable);
        (await LoadAsync(s, id)).ChargeNoShow.Should().BeFalse();
    }

    // ---- Single-session changes ----

    [Fact]
    public async Task Update_Price_WritesPriceChangedWithFromAndToCents()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await SetDefaultPriceAsync(s, 15000);
        var id = await AttendedAsync(s);

        // Act
        var result = await UpdateAsync(s, id, new FinanceUpdate(null, 20000, null, null, null));

        // Assert
        result.Outcome.Should().Be(FinanceOutcome.Ok);
        result.Finance!.PriceCents.Should().Be(20000);
        (await LoadAsync(s, id)).PriceCentsSnapshot.Should().Be(20000);
        var row = (await FinanceHistoryAsync(s, id)).Should().ContainSingle().Subject;
        (row.ProviderId, row.PatientId, row.ActorType, row.Action, row.FromPriceCents, row.ToPriceCents, row.ToStartsAt, row.At)
            .Should().Be((s.Provider, s.Patient, "provider", "price_changed", 15000, 20000, Session, Now));
    }

    [Fact]
    public async Task Update_SamePrice_WritesNoHistoryRow()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await SetDefaultPriceAsync(s, 15000);
        var id = await AttendedAsync(s);

        // Act
        var result = await UpdateAsync(s, id, new FinanceUpdate(null, 15000, null, null, null));

        // Assert
        result.Outcome.Should().Be(FinanceOutcome.Ok);
        (await FinanceHistoryAsync(s, id)).Should().BeEmpty();
    }

    [Fact]
    public async Task Update_PriceOnASessionWithoutValue_RecordsFromNull()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var id = await AttendedAsync(s);

        // Act
        await UpdateAsync(s, id, new FinanceUpdate(null, 12050, null, null, null));

        // Assert
        var row = (await FinanceHistoryAsync(s, id)).Should().ContainSingle().Subject;
        (row.FromPriceCents, row.ToPriceCents).Should().Be((null, 12050));
    }

    [Fact]
    public async Task Update_MarkPaid_WritesPaymentChangedWithMethodAndDate()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await SetDefaultPriceAsync(s, 15000);
        var id = await AttendedAsync(s);

        // Act
        var result = await UpdateAsync(s, id, Pay());

        // Assert
        result.Outcome.Should().Be(FinanceOutcome.Ok);
        var a = await LoadAsync(s, id);
        (a.PaymentStatus, a.PaidOn, a.PaymentMethod).Should().Be(("paid", new DateOnly(2026, 11, 10), "pix"));
        var row = (await FinanceHistoryAsync(s, id)).Should().ContainSingle().Subject;
        (row.Action, row.FromPayment, row.ToPayment, row.Detail, row.FromPriceCents, row.ToPriceCents)
            .Should().Be(("payment_changed", "pending", "paid", "pix 2026-11-10", 15000, 15000));
    }

    [Fact]
    public async Task Update_PaidWithoutDateOrMethod_IsInvalidAndWritesNothing()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await SetDefaultPriceAsync(s, 15000);
        var id = await AttendedAsync(s);

        // Act
        var result = await UpdateAsync(s, id, new FinanceUpdate(null, null, "paid", null, null));

        // Assert
        result.Outcome.Should().Be(FinanceOutcome.Invalid);
        result.Errors!.Keys.Should().BeEquivalentTo("paidOn", "paymentMethod");
        (await LoadAsync(s, id)).PaymentStatus.Should().Be("pending");
        (await FinanceHistoryAsync(s, id)).Should().BeEmpty();
    }

    [Fact]
    public async Task Update_PaidWithoutAPrice_IsInvalidOnPriceCents_UnlessThePriceComesInTheSameCall()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var id = await AttendedAsync(s);

        // Act
        var refused = await UpdateAsync(s, id, Pay());
        var afterRefusal = await LoadAsync(s, id);
        var accepted = await UpdateAsync(s, id, Pay() with { PriceCents = 12000 });

        // Assert
        refused.Outcome.Should().Be(FinanceOutcome.Invalid);
        refused.Errors!.Keys.Should().BeEquivalentTo("priceCents");
        refused.Errors["priceCents"].Should().Equal("Informe o valor da sessão antes de marcar como paga.");
        (afterRefusal.PriceCentsSnapshot, afterRefusal.PaymentStatus).Should().Be(((int?)null, "pending"));
        accepted.Outcome.Should().Be(FinanceOutcome.Ok);
        (await LoadAsync(s, id)).PriceCentsSnapshot.Should().Be(12000);
    }

    [Theory]
    [InlineData("2026-11-11", true)]
    [InlineData("2000-01-01", true)]
    [InlineData("2026-11-12", false)]
    [InlineData("1999-12-31", false)]
    public async Task Update_PaidOn_MustBeFromYear2000UntilTomorrowInThePracticeZone(string paidOn, bool accepted)
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await SetDefaultPriceAsync(s, 15000);
        var id = await AttendedAsync(s);

        // Act
        var result = await UpdateAsync(s, id, Pay(paidOn: paidOn));

        // Assert
        result.Outcome.Should().Be(accepted ? FinanceOutcome.Ok : FinanceOutcome.Invalid);
        if (!accepted)
        {
            result.Errors!.Keys.Should().BeEquivalentTo("paidOn");
            (await LoadAsync(s, id)).PaymentStatus.Should().Be("pending");
        }
    }

    [Fact]
    public async Task Update_ExemptAndBackToPending_ClearsThePaymentDetailsAndWritesEachChange()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await SetDefaultPriceAsync(s, 15000);
        var id = await AttendedAsync(s);
        await UpdateAsync(s, id, Pay(), Now);

        // Act
        var exempt = await UpdateAsync(s, id, new FinanceUpdate(null, null, "exempt", null, null), Now.AddMinutes(1));
        var exemptRow = await LoadAsync(s, id);
        var pending = await UpdateAsync(s, id, new FinanceUpdate(null, null, "pending", null, null), Now.AddMinutes(2));
        var pendingRow = await LoadAsync(s, id);

        // Assert
        exempt.Outcome.Should().Be(FinanceOutcome.Ok);
        pending.Outcome.Should().Be(FinanceOutcome.Ok);
        (exemptRow.PaymentStatus, exemptRow.PaidOn, exemptRow.PaymentMethod).Should().Be(("exempt", null, null));
        (pendingRow.PaymentStatus, pendingRow.PaidOn, pendingRow.PaymentMethod).Should().Be(("pending", null, null));
        (await FinanceHistoryAsync(s, id)).Select(r => (r.FromPayment, r.ToPayment, r.Detail)).Should().Equal(
            ("pending", "paid", "pix 2026-11-10"), ("paid", "exempt", null), ("exempt", "pending", null));
    }

    [Fact]
    public async Task Update_AlreadyPaid_OnlyTheMethod_KeepsTheDateAndWritesPaymentChanged()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await SetDefaultPriceAsync(s, 15000);
        var id = await AttendedAsync(s);
        await UpdateAsync(s, id, Pay(), Now);

        // Act
        var result = await UpdateAsync(s, id, new FinanceUpdate(null, null, null, null, "card"), Now.AddMinutes(1));

        // Assert
        result.Outcome.Should().Be(FinanceOutcome.Ok);
        var a = await LoadAsync(s, id);
        (a.PaymentStatus, a.PaidOn, a.PaymentMethod).Should().Be(("paid", new DateOnly(2026, 11, 10), "card"));
        (await FinanceHistoryAsync(s, id)).Last().Detail.Should().Be("card 2026-11-10");
    }

    [Fact]
    public async Task Update_SwitchToConvenio_ClearsPriceAndPayment_AndSwitchingBackFillsPriceAndPending()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await SetDefaultPriceAsync(s, 15000);
        var id = await AttendedAsync(s);
        await UpdateAsync(s, id, Pay(), Now);

        // Act
        var toConvenio = await UpdateAsync(s, id, new FinanceUpdate("convenio", null, null, null, null), Now.AddMinutes(1));
        var convenio = await LoadAsync(s, id);
        await SetDefaultPriceAsync(s, 17000);
        var back = await UpdateAsync(s, id, new FinanceUpdate("particular", null, null, null, null), Now.AddMinutes(2));
        var particular = await LoadAsync(s, id);

        // Assert
        toConvenio.Outcome.Should().Be(FinanceOutcome.Ok);
        (convenio.BillingType, convenio.PriceCentsSnapshot, convenio.PaymentStatus, convenio.PaidOn, convenio.PaymentMethod)
            .Should().Be(("convenio", null, null, null, null));
        back.Outcome.Should().Be(FinanceOutcome.Ok);
        (particular.BillingType, particular.PriceCentsSnapshot, particular.PaymentStatus, particular.PaidOn, particular.PaymentMethod)
            .Should().Be(("particular", 17000, "pending", null, null));
        (await FinanceHistoryAsync(s, id)).Where(r => r.Action == "billing_type_changed")
            .Select(r => (r.Detail, r.FromPriceCents, r.ToPriceCents, r.FromPayment, r.ToPayment)).Should().Equal(
                ("particular→convenio", 15000, null, "paid", null), ("convenio→particular", null, 17000, null, "pending"));
    }

    [Fact]
    public async Task Update_SwitchToParticularAndPaidInOneCall_WritesTheTypeAndThePaymentRows()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await SetDefaultPriceAsync(s, 15000);
        await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var id = await AttendedAsync(s);

        // Act
        var result = await UpdateAsync(s, id, new FinanceUpdate("particular", 18000, "paid", new DateOnly(2026, 11, 8), "cash"));

        // Assert
        result.Outcome.Should().Be(FinanceOutcome.Ok);
        var a = await LoadAsync(s, id);
        (a.BillingType, a.PriceCentsSnapshot, a.PaymentStatus, a.PaidOn, a.PaymentMethod)
            .Should().Be(("particular", 18000, "paid", new DateOnly(2026, 11, 8), "cash"));
        (await FinanceHistoryAsync(s, id)).Select(r => r.Action).Should().BeEquivalentTo("billing_type_changed", "price_changed", "payment_changed");
    }

    [Fact]
    public async Task Update_PriceOrPaymentOnAConvenioSession_IsInvalid()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var id = await AttendedAsync(s);

        // Act
        var price = await UpdateAsync(s, id, new FinanceUpdate(null, 100, null, null, null));
        var payment = await UpdateAsync(s, id, Pay());

        // Assert
        price.Errors!.Keys.Should().BeEquivalentTo("priceCents");
        payment.Errors!.Keys.Should().BeEquivalentTo("paymentStatus");
        (await FinanceHistoryAsync(s, id)).Should().BeEmpty();
    }

    [Fact]
    public async Task Update_ChargedNoShowToConvenio_IsInvalid()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var id = await AddAppointmentAsync(s, "no_show");
        await ChargeAsync(s, id, true);

        // Act
        var result = await UpdateAsync(s, id, new FinanceUpdate("convenio", null, null, null, null));

        // Assert
        result.Errors!.Keys.Should().BeEquivalentTo("billingType");
    }

    [Fact]
    public async Task Update_UnknownValuesAndNegativePrice_AreInvalidWithAFieldEach()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var id = await AttendedAsync(s);

        // Act
        var result = await UpdateAsync(s, id, new FinanceUpdate("plano", -1, "quitado", null, "boleto"));

        // Assert
        result.Outcome.Should().Be(FinanceOutcome.Invalid);
        result.Errors!.Keys.Should().BeEquivalentTo("billingType", "priceCents", "paymentStatus", "paymentMethod");
    }

    [Fact]
    public async Task Update_DateOrMethodWithoutPaid_IsInvalid()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var id = await AttendedAsync(s);

        // Act
        var result = await UpdateAsync(s, id, new FinanceUpdate(null, null, "exempt", new DateOnly(2026, 11, 8), "pix"));

        // Assert
        result.Errors!.Keys.Should().BeEquivalentTo("paidOn", "paymentMethod");
    }

    [Fact]
    public async Task Update_ASessionAttendedBeforeFinanceExisted_FillsItsColumnsFirst()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await SetDefaultPriceAsync(s, 15000);
        var id = await AddAppointmentAsync(s, "attended");

        // Act
        var result = await UpdateAsync(s, id, Pay());

        // Assert
        result.Outcome.Should().Be(FinanceOutcome.Ok);
        var a = await LoadAsync(s, id);
        (a.BillingType, a.PriceCentsSnapshot, a.PaymentStatus).Should().Be(("particular", 15000, "paid"));
    }

    [Theory]
    [InlineData("scheduled")]
    [InlineData("confirmed")]
    [InlineData("cancelled")]
    [InlineData("no_show")]
    public async Task Update_NotBillableAppointment_IsNotBillable(string status)
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var id = await AddAppointmentAsync(s, status);

        // Act
        var result = await UpdateAsync(s, id, Pay());

        // Assert
        result.Outcome.Should().Be(FinanceOutcome.NotBillable);
        (await FinanceHistoryAsync(s, id)).Should().BeEmpty();
    }

    [Fact]
    public async Task UpdateAndCharge_ArchivedPatient_AreRefusedWithoutChanges()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var attended = await AttendedAsync(s);
        var noShow = await AddAppointmentAsync(s, "no_show", Session.AddDays(1));
        await s.Db.ExecuteAsync("""UPDATE "Patients" SET "ArchivedAt" = now() WHERE "Id" = @p""", Ct, ("p", s.Patient));

        // Act
        var update = await UpdateAsync(s, attended, Pay());
        var charge = await ChargeAsync(s, noShow, true);

        // Assert
        update.Outcome.Should().Be(FinanceOutcome.Archived);
        charge.Outcome.Should().Be(FinanceOutcome.Archived);
        (await LoadAsync(s, attended)).PaymentStatus.Should().Be("pending");
        (await LoadAsync(s, noShow)).ChargeNoShow.Should().BeFalse();
        (await FinanceHistoryAsync(s, attended)).Should().BeEmpty();
    }

    [Fact]
    public async Task UpdateAndCharge_AnotherProvidersAppointment_AreNotFound()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var attended = await AttendedAsync(s);
        var noShow = await AddAppointmentAsync(s, "no_show", Session.AddDays(1));

        // Act
        var update = await UpdateAsync(s, attended, Pay(), provider: s.OtherProvider);
        var charge = await ChargeAsync(s, noShow, true, provider: s.OtherProvider);
        var missing = await UpdateAsync(s, Guid.NewGuid(), Pay());

        // Assert
        update.Outcome.Should().Be(FinanceOutcome.NotFound);
        charge.Outcome.Should().Be(FinanceOutcome.NotFound);
        missing.Outcome.Should().Be(FinanceOutcome.NotFound);
        (await LoadAsync(s, attended)).PaymentStatus.Should().Be("pending");
    }

    // ---- Guides of convenio sessions ----

    [Fact]
    public async Task MatchGuides_ManyAppointmentsOfSeveralPatients_UsesOneGuideQueryAndMatchesBySessionThenDate()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var second = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);
        var secondPlan = await s.AddPlanAsync(s.Provider, second, s.Insurer, true, Ct);
        var bySession = await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Session, "attended", Ct);
        var byDate = await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Session.AddDays(1), "attended", Ct);
        var noGuide = await s.Db.AddAppointmentAsync(s.Provider, second, Session.AddDays(2), "attended", Ct);
        var session = await s.Db.AddSessionAsync(s.Provider, s.Patient, Session, Ct);
        await s.Db.ExecuteAsync("""UPDATE "Appointments" SET "SessionId" = @s WHERE "Id" = @a""", Ct, ("s", session), ("a", bySession));
        var sessionGuide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, serviceDate: new DateOnly(2026, 11, 1), number: "1");
        await s.Db.ExecuteAsync("""UPDATE "TissGuides" SET "SessionId" = @s WHERE "Id" = @g""", Ct, ("s", session), ("g", sessionGuide));
        var dateGuide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: "paid", serviceDate: new DateOnly(2026, 11, 8), number: "2");
        await s.AddGuideAsync(s.Provider, second, secondPlan, s.Insurer, Ct, serviceDate: new DateOnly(2026, 11, 20), number: "3");
        var counter = new GuideQueryCounter();
        await using var plain = s.CreateDbContext();
        await using var db = new AnamnysDbContext(new DbContextOptionsBuilder<AnamnysDbContext>()
            .UseNpgsql(plain.Database.GetConnectionString()).AddInterceptors(counter).Options);
        var appointments = await db.Appointments.AsNoTracking().Where(a => a.ProviderId == s.Provider).ToListAsync(Ct);

        // Act
        var matches = await FinanceService.MatchGuidesAsync(db, s.Provider, appointments, Ct);

        // Assert
        counter.Count.Should().Be(1);
        matches.Should().HaveCount(3);
        matches[bySession]!.Id.Should().Be(sessionGuide);
        matches[byDate]!.Id.Should().Be(dateGuide);
        matches[noGuide].Should().BeNull();
    }

    private sealed class GuideQueryCounter : DbCommandInterceptor
    {
        public int Count { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("\"TissGuides\""))
            {
                Count++;
            }
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
