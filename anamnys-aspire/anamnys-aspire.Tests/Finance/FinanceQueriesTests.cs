using Anamnys.Server.Finance;
using Anamnys.Tests.Tiss;
using FluentAssertions;

namespace Anamnys.Tests.Finance;

using static FinanceSeed;

// design/specs/2026-12-15-session-finance-design.md §3 on a scratch database: the month in the practice zone, received by payment
// date, pending grouped by patient, open convenio sessions, the patient filter and the provider scope.
[Collection(SharedAppHostCollection.Name)]
public class FinanceQueriesTests(SharedAppHostFixture fixture)
{
    private static readonly DateOnly November = new(2026, 11, 1);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<FinanceMonth> MonthAsync(TissScene s, Guid? patientId = null, Guid? provider = null, DateOnly? month = null)
    {
        await using var db = s.CreateDbContext();
        return await FinanceQueries.GetAsync(db, provider ?? s.Provider, month ?? November, patientId, Ct);
    }

    [Theory]
    [InlineData("2026-12", 2026, 12)]
    [InlineData("2026-01", 2026, 1)]
    public void ParseMonth_AcceptsYyyyMm(string text, int year, int month) =>
        FinanceQueries.ParseMonth(text).Should().Be(new DateOnly(year, month, 1));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2026-13")]
    [InlineData("2026-00")]
    [InlineData("2026-1")]
    [InlineData("26-11")]
    [InlineData("2026-11-01")]
    [InlineData("novembro")]
    [InlineData("\u0662\u0660\u0662\u0666-11")]
    [InlineData("0000-01")]
    [InlineData("9999-12")]
    [InlineData("1999-12")]
    [InlineData("2101-01")]
    public void ParseMonth_RejectsAnythingElse(string? text) => FinanceQueries.ParseMonth(text).Should().BeNull();

