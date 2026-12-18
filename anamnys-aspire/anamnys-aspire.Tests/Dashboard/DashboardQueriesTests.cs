using Anamnys.Server.Billing;
using Anamnys.Server.Dashboard;
using Anamnys.Server.Finance;
using Anamnys.Tests.Finance;
using Anamnys.Tests.Tiss;
using FluentAssertions;

namespace Anamnys.Tests.Dashboard;

using static FinanceSeed;

// design/specs/2026-12-16-provider-dashboard-design.md §1, §3 on a scratch database. Today is 2026-11-10 in the practice zone
// (TissScene.Now is 12:00 there); billing is off (every key) unless a test turns it on.
[Collection(SharedAppHostCollection.Name)]
public class DashboardQueriesTests(SharedAppHostFixture fixture)
{
    private static readonly DateTimeOffset Now = TissScene.Now;
    private static readonly DateOnly Today = TissScene.Today;
    private static readonly BillingOptions BillingOn = new() { Enabled = true, EnabledAt = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero) };
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<DashboardView> ViewAsync(TissScene s, Guid? provider = null, BillingOptions? billing = null)
    {
        await using var db = s.CreateDbContext();
        return await DashboardQueries.GetAsync(db, billing ?? new BillingOptions(), provider ?? s.Provider, Now, Ct);
    }

    private static async Task SubscribeAsync(TissScene s, Guid provider, string code) =>
        await s.Db.ExecuteAsync(
            """
            INSERT INTO "Subscriptions" ("ProviderId","PlanId","Status")
            SELECT @p, "Id", 'active' FROM "Plans" WHERE "Code" = @code AND "Version" = 1
            """, Ct, ("p", provider), ("code", code));

    private static Task SetStructureStatusAsync(TissScene s, Guid note, string status) =>
        s.Db.ExecuteAsync("""UPDATE "Notes" SET "StructureStatus" = @st, "StructureFailure" = 'model_error' WHERE "Id" = @n""", Ct, ("n", note), ("st", status));

    private static async Task<Guid> AddFailedNoteAsync(TissScene s, Guid provider, Guid patient)
    {
        var note = await s.Db.AddNoteAsync(provider, patient, Now.AddDays(-1), Ct, status: "ReadyForReview");
        await s.Db.ExecuteAsync("""UPDATE "Notes" SET "Status" = 'Failed', "FailureReason" = 'no_speech' WHERE "Id" = @n""", Ct, ("n", note));
        return note;
    }

    private static Task SetModalityAsync(TissScene s, Guid appointment, string modality) =>
        s.Db.ExecuteAsync("""UPDATE "Appointments" SET "Modality" = @m WHERE "Id" = @a""", Ct, ("a", appointment), ("m", modality));

    private static Task SetOfferAsync(TissScene s, Guid provider, bool offer) =>
        s.Db.ExecuteAsync("""UPDATE "Providers" SET "OfferOwnRoom" = @o WHERE "Id" = @p""", Ct, ("p", provider), ("o", offer));

    private static Task AddSafetyPlanAsync(
        TissScene s, Guid provider, Guid patient, int version, string status, DateOnly? reviewOn) =>
        s.Db.ExecuteAsync(
            """
            INSERT INTO "SafetyPlans" ("ProviderId","PatientId","Version","Status","ReviewOn","SignedAt","SupersededAt")
            VALUES (@p, @pa, @v, @st, @review, CASE WHEN @st <> 'draft' THEN now() END, CASE WHEN @st = 'superseded' THEN now() END)
            """, Ct, ("p", provider), ("pa", patient), ("v", version), ("st", status), ("review", (object?)reviewOn ?? DBNull.Value));

    [Fact]
    public async Task GetAsync_NoData_ReturnsZeroCountsAndEmptyLists()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);

        // Act
        var view = await ViewAsync(s);

        // Assert
        view.Counts.Should().Be(new DashboardCounts(0, 0, 0, 0));
        view.Today.Should().BeEmpty();
        view.RecentActivity.Should().BeEmpty();
        view.Pending.FailedNotes.Should().BeEquivalentTo(new DashboardList<DashboardFailedNote>(0, []));
        view.Pending.SafetyPlans.Should().BeEquivalentTo(new DashboardList<DashboardSafetyPlan>(0, []));
        view.Pending.Authorizations.Should().BeEquivalentTo(new DashboardList<DashboardAuthorization>(0, []));
        view.Pending.Denials.Should().BeEquivalentTo(new DashboardList<DashboardDenial>(0, []));
    }

    [Fact]
    public async Task GetAsync_Notes_SplitsToReviewFromProcessingAndListsFailedWithTheNoteListPredicates()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var created = Now.AddDays(-1);
        await s.Db.AddNoteAsync(s.Provider, s.Patient, created, Ct, status: "Draft");
        await s.Db.AddNoteAsync(s.Provider, s.Patient, created, Ct, status: "Processing");
        await s.Db.AddNoteAsync(s.Provider, s.Patient, created, Ct, status: "Processing");
        await s.Db.AddNoteAsync(s.Provider, s.Patient, created, Ct, status: "ReadyForReview");
        var failed = await AddFailedNoteAsync(s, s.Provider, s.Patient);
        var structureFailed = await s.Db.AddNoteAsync(s.Provider, s.Patient, created.AddHours(1), Ct, status: "ReadyForReview");
        await SetStructureStatusAsync(s, structureFailed, "failed");
        var processingFailed = await s.Db.AddNoteAsync(s.Provider, s.Patient, created.AddHours(-1), Ct, status: "Processing");
        await SetStructureStatusAsync(s, processingFailed, "failed");
        await s.Db.AddNoteAsync(s.Provider, s.Patient, created, Ct, signedAt: created);
        await s.Db.AddNoteAsync(s.OtherProvider, s.OtherPatient, created, Ct, status: "ReadyForReview");
        await s.Db.AddNoteAsync(s.OtherProvider, s.OtherPatient, created, Ct, status: "Processing");
        await AddFailedNoteAsync(s, s.OtherProvider, s.OtherPatient);

        // Act
        var view = await ViewAsync(s);

        // Assert
        view.Counts.NotesToReview.Should().Be(2, "Draft and ReadyForReview with the structure not failed");
        view.Counts.NotesProcessing.Should().Be(2, "Processing with the structure not failed");
        view.Pending.FailedNotes.Total.Should().Be(3);
        view.Pending.FailedNotes.Items.Select(i => i.NoteId).Should().Equal([structureFailed, failed, processingFailed], "newest first");
        view.Pending.FailedNotes.Items[0].Should().Match<DashboardFailedNote>(i =>
            i.PatientId == s.Patient && i.PatientName == "Ana Silva" && i.CreatedAt == created.AddHours(1));
        view.Counts.PendingTotal.Should().Be(3);
    }

    [Fact]
    public async Task GetAsync_PendingTotal_SumsEveryPendingListAndCountsNullListsAsZero()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        await AddFailedNoteAsync(s, s.Provider, s.Patient);
        await AddSafetyPlanAsync(s, s.Provider, s.Patient, 1, "signed", Today.AddDays(-3));
        await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "A1", until: Today.AddDays(-1));
        await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "A2", until: Today.AddDays(-2));
        await s.AddDenialAsync(s.Provider, await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct), "1801", 70m);

        // Act
        var withTiss = await ViewAsync(s);
        await SubscribeAsync(s, s.Provider, "profissional");
        var withoutTiss = await ViewAsync(s, billing: BillingOn);

        // Assert
        withTiss.Counts.PendingTotal.Should().Be(1 + 1 + 2 + 1);
        withoutTiss.Pending.Authorizations.Should().BeNull();
        withoutTiss.Counts.PendingTotal.Should().Be(1 + 1);
    }

    private static Task<Guid> AddPaidAsync(TissScene s, Guid provider, Guid patient, DateTimeOffset at, string paidOn, string? billingType = "particular") =>
        AddSessionAsync(s, provider, patient, at, billingType: billingType, priceCents: billingType == "particular" ? 15000 : null,
            paymentStatus: billingType == "particular" ? "paid" : null, paidOn: billingType == "particular" ? DateOnly.Parse(paidOn) : null,
            method: billingType == "particular" ? "pix" : null, ct: Ct);

    [Fact]
    public async Task GetAsync_Receipts_ListsTheFiveOldestPaymentsWithoutAReceiptAndCountsThemInThePendingTotal()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var bia = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);
        var discarded = await s.Db.AddPatientAsync(s.Provider, "Desc", Ct);
        var ids = new List<Guid>();
        for (var day = 1; day <= 6; day++)
        {
            ids.Add(await AddPaidAsync(s, s.Provider, day % 2 == 0 ? bia : s.Patient, Local(2026, 10, day), $"2026-10-{day + 10:00}"));
        }
        var issued = await AddPaidAsync(s, s.Provider, s.Patient, Local(2026, 10, 20), "2026-10-02");
        await s.Db.ExecuteAsync("""UPDATE "Appointments" SET "ReceiptIssuedOn" = '2026-10-03' WHERE "Id" = @a""", Ct, ("a", issued));
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 10, 21), paymentStatus: "pending", ct: Ct);
        await AddPaidAsync(s, s.Provider, s.Patient, Local(2026, 10, 22), "", billingType: "convenio");
        await AddPaidAsync(s, s.Provider, discarded, Local(2026, 10, 23), "2026-10-01");
        await AddPaidAsync(s, s.OtherProvider, s.OtherPatient, Local(2026, 10, 24), "2026-10-01");
        await s.Db.MarkDiscardedAsync(discarded, Now, Ct);

        // Act
        var view = await ViewAsync(s);

        // Assert
        view.Pending.Receipts.Total.Should().Be(6);
        view.Pending.Receipts.Items.Select(i => i.AppointmentId).Should().Equal(ids.Take(5), "the five oldest payments");
        view.Pending.Receipts.Items[0].Should().Be(new DashboardReceipt(ids[0], s.Patient, "Ana Silva", new DateOnly(2026, 10, 11), 15000));
        view.Counts.PendingTotal.Should().Be(6);
    }

    [Fact]
    public async Task GetAsync_NoReceiptsToIssue_ReturnsAnEmptyReceiptsList()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);

        // Act
        var view = await ViewAsync(s);

        // Assert
        view.Pending.Receipts.Should().BeEquivalentTo(new DashboardList<DashboardReceipt>(0, []));
    }

    [Fact]
    public async Task GetAsync_FailedNotes_ReturnsFiveItemsAndTheTrueTotal()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        for (var i = 0; i < 7; i++)
        {
            await AddFailedNoteAsync(s, s.Provider, s.Patient);
        }

        // Act
        var view = await ViewAsync(s);

        // Assert
        (view.Pending.FailedNotes.Total, view.Pending.FailedNotes.Items.Count).Should().Be((7, 5));
    }

    [Fact]
    public async Task GetAsync_Notes_SkipsDiscardedPatients()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var gone = await s.Db.AddPatientAsync(s.Provider, "Removida", Ct);
        await s.Db.AddNoteAsync(s.Provider, gone, Now.AddDays(-1), Ct, status: "Processing");
        await s.Db.AddNoteAsync(s.Provider, gone, Now.AddDays(-1), Ct, status: "ReadyForReview");
        await AddFailedNoteAsync(s, s.Provider, gone);
        await s.Db.AddNoteAsync(s.Provider, s.Patient, Now.AddDays(-1), Ct, status: "ReadyForReview");
        await s.Db.MarkDiscardedAsync(gone, Now, Ct);

        // Act
        var view = await ViewAsync(s);

        // Assert
        (view.Counts.NotesToReview, view.Counts.NotesProcessing).Should().Be((1, 0));
        view.Pending.FailedNotes.Total.Should().Be(0);
    }

    [Fact]
    public async Task GetAsync_Receivable_EqualsTheFinancePendingAllCents()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var gone = await s.Db.AddPatientAsync(s.Provider, "Removida", Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 9, 3), priceCents: 15000, ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 10, 3), priceCents: 20000, ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 3), priceCents: null, ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 4), status: "no_show", chargeNoShow: true, priceCents: 5000, ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 5), status: "no_show", chargeNoShow: false, priceCents: 7000, ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 6), paymentStatus: "paid", paidOn: Today, method: "pix", ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 7), billingType: "convenio", paymentStatus: null, ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Local(2026, 11, 8), billingType: null, paymentStatus: null, ct: Ct);
        await AddSessionAsync(s, s.Provider, gone, Local(2026, 11, 3, 14), priceCents: 9900, ct: Ct);
        await AddSessionAsync(s, s.OtherProvider, s.OtherPatient, Local(2026, 11, 3), priceCents: 33300, ct: Ct);
        await s.Db.MarkDiscardedAsync(gone, Now, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var view = await ViewAsync(s);
        var finance = await FinanceQueries.GetAsync(db, s.Provider, new DateOnly(2026, 11, 1), null, Ct);

        // Assert
        view.Counts.ReceivableCents.Should().Be(40000);
        view.Counts.ReceivableCents.Should().Be(finance.Totals.PendingAllCents);
    }

    [Fact]
    public async Task GetAsync_Today_ListsThePracticeDayWithoutCancelledInStartOrder()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var late = await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Local(2026, 11, 10, 18), "scheduled", Ct);
        var early = await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Local(2026, 11, 10, 1, 0), "attended", Ct);
        var lastMinute = await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Local(2026, 11, 10, 23, 30), "confirmed", Ct);
        await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Local(2026, 11, 9, 23, 30), "scheduled", Ct);
        await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Local(2026, 11, 11, 0, 30), "scheduled", Ct);
        await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Local(2026, 11, 10, 14), "cancelled", Ct);
        await s.Db.AddAppointmentAsync(s.OtherProvider, s.OtherPatient, Local(2026, 11, 10, 9), "scheduled", Ct);

        // Act
        var view = await ViewAsync(s);

        // Assert
        view.Today.Select(a => a.AppointmentId).Should().Equal(early, late, lastMinute);
        view.Today[1].Should().Match<DashboardAppointment>(a =>
            a.PatientId == s.Patient && a.PatientName == "Ana Silva" && a.Status == "scheduled" && a.StartsAt == Local(2026, 11, 10, 18));
    }

    [Fact]
    public async Task GetAsync_Today_SkipsDiscardedPatients()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var gone = await s.Db.AddPatientAsync(s.Provider, "Removida", Ct);
        await s.Db.AddAppointmentAsync(s.Provider, gone, Local(2026, 11, 10, 9), "scheduled", Ct);
        await s.Db.MarkDiscardedAsync(gone, Now, Ct);

        // Act
        var view = await ViewAsync(s);

        // Assert
        view.Today.Should().BeEmpty();
    }

    [Fact]
    public async Task GetAsync_OwnRoom_IsTrueOnlyForOnlineWithTheKeyAndTheSetting()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var online = await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Local(2026, 11, 10, 9), "scheduled", Ct);
        var inPerson = await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Local(2026, 11, 10, 10), "scheduled", Ct);
        await SetModalityAsync(s, online, "online");
        await SetModalityAsync(s, inPerson, "presencial");
        await SetOfferAsync(s, s.Provider, true);

        // Act
        var withBoth = await ViewAsync(s);
        await SetOfferAsync(s, s.Provider, false);
        var withoutSetting = await ViewAsync(s);
        await SetOfferAsync(s, s.Provider, true);
        await SubscribeAsync(s, s.Provider, "profissional");
        var withoutKey = await ViewAsync(s, billing: BillingOn);

        // Assert
        withBoth.Today.Select(a => a.OwnRoom).Should().Equal(true, false);
        withoutSetting.Today.Select(a => a.OwnRoom).Should().Equal(false, false);
        withoutKey.Today.Select(a => a.OwnRoom).Should().Equal(false, false);
    }

    [Fact]
    public async Task GetAsync_OwnRoom_WithTheCompletoPlan_IsTrueForOnline()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var online = await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Local(2026, 11, 10, 9), "scheduled", Ct);
        await SetModalityAsync(s, online, "online");
        await SetOfferAsync(s, s.Provider, true);
        await SubscribeAsync(s, s.Provider, "completo");

        // Act
        var view = await ViewAsync(s, billing: BillingOn);

        // Assert
        view.Today.Single().OwnRoom.Should().BeTrue();
    }

    [Fact]
    public async Task GetAsync_SafetyPlans_ListsOnlyTheCurrentSignedPlanWithAPastReview()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var older = await s.Db.AddPatientAsync(s.Provider, "Antiga", Ct);
        var superseded = await s.Db.AddPatientAsync(s.Provider, "Trocada", Ct);
        var future = await s.Db.AddPatientAsync(s.Provider, "Futura", Ct);
        var dueToday = await s.Db.AddPatientAsync(s.Provider, "Hoje", Ct);
        var draft = await s.Db.AddPatientAsync(s.Provider, "Rascunho", Ct);
        await AddSafetyPlanAsync(s, s.Provider, s.Patient, 1, "signed", Today.AddDays(-3));
        await AddSafetyPlanAsync(s, s.Provider, older, 1, "signed", Today.AddDays(-30));
        await AddSafetyPlanAsync(s, s.Provider, superseded, 1, "superseded", Today.AddDays(-30));
        await AddSafetyPlanAsync(s, s.Provider, superseded, 2, "signed", Today.AddDays(10));
        await AddSafetyPlanAsync(s, s.Provider, future, 1, "signed", Today.AddDays(1));
        await AddSafetyPlanAsync(s, s.Provider, dueToday, 1, "signed", Today);
        await AddSafetyPlanAsync(s, s.Provider, draft, 1, "draft", Today.AddDays(-30));
        await AddSafetyPlanAsync(s, s.OtherProvider, s.OtherPatient, 1, "signed", Today.AddDays(-30));

        // Act
        var view = await ViewAsync(s);

        // Assert
        view.Pending.SafetyPlans.Total.Should().Be(2);
        view.Pending.SafetyPlans.Items.Select(i => (i.PatientId, i.PatientName, i.ReviewOn)).Should().Equal(
            (older, "Antiga Silva", Today.AddDays(-30)), (s.Patient, "Ana Silva", Today.AddDays(-3)));
    }

    [Fact]
    public async Task GetAsync_SafetyPlans_ListsArchivedPatientsButNotDiscardedOnes()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var archived = await s.Db.AddPatientAsync(s.Provider, "Arquivada", Ct);
        var gone = await s.Db.AddPatientAsync(s.Provider, "Removida", Ct);
        await AddSafetyPlanAsync(s, s.Provider, archived, 1, "signed", Today.AddDays(-5));
        await AddSafetyPlanAsync(s, s.Provider, gone, 1, "signed", Today.AddDays(-6));
        await s.Db.ExecuteAsync("""UPDATE "Patients" SET "ArchivedAt" = now() WHERE "Id" = @pa""", Ct, ("pa", archived));
        await s.Db.MarkDiscardedAsync(gone, Now, Ct);

        // Act
        var view = await ViewAsync(s);

        // Assert
        view.Pending.SafetyPlans.Items.Select(i => i.PatientId).Should().Equal(archived);
    }

    [Fact]
    public async Task GetAsync_Authorizations_ListsAlertAndClosedClosedFirstThenByValidity()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var active = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "A1");
        var lowBalance = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "A2", sessions: 2, until: Today.AddDays(40));
        var ending = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "A3", until: Today.AddDays(5));
        var expired = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "A4", until: Today.AddDays(-1));
        var used = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "A5", sessions: 1, until: Today.AddDays(-10));
        var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct);
        await s.LinkGuideAsync(guide, used, Ct);
        await s.AddAuthorizationAsync(s.OtherProvider, s.OtherPatient, await s.AddPlanAsync(s.OtherProvider, s.OtherPatient, s.OtherInsurer, true, Ct),
            s.OtherInsurer, Ct, number: "B1", until: Today.AddDays(-1));

        // Act
        var view = await ViewAsync(s);

        // Assert
        var list = view.Pending.Authorizations!;
        list.Total.Should().Be(4);
        list.Items.Select(i => (i.AuthorizationId, i.Status)).Should().Equal(
            (used, "encerrada"), (expired, "encerrada"), (ending, "alerta"), (lowBalance, "alerta"));
        list.Items.Should().NotContain(i => i.AuthorizationId == active);
        list.Items.Single(i => i.AuthorizationId == used).Should().Match<DashboardAuthorization>(i => i.Balance == 0 && i.PatientName == "Ana Silva");
    }

    [Fact]
    public async Task GetAsync_Denials_ListsOneItemPerGuideWithTheSummedOpenAmount()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var older = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, serviceDate: Today.AddDays(-20));
        var newer = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, serviceDate: Today.AddDays(-5));
        var allClosed = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, serviceDate: Today.AddDays(-2));
        await s.AddDenialAsync(s.Provider, older, "1801", 100m);
        await s.AddDenialAsync(s.Provider, newer, "1801", 100m);
        await s.AddDenialAsync(s.Provider, newer, "1802", 80.50m);
        await s.AddDenialAsync(s.Provider, newer, "1803", 999m, appeal: "sent");
        await s.AddDenialAsync(s.Provider, allClosed, "1801", 50m, appeal: "recovered", recovered: 50m);
        await s.AddDenialAsync(s.Provider, allClosed, "1802", 50m, appeal: "kept");
        var otherPlan = await s.AddPlanAsync(s.OtherProvider, s.OtherPatient, s.OtherInsurer, true, Ct);
        await s.AddDenialAsync(s.OtherProvider, await s.AddGuideAsync(s.OtherProvider, s.OtherPatient, otherPlan, s.OtherInsurer, Ct), "1801", 70m);

        // Act
        var view = await ViewAsync(s);

        // Assert
        var list = view.Pending.Denials!;
        list.Total.Should().Be(2);
        list.Items.Select(i => (i.GuideId, i.Amount, i.ServiceDate, i.PatientId, i.PatientName)).Should().Equal(
            (newer, 180.50m, Today.AddDays(-5), s.Patient, "Ana Silva"), (older, 100m, Today.AddDays(-20), s.Patient, "Ana Silva"));
    }

    [Fact]
    public async Task GetAsync_WithoutTheTissKey_TissListsAreNull()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, until: Today.AddDays(-1));
        await s.AddDenialAsync(s.Provider, await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct), "1801", 70m);
        await SubscribeAsync(s, s.Provider, "profissional");

        // Act
        var view = await ViewAsync(s, billing: BillingOn);

        // Assert
        view.Pending.Authorizations.Should().BeNull();
        view.Pending.Denials.Should().BeNull();
        view.Pending.SafetyPlans.Should().NotBeNull();
    }

    [Fact]
    public async Task GetAsync_WithTheTissKey_TissListsArePresent()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, until: Today.AddDays(-1));
        await SubscribeAsync(s, s.Provider, "completo");

        // Act
        var view = await ViewAsync(s, billing: BillingOn);

        // Assert
        view.Pending.Authorizations!.Total.Should().Be(1);
        view.Pending.Denials!.Total.Should().Be(0);
    }

    [Fact]
    public async Task GetAsync_MoreThanFiveEntries_ReturnsFiveItemsAndTheTrueTotal()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        for (var i = 0; i < 7; i++)
        {
            var patient = await s.Db.AddPatientAsync(s.Provider, $"Paciente{i}", Ct);
            await AddSafetyPlanAsync(s, s.Provider, patient, 1, "signed", Today.AddDays(-10 - i));
            await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: $"N{i}", until: Today.AddDays(-1 - i));
            var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, serviceDate: Today.AddDays(-30 + i));
            await s.AddDenialAsync(s.Provider, guide, "1801", 10m + i);
        }

        // Act
        var view = await ViewAsync(s);

        // Assert
        (view.Pending.SafetyPlans.Total, view.Pending.SafetyPlans.Items.Count).Should().Be((7, 5));
        (view.Pending.Authorizations!.Total, view.Pending.Authorizations.Items.Count).Should().Be((7, 5));
        (view.Pending.Denials!.Total, view.Pending.Denials.Items.Count).Should().Be((7, 5));
        view.Pending.SafetyPlans.Items[0].ReviewOn.Should().Be(Today.AddDays(-16), "the oldest review comes first");
        view.Pending.Denials.Items[0].ServiceDate.Should().Be(Today.AddDays(-24), "the newest service date comes first");
    }

    [Fact]
    public async Task PatientsOf_AcrossTheBlocks_ListsEachPatientOnce()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var bia = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);
        var caio = await s.Db.AddPatientAsync(s.Provider, "Caio", Ct);
        var duda = await s.Db.AddPatientAsync(s.Provider, "Duda", Ct);
        await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Local(2026, 11, 10, 9), "scheduled", Ct);
        await AddSafetyPlanAsync(s, s.Provider, s.Patient, 1, "signed", Today.AddDays(-3));
        await AddSafetyPlanAsync(s, s.Provider, bia, 1, "signed", Today.AddDays(-3));
        await AddFailedNoteAsync(s, s.Provider, caio);
        await s.Db.AddNoteAsync(s.Provider, duda, Now.AddDays(-2), Ct, signedAt: Now.AddHours(-1));

        // Act
        var patients = DashboardQueries.PatientsOf(await ViewAsync(s));

        // Assert
        patients.Should().BeEquivalentTo([s.Patient, bia, caio, duda], "failed notes and recent activity name patients too");
    }

    [Fact]
    public async Task GetAsync_AnotherProvidersData_IsNeverCounted()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await s.Db.AddNoteAsync(s.OtherProvider, s.OtherPatient, Now, Ct, status: "ReadyForReview");
        await s.Db.AddAppointmentAsync(s.OtherProvider, s.OtherPatient, Local(2026, 11, 10, 9), "scheduled", Ct);
        await AddSessionAsync(s, s.OtherProvider, s.OtherPatient, Local(2026, 11, 3), ct: Ct);
        await AddSafetyPlanAsync(s, s.OtherProvider, s.OtherPatient, 1, "signed", Today.AddDays(-3));

        // Act
        var view = await ViewAsync(s);

        // Assert
        view.Counts.Should().Be(new DashboardCounts(0, 0, 0, 0));
        view.Today.Should().BeEmpty();
        view.Pending.SafetyPlans.Total.Should().Be(0);
    }

    // §5 recent activity. Each helper writes one event of a kind at an instant.
    private static Task SetUpdatedAtAsync(TissScene s, Guid note, DateTimeOffset at) =>
        s.Db.ExecuteAsync("""UPDATE "Notes" SET "UpdatedAt" = @at WHERE "Id" = @n""", Ct, ("n", note), ("at", at.ToUniversalTime()));

    private static async Task<Guid> AddReadyNoteAsync(TissScene s, Guid provider, Guid patient, DateTimeOffset at)
    {
        var note = await s.Db.AddNoteAsync(provider, patient, at.AddHours(-1), Ct, status: "ReadyForReview");
        await SetUpdatedAtAsync(s, note, at);
        return note;
    }

    // An intake whose answers became its Anamnese note at noteCreatedAt.
    private static async Task<Guid> AddIntakeAsync(TissScene s, Guid provider, Guid patient, DateTimeOffset noteCreatedAt)
    {
        var note = await s.Db.AddNoteAsync(provider, patient, noteCreatedAt, Ct, status: "ReadyForReview");
        await SetUpdatedAtAsync(s, note, noteCreatedAt);
        var intake = Guid.NewGuid();
        await s.Db.ExecuteAsync(
            """
            INSERT INTO "Intakes" ("Id","ProviderId","PatientId","TemplateId","NoteId")
            VALUES (@i, @p, @pa, '0f310000-0000-4000-8000-000000000001', @n)
            """, Ct, ("i", intake), ("p", provider), ("pa", patient), ("n", note));
        await s.Db.ExecuteAsync("""UPDATE "Notes" SET "IntakeId" = @i WHERE "Id" = @n""", Ct, ("i", intake), ("n", note));
        return intake;
    }

    private static async Task<Guid> AddSignedConsentAsync(TissScene s, Guid provider, Guid patient, DateTimeOffset signedAt)
    {
        var consent = Guid.NewGuid();
        await s.Db.ExecuteAsync(
            """
            INSERT INTO "RecordingConsents" ("Id","ProviderId","PatientId","State","SignedAt","SignatureEvidence")
            VALUES (@c, @p, @pa, 'SIGNED', @at, '{}')
            """, Ct, ("c", consent), ("p", provider), ("pa", patient), ("at", signedAt.ToUniversalTime()));
        return consent;
    }

    private static Task AddPaymentAsync(
        TissScene s, Guid provider, Guid patient, Guid appointment, DateTimeOffset startsAt, DateTimeOffset at, string toPayment = "paid") =>
        s.Db.ExecuteAsync(
            """
            INSERT INTO "AppointmentHistory" ("ProviderId","PatientId","AppointmentId","ActorType","Action","ToStartsAt","FromPayment","ToPayment","At")
            VALUES (@p, @pa, @a, 'provider', 'payment_changed', @s, 'pending', @to, @at)
            """, Ct, ("p", provider), ("pa", patient), ("a", appointment), ("s", startsAt.ToUniversalTime()), ("to", toPayment),
            ("at", at.ToUniversalTime()));

    [Fact]
    public async Task GetAsync_RecentActivity_ListsEachKindNewestFirstWithItsTarget()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var bia = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);
        var ready = await AddReadyNoteAsync(s, s.Provider, s.Patient, Now.AddMinutes(-10));
        var signed = await s.Db.AddNoteAsync(s.Provider, s.Patient, Now.AddDays(-1), Ct, signedAt: Now.AddHours(-2));
        var intake = await AddIntakeAsync(s, s.Provider, bia, Now.AddHours(-5));
        var consent = await AddSignedConsentAsync(s, s.Provider, bia, Now.AddDays(-1));
        var appointment = await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Local(2026, 11, 7, 23, 30), "attended", Ct);
        await AddPaymentAsync(s, s.Provider, s.Patient, appointment, Local(2026, 11, 7, 23, 30), Now.AddDays(-2));

        // Act
        var view = await ViewAsync(s);

        // Assert
        view.RecentActivity.Select(a => (a.Kind, a.TargetId, a.At)).Should().Equal(
            ("note_ready", ready, Now.AddMinutes(-10)),
            ("note_signed", signed, Now.AddHours(-2)),
            ("intake_received", intake, Now.AddHours(-5)),
            ("consent_signed", consent, Now.AddDays(-1)),
            ("payment_registered", appointment, Now.AddDays(-2)));
        view.RecentActivity.Select(a => (a.PatientId, a.PatientName)).Should().Equal(
            (s.Patient, "Ana Silva"), (s.Patient, "Ana Silva"), (bia, "Bia Silva"), (bia, "Bia Silva"), (s.Patient, "Ana Silva"));
        view.RecentActivity.Select(a => a.SessionDate).Should().Equal(
            null, null, null, null, (DateOnly?)new DateOnly(2026, 11, 7));
    }

    [Fact]
    public async Task GetAsync_RecentActivity_NoteReadySkipsNotesNotReadyToSignAndIntakeNotes()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var at = Now.AddHours(-1);
        var structuring = await AddReadyNoteAsync(s, s.Provider, s.Patient, at);
        await s.Db.ExecuteAsync("""UPDATE "Notes" SET "StructureStatus" = 'pending' WHERE "Id" = @n""", Ct, ("n", structuring));
        var structureFailed = await AddReadyNoteAsync(s, s.Provider, s.Patient, at);
        await SetStructureStatusAsync(s, structureFailed, "failed");
        var structured = await AddReadyNoteAsync(s, s.Provider, s.Patient, at.AddMinutes(-1));
        await s.Db.ExecuteAsync("""UPDATE "Notes" SET "StructureStatus" = 'done' WHERE "Id" = @n""", Ct, ("n", structured));
        await SetUpdatedAtAsync(s, structured, at.AddMinutes(-1));
        var processing = await s.Db.AddNoteAsync(s.Provider, s.Patient, at, Ct, status: "Processing");
        await SetUpdatedAtAsync(s, processing, at);
        var intake = await AddIntakeAsync(s, s.Provider, s.Patient, at);

        // Act
        var view = await ViewAsync(s);

        // Assert
        view.RecentActivity.Select(a => (a.Kind, a.TargetId)).Should().Equal(("intake_received", intake), ("note_ready", structured));
    }

    [Fact]
    public async Task GetAsync_RecentActivity_PaymentOnlyWhenChangedToPaid()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var paid = await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Local(2026, 11, 3), "attended", Ct);
        var reopened = await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Local(2026, 11, 4), "attended", Ct);
        await AddPaymentAsync(s, s.Provider, s.Patient, paid, Local(2026, 11, 3), Now.AddHours(-1));
        await AddPaymentAsync(s, s.Provider, s.Patient, reopened, Local(2026, 11, 4), Now.AddHours(-1), toPayment: "pending");

        // Act
        var view = await ViewAsync(s);

        // Assert
        view.RecentActivity.Should().ContainSingle().Which.Should().Match<DashboardActivity>(a =>
            a.Kind == "payment_registered" && a.TargetId == paid && a.SessionDate == new DateOnly(2026, 11, 3));
    }

    [Fact]
    public async Task GetAsync_RecentActivity_KeepsOnlyTheLastSevenDaysUpToNow()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var inside = await s.Db.AddNoteAsync(s.Provider, s.Patient, Now.AddDays(-9), Ct, signedAt: Now.AddDays(-7).AddMinutes(1));
        await s.Db.AddNoteAsync(s.Provider, s.Patient, Now.AddDays(-9), Ct, signedAt: Now.AddDays(-7).AddMinutes(-1));
        await AddReadyNoteAsync(s, s.Provider, s.Patient, Now.AddMinutes(5));
        await AddSignedConsentAsync(s, s.Provider, s.Patient, Now.AddDays(-8));

        // Act
        var view = await ViewAsync(s);

        // Assert
        view.RecentActivity.Select(a => a.TargetId).Should().Equal(inside);
    }

    [Fact]
    public async Task GetAsync_RecentActivity_KeepsTheFiveNewestAcrossKinds()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var signed = new List<Guid>();
        for (var i = 0; i < 9; i++)
        {
            signed.Add(await s.Db.AddNoteAsync(s.Provider, s.Patient, Now.AddDays(-6), Ct, signedAt: Now.AddHours(-2 * i - 1)));
        }
        var ready = await AddReadyNoteAsync(s, s.Provider, s.Patient, Now.AddHours(-2));

        // Act
        var view = await ViewAsync(s);

        // Assert
        view.RecentActivity.Should().HaveCount(5);
        view.RecentActivity.Select(a => a.TargetId).Should().Equal(
            signed[0], ready, signed[1], signed[2], signed[3]);
    }

    [Fact]
    public async Task GetAsync_RecentActivity_SkipsAnotherProviderAndDiscardedPatients()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var gone = await s.Db.AddPatientAsync(s.Provider, "Removida", Ct);
        var at = Now.AddHours(-1);
        foreach (var (provider, patient) in new[] { (s.OtherProvider, s.OtherPatient), (s.Provider, gone) })
        {
            await AddReadyNoteAsync(s, provider, patient, at);
            await s.Db.AddNoteAsync(provider, patient, at.AddDays(-1), Ct, signedAt: at);
            await AddIntakeAsync(s, provider, patient, at);
            await AddSignedConsentAsync(s, provider, patient, at);
            var appointment = await s.Db.AddAppointmentAsync(provider, patient, Local(2026, 11, 3), "attended", Ct);
            await AddPaymentAsync(s, provider, patient, appointment, Local(2026, 11, 3), at);
        }
        await s.Db.MarkDiscardedAsync(gone, Now, Ct);

        // Act
        var view = await ViewAsync(s);

        // Assert
        view.RecentActivity.Should().BeEmpty();
    }
}
