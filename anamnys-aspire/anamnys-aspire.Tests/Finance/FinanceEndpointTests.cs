using System.Net;
using System.Net.Http.Json;
using Anamnys.Server.AccessLogs;
using Anamnys.Server.Appointments;
using Anamnys.Server.Finance;
using Anamnys.Server.Patients;
using Anamnys.Tests.AccessLogs;
using Anamnys.Tests.Auth;
using Anamnys.Tests.Tiss;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Tests.Finance;

using Appointments = Anamnys.Server.Appointments.Appointments;

// design/specs/2026-12-15-session-finance-design.md §3. 401 through the running app; the handlers' answers (status, body, no-store)
// on a scratch database from the bootstrap script.
[Collection(SharedAppHostCollection.Name)]
public class FinanceEndpointTests(SharedAppHostFixture fixture)
{
    private const string AnyId = "00000000-0000-0000-0000-000000000001";
    private static readonly Uri ProviderBaseAddress = new("http://localhost:5273/");
    private static readonly DateTimeOffset Now = TissScene.Now;
    private static readonly DateTimeOffset Session = Now.AddDays(-3);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("GET", "/api/phi/settings/session-price")]
    [InlineData("PUT", "/api/phi/settings/session-price")]
    [InlineData("POST", "/api/phi/appointments/" + AnyId + "/charge-no-show")]
    [InlineData("PUT", "/api/phi/appointments/" + AnyId + "/finance")]
    [InlineData("POST", "/api/phi/finance/mark-paid")]
    [InlineData("GET", "/api/phi/finance?month=2026-12")]
    [InlineData("GET", "/api/phi/finance/export?month=2026-12")]
    public async Task Routes_WithoutSession_Return401(string method, string path)
    {
        // Arrange
        using var client = new HttpClient { BaseAddress = ProviderBaseAddress };
        await BrowserSession.WaitForDevServerAsync(client, "/provider/", Ct);
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method != "GET")
        {
            request.Content = JsonContent.Create(new { });
        }

        // Act
        using var response = await client.SendAsync(request, Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task RouteTable_SettingsRead_DeclaresNoReadLogSettings_AndMutationsDeclareNothing()
    {
        // Arrange
        var endpoints = await ReadLogCoverageTests.PhiEndpointsAsync();

        // Act
        var finance = endpoints.Where(e => e.Route is "/api/phi/settings/session-price"
            or "/api/phi/appointments/{appointmentId:guid}/charge-no-show" or "/api/phi/appointments/{appointmentId:guid}/finance").ToList();

        // Assert
        finance.Select(e => (e.Method, e.Route, e.NoReadLog, e.LogsRead)).Should().BeEquivalentTo(
        [
            ("GET", "/api/phi/settings/session-price", "settings", (string?)null),
            ("PUT", "/api/phi/settings/session-price", (string?)null, (string?)null),
            ("POST", "/api/phi/appointments/{appointmentId:guid}/charge-no-show", (string?)null, (string?)null),
            ("PUT", "/api/phi/appointments/{appointmentId:guid}/finance", (string?)null, (string?)null),
        ]);
    }

    [Fact]
    public async Task SessionPrice_RoundTrip_SetsReadsAndClearsTheDefault()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var initial = await TissHttp.ExecuteAsync(http => FinanceEndpoints.GetPriceAsync(http, db, s.Provider, Ct));
        var put = await TissHttp.ExecuteAsync(http => FinanceEndpoints.PutPriceAsync(http, db, s.Provider, new SessionPriceRequest(15000), Now, Ct));
        var afterSet = await TissHttp.ExecuteAsync(http => FinanceEndpoints.GetPriceAsync(http, db, s.Provider, Ct));
        var cleared = await TissHttp.ExecuteAsync(http => FinanceEndpoints.PutPriceAsync(http, db, s.Provider, new SessionPriceRequest(null), Now, Ct));
        var afterClear = await TissHttp.ExecuteAsync(http => FinanceEndpoints.GetPriceAsync(http, db, s.Provider, Ct));

        // Assert
        initial.Status.Should().Be(200);
        initial.CacheControl.Should().Be("no-store");
        initial.Json.GetProperty("priceCents").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        put.Status.Should().Be(200);
        put.Json.GetProperty("priceCents").GetInt32().Should().Be(15000);
        afterSet.Json.GetProperty("priceCents").GetInt32().Should().Be(15000);
        cleared.Status.Should().Be(200);
        afterClear.Json.GetProperty("priceCents").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
    }

    [Fact]
    public async Task SessionPrice_NegativeOrAbsurd_Returns400WithAFieldError()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var negative = await TissHttp.ExecuteAsync(http => FinanceEndpoints.PutPriceAsync(http, db, s.Provider, new SessionPriceRequest(-1), Now, Ct));
        var huge = await TissHttp.ExecuteAsync(http =>
            FinanceEndpoints.PutPriceAsync(http, db, s.Provider, new SessionPriceRequest(FinanceRules.MaxPriceCents + 1), Now, Ct));

        // Assert
        negative.Status.Should().Be(400);
        negative.Json.GetProperty("errors").TryGetProperty("priceCents", out _).Should().BeTrue();
        huge.Status.Should().Be(400);
    }

    [Fact]
    public async Task ChargeNoShow_Handler_AnswersByOutcome()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var noShow = await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Session, "no_show", Ct);
        var attended = await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Session.AddDays(1), "attended", Ct);
        await using var db = s.CreateDbContext();

        // Act
        var foreign = await TissHttp.ExecuteAsync(http =>
            FinanceEndpoints.ChargeNoShowAsync(http, db, s.OtherProvider, noShow, new ChargeNoShowRequest(true), Now, Ct));
        var missing = await TissHttp.ExecuteAsync(http =>
            FinanceEndpoints.ChargeNoShowAsync(http, db, s.Provider, noShow, new ChargeNoShowRequest(null), Now, Ct));
        var notBillable = await TissHttp.ExecuteAsync(http =>
            FinanceEndpoints.ChargeNoShowAsync(http, db, s.Provider, attended, new ChargeNoShowRequest(true), Now, Ct));
        var ok = await TissHttp.ExecuteAsync(http =>
            FinanceEndpoints.ChargeNoShowAsync(http, db, s.Provider, noShow, new ChargeNoShowRequest(true), Now, Ct));

        // Assert
        foreign.Status.Should().Be(404);
        missing.Status.Should().Be(400);
        missing.Json.GetProperty("errors").TryGetProperty("charge", out _).Should().BeTrue();
        (notBillable.Status, notBillable.Code).Should().Be((409, "not_billable"));
        ok.Status.Should().Be(200);
        ok.CacheControl.Should().Be("no-store");
        ok.Json.GetProperty("appointmentId").GetGuid().Should().Be(noShow);
        ok.Json.GetProperty("billingType").GetString().Should().Be("particular");
        ok.Json.GetProperty("paymentStatus").GetString().Should().Be("pending");
        ok.Json.GetProperty("chargeNoShow").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task UpdateFinance_Handler_AnswersByOutcome()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await s.Db.ExecuteAsync("""UPDATE "Providers" SET "DefaultSessionPriceCents" = 15000 WHERE "Id" = @p""", Ct, ("p", s.Provider));
        var attended = await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Session, "attended", Ct);
        var scheduled = await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Session.AddDays(1), "scheduled", Ct);
        var paid = new FinanceUpdate(null, null, "paid", new DateOnly(2026, 11, 10), "pix");

        // Act
        var foreign = await Update(s, s.OtherProvider, attended, paid);
        var invalid = await Update(s, s.Provider, attended, new FinanceUpdate(null, -5, null, null, "boleto"));
        var unpaid = await Update(s, s.Provider, attended, new FinanceUpdate(null, null, "paid", null, null));
        var notBillable = await Update(s, s.Provider, scheduled, paid);
        var ok = await Update(s, s.Provider, attended, paid);

        // Assert
        foreign.Status.Should().Be(404);
        invalid.Status.Should().Be(400);
        var errors = invalid.Json.GetProperty("errors");
        foreach (var key in new[] { "priceCents", "paymentMethod" })
        {
            errors.TryGetProperty(key, out _).Should().BeTrue(key);
        }
        unpaid.Status.Should().Be(400);
        unpaid.Json.GetProperty("errors").EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("paidOn", "paymentMethod");
        (notBillable.Status, notBillable.Code).Should().Be((409, "not_billable"));
        ok.Status.Should().Be(200);
        ok.CacheControl.Should().Be("no-store");
        ok.Json.EnumerateObject().Select(p => p.Name).Should().Equal(
            "appointmentId", "billingType", "priceCents", "paymentStatus", "paidOn", "paymentMethod", "chargeNoShow", "guideStatus", "guideId", "receiptIssuedOn");
        (ok.Json.GetProperty("priceCents").GetInt32(), ok.Json.GetProperty("paymentStatus").GetString(),
            ok.Json.GetProperty("paidOn").GetString(), ok.Json.GetProperty("paymentMethod").GetString())
            .Should().Be((15000, "paid", "2026-11-10", "pix"));
    }

    private static async Task<Answer> Update(TissScene s, Guid provider, Guid appointment, FinanceUpdate update)
    {
        await using var db = s.CreateDbContext();
        return await TissHttp.ExecuteAsync(http => FinanceEndpoints.UpdateAsync(http, db, provider, appointment, update, Now, Ct));
    }

    [Fact]
    public async Task UpdateFinance_ArchivedPatient_Returns409Archived()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var attended = await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Session, "attended", Ct);
        await s.Db.ExecuteAsync("""UPDATE "Patients" SET "ArchivedAt" = now() WHERE "Id" = @p""", Ct, ("p", s.Patient));
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http =>
            FinanceEndpoints.UpdateAsync(http, db, s.Provider, attended, new FinanceUpdate(null, 100, null, null, null), Now, Ct));

        // Assert
        (answer.Status, answer.Code).Should().Be((409, "archived"));
        answer.Json.GetProperty("message").GetString().Should().Be("Paciente arquivado: o prontuário é somente leitura.");
    }

    [Fact]
    public async Task PatientSessionPrice_CreateUpdateAndRead_RoundTrips()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        var today = new DateOnly(2026, 11, 10);
        var create = new CreatePatientRequest("Ana", "Souza", "ana@example.com", new DateOnly(1990, 1, 2), null, null, null, 18000);

        // Act
        var id = await PatientRecords.CreateAsync(db, s.Provider, create, Now, Ct);
        var created = await PatientRecords.GetAsync(db, s.Provider, id, Now, Ct);
        await PatientRecords.UpdateAsync(db, s.Provider, id, new UpdatePatientRequest("Ana", "Souza", "ana@example.com", new DateOnly(1990, 1, 2), 20000), Now, Ct);
        var updated = await PatientRecords.GetAsync(db, s.Provider, id, Now, Ct);
        await PatientRecords.UpdateAsync(db, s.Provider, id, new UpdatePatientRequest("Ana", "Souza", "ana@example.com", new DateOnly(1990, 1, 2)), Now, Ct);
        var cleared = await PatientRecords.GetAsync(db, s.Provider, id, Now, Ct);
        var negative = create with { SessionPriceCents = -1 };

        // Assert
        create.Validate(today).Should().BeEmpty();
        negative.Validate(today).Keys.Should().BeEquivalentTo("sessionPriceCents");
        new UpdatePatientRequest("Ana", "Souza", "ana@example.com", new DateOnly(1990, 1, 2), -1).Validate(today).Keys
            .Should().BeEquivalentTo("sessionPriceCents");
        created!.SessionPriceCents.Should().Be(18000);
        updated!.SessionPriceCents.Should().Be(20000);
        cleared!.SessionPriceCents.Should().BeNull();
    }

    [Fact]
    public async Task UpdatePatient_WithoutSessionPriceCents_ClearsThePatientsOwnPrice()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        var create = new CreatePatientRequest("Ana", "Souza", "ana@example.com", new DateOnly(1990, 1, 2), null, null, null, 18000);
        var id = await PatientRecords.CreateAsync(db, s.Provider, create, Now, Ct);

        // Act
        await PatientRecords.UpdateAsync(db, s.Provider, id, new UpdatePatientRequest("Ana", "Souza2", "ana@example.com", new DateOnly(1990, 1, 2)), Now, Ct);

        // Assert
        await using var read = s.CreateDbContext();
        (await PatientRecords.GetAsync(read, s.Provider, id, Now, Ct))!.SessionPriceCents.Should().BeNull(
            "the update is a whole replacement: the form sends sessionPriceCents on every save");
    }

    [Fact]
    public async Task AppointmentList_CarriesTheFinanceFieldsAndTheGuideStatus()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await s.Db.ExecuteAsync("""UPDATE "Providers" SET "DefaultSessionPriceCents" = 15000 WHERE "Id" = @p""", Ct, ("p", s.Provider));
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        await s.Db.ExecuteAsync("""UPDATE "PatientPlans" SET "ValidUntil" = '2026-11-01' WHERE "Id" = @p""", Ct, ("p", plan));
        var particular = await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Session, "scheduled", Ct);
        await using (var attend = s.CreateDbContext())
        {
            await Appointments.SetStatusAsync(attend, s.Provider, particular, new ChangeAppointmentStatusRequest("attended", null), Now, Ct);
        }
        await s.Db.ExecuteAsync("""UPDATE "PatientPlans" SET "ValidUntil" = NULL WHERE "Id" = @p""", Ct, ("p", plan));
        var convenio = await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Session.AddDays(1), "attended", Ct);
        await s.Db.ExecuteAsync(
            """UPDATE "Appointments" SET "BillingType" = 'convenio' WHERE "Id" = @a""", Ct, ("a", convenio));
        var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: "submitted", serviceDate: new DateOnly(2026, 11, 8), number: "9");
        var noShow = await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Session.AddDays(2), "no_show", Ct);
        await using var db = s.CreateDbContext();

        // Act
        var list = await Appointments.ListAsync(db, s.Provider, Now.AddDays(-10), Now, [], Ct);

        // Assert
        var byId = list.Items.ToDictionary(i => i.Id);
        var first = byId[particular];
        (first.BillingType, first.PriceCents, first.PaymentStatus, first.PaidOn, first.PaymentMethod, first.ChargeNoShow, first.GuideStatus)
            .Should().Be(("particular", 15000, "pending", null, null, false, null));
        var second = byId[convenio];
        (second.BillingType, second.PriceCents, second.PaymentStatus, second.GuideStatus).Should().Be(("convenio", null, null, "submitted"));
        second.GuideId.Should().Be(guide);
        first.GuideId.Should().BeNull();
        (first.PatientArchived, second.PatientArchived).Should().Be((false, false));
        var third = byId[noShow];
        (third.BillingType, third.ChargeNoShow, third.GuideStatus).Should().Be((null, false, null));
    }

    [Fact]
    public async Task RouteTable_FinanceReads_DeclareList_AndMarkPaidDeclaresNothing()
    {
        // Arrange
        var endpoints = await ReadLogCoverageTests.PhiEndpointsAsync();

        // Act
        var finance = endpoints.Where(e => e.Route is "/api/phi/finance" or "/api/phi/finance/export" or "/api/phi/finance/mark-paid").ToList();

        // Assert
        finance.Select(e => (e.Method, e.Route, e.NoReadLog, e.LogsRead)).Should().BeEquivalentTo(
        [
            ("GET", "/api/phi/finance", "list", (string?)null),
            ("GET", "/api/phi/finance/export", "list", (string?)null),
            ("POST", "/api/phi/finance/mark-paid", (string?)null, (string?)null),
        ]);
    }

    [Fact]
    public async Task MarkPaid_Handler_AnswersByOutcome()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var good = await FinanceSeed.AddSessionAsync(s, s.Provider, s.Patient, FinanceSeed.Local(2026, 11, 3), ct: Ct);
        var foreign = await FinanceSeed.AddSessionAsync(s, s.OtherProvider, s.OtherPatient, FinanceSeed.Local(2026, 11, 3), ct: Ct);
        var date = new DateOnly(2026, 11, 10);

        // Act
        var empty = await MarkPaid(s, new MarkPaidRequest([], null, "boleto"));
        var bad = await MarkPaid(s, new MarkPaidRequest([good, foreign], date, "pix"));
        var ok = await MarkPaid(s, new MarkPaidRequest([good], date, "pix"));

        // Assert
        empty.Status.Should().Be(400);
        empty.Json.GetProperty("errors").EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("appointmentIds", "paidOn", "paymentMethod");
        bad.Status.Should().Be(400);
        bad.Json.GetProperty("errors").GetProperty("appointmentIds").EnumerateArray().Select(e => e.GetString()).Should().Equal(foreign.ToString());
        ok.Status.Should().Be(200);
        ok.CacheControl.Should().Be("no-store");
        ok.Json.GetProperty("updated").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task MarkPaid_Handler_MoreThan500IdsOrAPaidOnOutOfRange_Returns400WithAFieldError()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var good = await FinanceSeed.AddSessionAsync(s, s.Provider, s.Patient, FinanceSeed.Local(2026, 11, 3), ct: Ct);
        var date = new DateOnly(2026, 11, 10);

        // Act
        var tooMany = await MarkPaid(s, new MarkPaidRequest([.. Enumerable.Range(0, 501).Select(_ => Guid.NewGuid())], date, "pix"));
        var future = await MarkPaid(s, new MarkPaidRequest([good], date.AddDays(2), "pix"));
        var ancient = await MarkPaid(s, new MarkPaidRequest([good], new DateOnly(1999, 12, 31), "pix"));
        var tomorrow = await MarkPaid(s, new MarkPaidRequest([good], date.AddDays(1), "pix"));

        // Assert
        tooMany.Status.Should().Be(400);
        tooMany.Json.GetProperty("errors").EnumerateObject().Select(p => p.Name).Should().Equal("appointmentIds");
        future.Status.Should().Be(400);
        future.Json.GetProperty("errors").EnumerateObject().Select(p => p.Name).Should().Equal("paidOn");
        ancient.Status.Should().Be(400);
        ancient.Json.GetProperty("errors").EnumerateObject().Select(p => p.Name).Should().Equal("paidOn");
        tomorrow.Status.Should().Be(200);
    }

    [Fact]
    public async Task UpdateFinance_Handler_PaidWithoutAPrice_Returns400OnPriceCents()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var id = await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Session, "attended", Ct);

        // Act
        var answer = await Update(s, s.Provider, id, new FinanceUpdate(null, null, "paid", new DateOnly(2026, 11, 10), "pix"));

        // Assert
        answer.Status.Should().Be(400);
        answer.Json.GetProperty("errors").EnumerateObject().Select(p => p.Name).Should().Equal("priceCents");
    }

    private static async Task<Answer> MarkPaid(TissScene s, MarkPaidRequest request)
    {
        await using var db = s.CreateDbContext();
        return await TissHttp.ExecuteAsync(http => FinanceEndpoints.MarkPaidAsync(http, db, s.Provider, request, Now, Ct));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2026-13")]
    [InlineData("dezembro")]
    [InlineData("\u0662\u0660\u0662\u0666-11")]
    [InlineData("0000-01")]
    [InlineData("9999-12")]
    public async Task FinanceReads_BadMonth_Return400WithAMonthError_AndLogNothing(string? month)
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        var log = new RecordingLog();

        // Act
        var view = await TissHttp.ExecuteAsync(http => FinanceEndpoints.GetMonthAsync(http, db, log, s.Provider, month, null, Now, Ct));
        var export = await TissHttp.ExecuteAsync(http => FinanceEndpoints.ExportAsync(http, db, log, s.Provider, month, Now, Ct));

        // Assert
        view.Status.Should().Be(400);
        view.Json.GetProperty("errors").TryGetProperty("month", out _).Should().BeTrue();
        export.Status.Should().Be(400);
        log.Reads.Should().BeEmpty();
    }

    [Fact]
    public async Task GetMonth_Handler_ReturnsTheViewAndLogsOneReadPerPatientListed()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var bia = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);
        var clean = await s.Db.AddPatientAsync(s.Provider, "Clara", Ct);
        await FinanceSeed.AddSessionAsync(s, s.Provider, s.Patient, FinanceSeed.Local(2026, 11, 3), ct: Ct);
        await FinanceSeed.AddSessionAsync(s, s.Provider, s.Patient, FinanceSeed.Local(2026, 11, 4), ct: Ct);
        await FinanceSeed.AddSessionAsync(s, s.Provider, bia, FinanceSeed.Local(2026, 11, 5), billingType: "convenio", priceCents: null, paymentStatus: null, ct: Ct);
        await FinanceSeed.AddSessionAsync(s, s.Provider, clean, FinanceSeed.Local(2026, 11, 6), paymentStatus: "exempt", ct: Ct);
        await using var db = s.CreateDbContext();
        var log = new RecordingLog();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => FinanceEndpoints.GetMonthAsync(http, db, log, s.Provider, "2026-11", null, Now, Ct));

        // Assert
        answer.Status.Should().Be(200);
        answer.CacheControl.Should().Be("no-store");
        answer.Json.GetProperty("month").GetString().Should().Be("2026-11");
        answer.Json.GetProperty("totals").GetProperty("pendingCents").GetInt32().Should().Be(30000);
        answer.Json.GetProperty("convenioOpen").GetArrayLength().Should().Be(1);
        log.Reads.Select(r => (r.ProviderId, r.PatientId, r.Resource)).Should().BeEquivalentTo(
            [(s.Provider, s.Patient, "record"), (s.Provider, bia, "record")]);
    }

    [Fact]
    public async Task GetMonth_Handler_ListsAnOlderMonthsOpenSession_LogsItsPatient_AndKeepsItOutOfTheMonthsTotal()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var bia = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);
        await FinanceSeed.AddSessionAsync(s, s.Provider, s.Patient, FinanceSeed.Local(2026, 11, 3), priceCents: 10000, ct: Ct);
        await FinanceSeed.AddSessionAsync(s, s.Provider, bia, FinanceSeed.Local(2026, 9, 5), priceCents: 7000, ct: Ct);
        await using var db = s.CreateDbContext();
        var log = new RecordingLog();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => FinanceEndpoints.GetMonthAsync(http, db, log, s.Provider, "2026-11", null, Now, Ct));

        // Assert
        answer.Status.Should().Be(200);
        var totals = answer.Json.GetProperty("totals");
        totals.GetProperty("pendingCents").GetInt32().Should().Be(10000);
        totals.GetProperty("pendingAllCents").GetInt32().Should().Be(17000);
        answer.Json.GetProperty("pending").GetArrayLength().Should().Be(2);
        log.Reads.Select(r => r.PatientId).Should().BeEquivalentTo([s.Patient, bia]);
    }

    [Theory]
    [InlineData("2026-13", "paid")]
    [InlineData(null, "paid")]
    [InlineData("2026-11", null)]
    [InlineData("2026-11", "pending")]
    public async Task GetSettled_BadMonthOrStatus_Answers400AndLogsNothing(string? month, string? status)
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        var log = new RecordingLog();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => FinanceEndpoints.GetSettledAsync(http, db, log, s.Provider, month, status, null, Now, Ct));

        // Assert
        answer.Status.Should().Be(400);
        log.Reads.Should().BeEmpty();
    }

    [Theory]
    [InlineData("paid")]
    [InlineData("exempt")]
    public async Task GetSettled_Handler_ReturnsTheListAndLogsOneReadPerPatientListed(string status)
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var bia = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);
        var clean = await s.Db.AddPatientAsync(s.Provider, "Clara", Ct);
        var paid = status == "paid";
        DateOnly? paidOn = paid ? new DateOnly(2026, 11, 8) : null;
        string? method = paid ? "pix" : null;
        await FinanceSeed.AddSessionAsync(s, s.Provider, s.Patient, FinanceSeed.Local(2026, 11, 3), paymentStatus: status, paidOn: paidOn, method: method, ct: Ct);
        await FinanceSeed.AddSessionAsync(s, s.Provider, s.Patient, FinanceSeed.Local(2026, 11, 4), paymentStatus: status, paidOn: paidOn, method: method, ct: Ct);
        await FinanceSeed.AddSessionAsync(s, s.Provider, bia, FinanceSeed.Local(2026, 11, 5), paymentStatus: status, paidOn: paidOn, method: method, ct: Ct);
        await FinanceSeed.AddSessionAsync(s, s.Provider, clean, FinanceSeed.Local(2026, 11, 6), ct: Ct);
        await using var db = s.CreateDbContext();
        var log = new RecordingLog();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => FinanceEndpoints.GetSettledAsync(http, db, log, s.Provider, "2026-11", status, null, Now, Ct));

        // Assert
        answer.Status.Should().Be(200);
        answer.CacheControl.Should().Be("no-store");
        answer.Json.GetProperty("status").GetString().Should().Be(status);
        answer.Json.GetProperty("totalCents").GetInt64().Should().Be(45000);
        answer.Json.GetProperty("sessions").GetArrayLength().Should().Be(3);
        log.Reads.Select(r => (r.ProviderId, r.PatientId, r.Resource)).Should().BeEquivalentTo(
            [(s.Provider, s.Patient, "record"), (s.Provider, bia, "record")]);
    }

    [Fact]
    public async Task GetMonth_PatientFilterWithNothingListed_StillLogsOneReadOfThatPatient()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        var log = new RecordingLog();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => FinanceEndpoints.GetMonthAsync(http, db, log, s.Provider, "2026-11", s.Patient, Now, Ct));

        // Assert
        answer.Status.Should().Be(200);
        answer.Json.GetProperty("pending").GetArrayLength().Should().Be(0);
        log.Reads.Select(r => (r.ProviderId, r.PatientId, r.Resource)).Should().Equal([(s.Provider, s.Patient, "record")]);
    }

    [Fact]
    public async Task GetMonth_WithTheRealLogWriter_WritesOneAccessLogRowPerPatient()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var bia = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);
        await FinanceSeed.AddSessionAsync(s, s.Provider, s.Patient, FinanceSeed.Local(2026, 11, 3), ct: Ct);
        await FinanceSeed.AddSessionAsync(s, s.Provider, bia, FinanceSeed.Local(2026, 11, 5), ct: Ct);
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http =>
            FinanceEndpoints.GetMonthAsync(http, db, new AccessLogWriter(db), s.Provider, "2026-11", null, Now, Ct));

        // Assert
        answer.Status.Should().Be(200);
        await using var read = s.CreateDbContext();
        var rows = await read.AccessLogs.AsNoTracking().Where(l => l.ProviderId == s.Provider).ToListAsync(Ct);
        rows.Select(r => (r.PatientId, r.Resource, r.Count)).Should().BeEquivalentTo([((Guid?)s.Patient, "record", 1), ((Guid?)bia, "record", 1)]);
    }

    [Fact]
    public async Task Export_Handler_AnswersACsvFileWithTheMonthInItsNameAndLogsAnExportReadPerPatient()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await FinanceSeed.AddSessionAsync(s, s.Provider, s.Patient, FinanceSeed.Local(2026, 11, 3), priceCents: 12345, ct: Ct);
        await FinanceSeed.AddSessionAsync(s, s.Provider, s.Patient, FinanceSeed.Local(2026, 12, 3), ct: Ct);
        await using var db = s.CreateDbContext();
        var log = new RecordingLog();
        var http = new DefaultHttpContext { RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider() };
        using var body = new MemoryStream();
        http.Response.Body = body;

        // Act
        var result = await FinanceEndpoints.ExportAsync(http, db, log, s.Provider, "2026-11", Now, Ct);
        await result.ExecuteAsync(http);

        // Assert
        http.Response.StatusCode.Should().Be(200);
        http.Response.ContentType.Should().Be("text/csv; charset=utf-8");
        http.Response.Headers.CacheControl.ToString().Should().Be("no-store");
        http.Response.Headers.ContentDisposition.ToString().Should().Contain("financeiro-2026-11.csv");
        var bytes = body.ToArray();
        bytes.Take(3).Should().Equal(0xEF, 0xBB, 0xBF);
        System.Text.Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3).Should().Be(
            "Data;Paciente;Tipo;Valor;Situação;Pago em;Forma;Guia\r\n03/11/2026;Ana Silva;Particular;123,45;A receber;;;\r\n");
        log.Reads.Select(r => (r.PatientId, r.Resource)).Should().Equal((s.Patient, "export"));
    }

    private sealed class RecordingLog : IAccessLogWriter
    {
        public List<AccessRead> Reads { get; } = [];

        public Task WriteAsync(AccessRead read, CancellationToken ct)
        {
            Reads.Add(read);
            return Task.CompletedTask;
        }
    }
}