    [Fact]
    public async Task Month_BoundariesFollowThePracticeZone()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var lastNight = await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 30, 23, 10), ct: Ct);
        var firstMinutes = await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 1, 0, 5), ct: Ct);
        var nextMonth = await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 12, 1, 0, 5), ct: Ct);
        var previousMonth = await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 10, 31, 22, 55), ct: Ct);

        // Act
        var month = await MonthAsync(s);

        // Assert: the lists hold every open session, the month's total only the two dated in November
        month.Month.Should().Be("2026-11");
        month.Pending.Single().Sessions.Select(x => x.AppointmentId).Should().Equal(previousMonth, firstMinutes, lastNight, nextMonth);
        month.Totals.PendingCents.Should().Be(30000);
        month.Totals.PendingAllCents.Should().Be(60000);
    }

    [Fact]
    public async Task Pending_ASessionOfAnEarlierMonth_IsListedAndInTheAllTotal_ButNotInTheMonthsPendingCents()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var old = await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 9, 14), priceCents: 12000, ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 14), priceCents: 8000, ct: Ct);
        var oldPaid = await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 9, 15), paymentStatus: "paid", priceCents: 5000, paidOn: new DateOnly(2026, 9, 20), method: "pix", ct: Ct);

        // Act
        var month = await MonthAsync(s);

        // Assert
        var sessions = month.Pending.Single().Sessions;
        sessions.Select(x => x.AppointmentId).Should().Contain(old).And.NotContain(oldPaid);
        month.Pending.Single().TotalCents.Should().Be(20000);
        month.Totals.PendingCents.Should().Be(8000);
        month.Totals.PendingAllCents.Should().Be(20000);
    }

    [Fact]
    public async Task ConvenioOpen_ASessionOfAnEarlierMonth_IsListedButCountedOnlyInItsOwnMonth()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var old = await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 10, 6), billingType: "convenio", priceCents: null, paymentStatus: null, ct: Ct);
        var current = await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 10), billingType: "convenio", priceCents: null, paymentStatus: null, ct: Ct);
        await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: "submitted", serviceDate: new DateOnly(2026, 10, 6), value: 90m);
        await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: "submitted", serviceDate: new DateOnly(2026, 11, 10), value: 150m);

        // Act
        var november = await MonthAsync(s);
        var october = await MonthAsync(s, month: new DateOnly(2026, 10, 1));

        // Assert
        november.ConvenioOpen.Select(c => c.AppointmentId).Should().Equal(old, current);
        november.Totals.ConvenioOpenCount.Should().Be(1);
        november.Totals.ConvenioOpenCents.Should().Be(15000);
        october.ConvenioOpen.Select(c => c.AppointmentId).Should().Equal(old, current);
        october.Totals.ConvenioOpenCount.Should().Be(1);
        october.Totals.ConvenioOpenCents.Should().Be(9000);
    }

    [Fact]
    public async Task Received_CountsByPaidOn_NotBySessionDate()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 10, 20), paymentStatus: "paid", priceCents: 10000, paidOn: new DateOnly(2026, 11, 2), method: "pix", ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 20), paymentStatus: "paid", priceCents: 20000, paidOn: new DateOnly(2026, 11, 30), method: "cash", ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 21), paymentStatus: "paid", priceCents: 40000, paidOn: new DateOnly(2026, 12, 1), method: "card", ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 22), paymentStatus: "paid", priceCents: 80000, paidOn: new DateOnly(2026, 10, 31), method: "pix", ct: Ct);

        // Act
        var month = await MonthAsync(s);

        // Assert
        month.Totals.ReceivedCents.Should().Be(30000);
        month.Totals.PendingCents.Should().Be(0);
        month.Pending.Should().BeEmpty();
    }

    private static async Task<FinanceSettled> SettledAsync(TissScene s, string status, Guid? patientId = null)
    {
        await using var db = s.CreateDbContext();
        return await FinanceQueries.SettledAsync(db, s.Provider, November, status, patientId, Ct);
    }

    [Fact]
    public async Task Settled_Paid_ListsOnlyThePaidOnTheMonth_NewestPaymentFirst_AndSumsToReceived()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var bia = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);
        var early = await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 10, 20), paymentStatus: "paid", priceCents: 10000, paidOn: new DateOnly(2026, 11, 2), method: "pix", ct: Ct);
        var late = await AddSessionAsync(s, s.Provider, bia, Local(2026, 11, 20), paymentStatus: "paid", priceCents: 20000, paidOn: new DateOnly(2026, 11, 30), method: "cash", ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 21), paymentStatus: "paid", priceCents: 40000, paidOn: new DateOnly(2026, 12, 1), method: "card", ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 22), priceCents: 80000, ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 23), paymentStatus: "exempt", priceCents: 5000, ct: Ct);
        await AddSessionAsync(s, s.OtherProvider, s.OtherPatient, Local(2026, 11, 4), paymentStatus: "paid", priceCents: 9000, paidOn: new DateOnly(2026, 11, 5), method: "pix", ct: Ct);

        // Act
        var settled = await SettledAsync(s, "paid");
        var month = await MonthAsync(s);

        // Assert
        settled.Month.Should().Be("2026-11");
        settled.Status.Should().Be("paid");
        settled.Sessions.Select(x => x.AppointmentId).Should().Equal(late, early);
        settled.Sessions[0].Should().Match<SettledSession>(x => x.PatientName == "Bia Silva" && x.PaymentMethod == "cash" && x.PaidOn == new DateOnly(2026, 11, 30) && !x.Archived);
        settled.TotalCents.Should().Be(30000).And.Be(month.Totals.ReceivedCents);
    }

    [Fact]
    public async Task Settled_PatientFilter_KeepsOnlyThatPatient_AndFlagsAnArchivedOne()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var bia = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 3), paymentStatus: "paid", paidOn: new DateOnly(2026, 11, 5), method: "pix", ct: Ct);
        var biaSession = await AddSessionAsync(s, s.Provider, bia, Local(2026, 11, 4), paymentStatus: "paid", priceCents: 7000, paidOn: new DateOnly(2026, 11, 6), method: "pix", ct: Ct);
        await s.Db.ExecuteAsync("""UPDATE "Patients" SET "ArchivedAt" = now() WHERE "Id" = @p""", Ct, ("p", bia));

        // Act
        var settled = await SettledAsync(s, "paid", bia);
        var foreign = await SettledAsync(s, "paid", s.OtherPatient);

        // Assert
        settled.Sessions.Single().AppointmentId.Should().Be(biaSession);
        settled.Sessions.Single().Archived.Should().BeTrue();
        settled.TotalCents.Should().Be(7000);
        foreign.Sessions.Should().BeEmpty();
    }

    [Fact]
    public async Task Settled_Exempt_ListsBySessionDateInTheMonth_WithoutPaymentFields()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var inMonth = await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 10), paymentStatus: "exempt", priceCents: 12000, ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 10, 31, 22), paymentStatus: "exempt", priceCents: 1000, ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 12, 1, 0, 5), paymentStatus: "exempt", priceCents: 2000, ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 11), priceCents: 3000, ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 12), paymentStatus: "paid", paidOn: new DateOnly(2026, 11, 12), method: "pix", ct: Ct);
        await AddSessionAsync(s, s.OtherProvider, s.OtherPatient, Local(2026, 11, 10), paymentStatus: "exempt", ct: Ct);

        // Act
        var settled = await SettledAsync(s, "exempt");

        // Assert
        settled.Status.Should().Be("exempt");
        settled.Sessions.Select(x => x.AppointmentId).Should().Equal(inMonth);
        settled.Sessions[0].PaidOn.Should().BeNull();
        settled.Sessions[0].PaymentMethod.Should().BeNull();
        settled.TotalCents.Should().Be(12000);
    }

    [Fact]
    public async Task Pending_GroupsByPatientSortedByName_SessionsByDate_AndNullPriceIsListedButNotTotalled()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var bia = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);
        var late = await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 20), priceCents: 15000, ct: Ct);
        var early = await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 5), priceCents: 10000, ct: Ct);
        var semValor = await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 12), priceCents: null, ct: Ct);
        var biaSession = await AddSessionAsync(s, s.Provider, bia, Local(2026, 11, 2), priceCents: 5000, ct: Ct);

        // Act
        var month = await MonthAsync(s);

        // Assert
        month.Pending.Select(p => p.PatientName).Should().Equal("Ana Silva", "Bia Silva");
        var ana = month.Pending[0];
        ana.PatientId.Should().Be(s.Patient);
        ana.TotalCents.Should().Be(25000);
        ana.Sessions.Select(x => (x.AppointmentId, x.PriceCents)).Should().Equal((early, 10000), (semValor, (int?)null), (late, 15000));
        month.Pending[1].Sessions.Single().AppointmentId.Should().Be(biaSession);
        month.Totals.PendingCents.Should().Be(30000);
    }

    [Fact]
    public async Task Pending_FlagsAnArchivedPatientsGroup()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var bia = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 5), ct: Ct);
        await AddSessionAsync(s, s.Provider, bia, Local(2026, 11, 6), ct: Ct);
        await s.Db.ExecuteAsync("""UPDATE "Patients" SET "ArchivedAt" = now() WHERE "Id" = @p""", Ct, ("p", bia));

        // Act
        var month = await MonthAsync(s);

        // Assert
        month.Pending.Select(p => (p.PatientName, p.Archived)).Should().Equal(("Ana Silva", false), ("Bia Silva", true));
    }

    [Fact]
    public async Task Pending_ExcludesExemptCancelledScheduledUnchargedNoShowAndUnfilledSessions_AndIncludesAChargedNoShow()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 3), paymentStatus: "exempt", ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 4), status: "cancelled", ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 5), status: "scheduled", ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 6), status: "no_show", chargeNoShow: false, ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 7), billingType: null, priceCents: null, paymentStatus: null, ct: Ct);
        var charged = await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 8), status: "no_show", chargeNoShow: true, ct: Ct);

        // Act
        var month = await MonthAsync(s);

        // Assert
        var sessions = month.Pending.Single().Sessions;
        sessions.Select(x => (x.AppointmentId, x.IsNoShow)).Should().Equal((charged, true));
    }

    [Fact]
    public async Task ConvenioOpen_AGuideOfTheLargestTissValue_DoesNotOverflowTheValueOrTheTotal()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 3), billingType: "convenio", priceCents: null, paymentStatus: null, ct: Ct);
        var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: "submitted", serviceDate: new DateOnly(2026, 11, 3), value: 99_999_999.99m);
        await s.Db.ExecuteAsync("""UPDATE "TissGuides" SET "Quantity" = 99 WHERE "Id" = @g""", Ct, ("g", guide));

        // Act
        var month = await MonthAsync(s);

        // Assert
        month.ConvenioOpen.Should().ContainSingle().Which.ValueCents.Should().Be(989_999_999_901L);
        month.Totals.ConvenioOpenCents.Should().Be(989_999_999_901L);
    }

    [Fact]
    public async Task ConvenioOpen_IsAMissingGuideOrAGuideNotPaid_WithTheGuideValue()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var noGuide = await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 3), billingType: "convenio", priceCents: null, paymentStatus: null, ct: Ct);
        var submitted = await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 10), billingType: "convenio", priceCents: null, paymentStatus: null, ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 17), billingType: "convenio", priceCents: null, paymentStatus: null, ct: Ct);
        var denied = await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 24), billingType: "convenio", priceCents: null, paymentStatus: null, ct: Ct);
        var submittedGuide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: "submitted", serviceDate: new DateOnly(2026, 11, 10), value: 150m);
        var paidGuide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: "submitted", serviceDate: new DateOnly(2026, 11, 17), value: 80m);
        await s.ReturnGuideAsync(paidGuide, "paid", new DateOnly(2026, 11, 28));
        var deniedGuide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: "denied", serviceDate: new DateOnly(2026, 11, 24), value: null);

        // Act
        var month = await MonthAsync(s);

        // Assert
        var open = month.ConvenioOpen;
        open.Select(c => c.AppointmentId).Should().Equal(noGuide, submitted, denied);
        (open[0].GuideId, open[0].GuideStatus, open[0].ValueCents).Should().Be(((Guid?)null, (string?)null, (long?)null));
        (open[1].GuideId, open[1].GuideStatus, open[1].ValueCents).Should().Be(((Guid?)submittedGuide, (string?)"submitted", (long?)15000));
        (open[2].GuideId, open[2].GuideStatus, open[2].ValueCents).Should().Be(((Guid?)deniedGuide, (string?)"denied", (long?)null));
        open[0].PatientName.Should().Be("Ana Silva");
        month.Totals.ConvenioOpenCount.Should().Be(3);
        month.Totals.ConvenioOpenCents.Should().Be(15000);
    }

    [Fact]
    public async Task PatientFilter_KeepsOnlyThatPatient_InTheListsAndTheTotals()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var bia = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 3), priceCents: 10000, ct: Ct);
        await AddSessionAsync(s, s.Provider, bia, Local(2026, 11, 4), priceCents: 7000, ct: Ct);
        await AddSessionAsync(s, s.Provider, bia, Local(2026, 10, 4), priceCents: 3000, paymentStatus: "paid", paidOn: new DateOnly(2026, 11, 6), method: "pix", ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 10, 5), priceCents: 2000, paymentStatus: "paid", paidOn: new DateOnly(2026, 11, 7), method: "pix", ct: Ct);

        // Act
        var all = await MonthAsync(s);
        var onlyBia = await MonthAsync(s, bia);

        // Assert
        all.Totals.Should().Be(new FinanceTotals(5000, 17000, 17000, 0, 0));
        onlyBia.Pending.Select(p => p.PatientId).Should().Equal(bia);
        onlyBia.Totals.Should().Be(new FinanceTotals(3000, 7000, 7000, 0, 0));
    }

    [Fact]
    public async Task AnotherProvidersSessions_NeverAppear_AndAForeignPatientFilterIsEmpty()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await AddSessionAsync(s, s.OtherProvider, s.OtherPatient, Local(2026, 11, 3), priceCents: 9000, ct: Ct);
        await AddSessionAsync(s, s.OtherProvider, s.OtherPatient, Local(2026, 11, 4), priceCents: 9000, paymentStatus: "paid", paidOn: new DateOnly(2026, 11, 5), method: "pix", ct: Ct);
        await AddSessionAsync(s, s.OtherProvider, s.OtherPatient, Local(2026, 11, 6), billingType: "convenio", priceCents: null, paymentStatus: null, ct: Ct);
        var own = await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 7), priceCents: 1000, ct: Ct);

        // Act
        var mine = await MonthAsync(s);
        var foreign = await MonthAsync(s, s.OtherPatient);
        await using var db = s.CreateDbContext();
        var export = await FinanceQueries.ExportAsync(db, s.Provider, November, Ct);

        // Assert
        mine.Pending.Single().Sessions.Single().AppointmentId.Should().Be(own);
        mine.Totals.Should().Be(new FinanceTotals(0, 1000, 1000, 0, 0));
        foreign.Totals.Should().Be(new FinanceTotals(0, 0, 0, 0, 0));
        foreign.Pending.Should().BeEmpty();
        export.Rows.Should().ContainSingle();
        export.PatientIds.Should().Equal(s.Patient);
    }

    [Fact]
    public async Task ExportRows_ListEveryBillableSessionOfTheMonthByDate_WithConvenioValueFromTheGuide()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 9), paymentStatus: "paid", priceCents: 12345, paidOn: new DateOnly(2026, 11, 10), method: "pix", ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 2), paymentStatus: "exempt", priceCents: 10000, ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 16), billingType: "convenio", priceCents: null, paymentStatus: null, ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 4), billingType: null, priceCents: null, paymentStatus: null, ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 5), status: "cancelled", ct: Ct);
        await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: "submitted", serviceDate: new DateOnly(2026, 11, 16), value: 150m);

        // Act
        await using var db = s.CreateDbContext();
        var export = await FinanceQueries.ExportAsync(db, s.Provider, November, Ct);

        // Assert
        var csv = FinanceCsv.Render(export.Rows).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        csv.Skip(1).Should().Equal(
            "02/11/2026;Ana Silva;Particular;100,00;Isento;;;",
            "09/11/2026;Ana Silva;Particular;123,45;Pago;10/11/2026;Pix;",
            "16/11/2026;Ana Silva;Convênio;150,00;;;;Enviada");
    }
}
