using System.Net;
using Anamnys.Server.AccessLogs;
using Anamnys.Server.Finance;
using Anamnys.Tests.AccessLogs;
using Anamnys.Tests.Auth;
using Anamnys.Tests.Tiss;
using FluentAssertions;

namespace Anamnys.Tests.Finance;

using static FinanceSeed;

// design/specs/2026-12-17-session-receipts-design.md §2, §3, §5 on a scratch database: the "Recibos a emitir" list and the patient's
// paid list, their handlers (no-store, read log) and their route declarations. Now is Tuesday 2026-11-10, 12:00 in São Paulo.
[Collection(SharedAppHostCollection.Name)]
public class ReceiptListTests(SharedAppHostFixture fixture)
{
    private const string AnyId = "00000000-0000-0000-0000-000000000001";
    private static readonly DateTimeOffset Now = TissScene.Now;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static int _slot;

    // A distinct 70-minute slot on 2026-11-03 per call, so the sessions of one provider never overlap.
    private static DateTimeOffset Slot() => Local(2026, 11, 3, 0).AddMinutes(Interlocked.Increment(ref _slot) % 20 * 70);

    private static Task<Guid> PaidAsync(
        TissScene s, Guid? provider = null, Guid? patient = null, string paidOn = "2026-11-05", DateTimeOffset? at = null) =>
        AddSessionAsync(s, provider ?? s.Provider, patient ?? s.Patient, at ?? Slot(), paymentStatus: "paid", paidOn: DateOnly.Parse(paidOn),
            method: "pix", ct: Ct);

    [Theory]
    [InlineData("GET", "/api/phi/finance/receipts")]
    [InlineData("GET", "/api/phi/patients/" + AnyId + "/finance/paid")]
    public async Task Routes_WithoutSession_Return401(string method, string path)
    {
        // Arrange
        using var client = new HttpClient { BaseAddress = TissHttp.ProviderBaseAddress };
        await BrowserSession.WaitForDevServerAsync(client, "/provider/", Ct);
        using var request = new HttpRequestMessage(new HttpMethod(method), path);

        // Act
        using var response = await client.SendAsync(request, Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task RouteTable_ReceiptReads_DeclareNoReadLogList()
    {
        // Arrange
        var endpoints = await ReadLogCoverageTests.PhiEndpointsAsync();

        // Act
        var reads = endpoints.Where(e => e.Route is "/api/phi/finance/receipts" or "/api/phi/patients/{patientId:guid}/finance/paid").ToList();

        // Assert
        reads.Select(e => (e.Method, e.Route, e.NoReadLog, e.LogsRead)).Should().BeEquivalentTo(
        [
            ("GET", "/api/phi/finance/receipts", (string?)"list", (string?)null),
            ("GET", "/api/phi/patients/{patientId:guid}/finance/paid", (string?)"list", (string?)null),
        ]);
    }

    [Fact]
    public async Task Receipts_ListsPaidParticularSessionsWithoutAReceipt_OldestPaymentFirst()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await s.Db.ExecuteAsync("""UPDATE "Patients" SET "Cpf" = '52998224725', "PayerName" = 'Maria', "PayerCpf" = '11144477735' WHERE "Id" = @p""", Ct, ("p", s.Patient));
        var bia = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);
        var late = await PaidAsync(s, paidOn: "2026-11-09");
        var earlyLaterStart = await PaidAsync(s, paidOn: "2026-11-04", at: Local(2026, 11, 2, 15));
        var earlyEarlierStart = await PaidAsync(s, paidOn: "2026-11-04", at: Local(2026, 11, 2, 9));
        var biaSession = await PaidAsync(s, patient: bia, paidOn: "2026-11-06");
        var issued = await PaidAsync(s, paidOn: "2026-11-05");
        await s.Db.ExecuteAsync("""UPDATE "Appointments" SET "ReceiptIssuedOn" = '2026-11-08' WHERE "Id" = @a""", Ct, ("a", issued));
        await AddSessionAsync(s, s.Provider, s.Patient, Slot(), paymentStatus: "pending", ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Slot(), paymentStatus: "exempt", ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Slot(), billingType: "convenio", priceCents: null, paymentStatus: null, ct: Ct);
        await using var db = s.CreateDbContext();

        // Act
        var view = await FinanceQueries.ReceiptsAsync(db, s.Provider, null, Ct);

        // Assert
        view.Total.Should().Be(4);
        view.Sessions.Select(x => x.AppointmentId).Should().Equal(earlyEarlierStart, earlyLaterStart, biaSession, late);
        view.Sessions[0].Should().Be(new ReceiptSession(
            earlyEarlierStart, s.Patient, "Ana Silva", Local(2026, 11, 2, 9), 15000, new DateOnly(2026, 11, 4), "pix",
            "52998224725", "Maria", "11144477735", false));
        view.Sessions.Single(x => x.AppointmentId == biaSession).Should().Match<ReceiptSession>(x =>
            x.PatientCpf == null && x.PayerName == null && x.PayerCpf == null);
    }

    [Fact]
    public async Task Receipts_OtherProviderDiscardedAndArchivedPatients_AreScopedExcludedAndFlagged()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var archived = await s.Db.AddPatientAsync(s.Provider, "Arq", Ct);
        var discarded = await s.Db.AddPatientAsync(s.Provider, "Desc", Ct);
        var mine = await PaidAsync(s);
        var archivedSession = await PaidAsync(s, patient: archived);
        await PaidAsync(s, patient: discarded);
        await PaidAsync(s, provider: s.OtherProvider, patient: s.OtherPatient);
        await s.Db.MarkDiscardedAsync(discarded, Now, Ct);
        await s.Db.ExecuteAsync("""UPDATE "Patients" SET "ArchivedAt" = now() WHERE "Id" = @p""", Ct, ("p", archived));
        await using var db = s.CreateDbContext();

        // Act
        var view = await FinanceQueries.ReceiptsAsync(db, s.Provider, null, Ct);
        var filtered = await FinanceQueries.ReceiptsAsync(db, s.Provider, archived, Ct);

        // Assert
        view.Sessions.Select(x => (x.AppointmentId, x.Archived)).Should().BeEquivalentTo([(mine, false), (archivedSession, true)]);
        filtered.Sessions.Select(x => x.AppointmentId).Should().Equal(archivedSession);
    }

    [Fact]
    public async Task Receipts_Handler_ReturnsTheListNoStoreAndLogsOneRecordReadPerPatient()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var bia = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);
        await PaidAsync(s);
        await PaidAsync(s);
        await PaidAsync(s, patient: bia);
        await using var db = s.CreateDbContext();
        var log = new RecordingLog();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => FinanceEndpoints.GetReceiptsAsync(http, db, log, s.Provider, null, Now, Ct));

        // Assert
        answer.Status.Should().Be(200);
        answer.CacheControl.Should().Be("no-store");
        answer.Json.GetProperty("total").GetInt32().Should().Be(3);
        answer.Json.GetProperty("sessions")[0].GetProperty("patientCpf").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        log.Reads.Select(r => (r.PatientId, r.Resource)).Should().BeEquivalentTo([(s.Patient, "record"), (bia, "record")]);
    }

    [Fact]
    public async Task Receipts_HandlerWithPatientFilter_LogsThatPatientEvenWhenNothingIsListed()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        var log = new RecordingLog();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => FinanceEndpoints.GetReceiptsAsync(http, db, log, s.Provider, s.Patient, Now, Ct));

        // Assert
        answer.Json.GetProperty("total").GetInt32().Should().Be(0);
        log.Reads.Select(r => (r.PatientId, r.Resource)).Should().Equal([(s.Patient, "record")]);
    }

    [Fact]
    public async Task Paid_ListsThePatientsPaidParticularSessionsInTheWindow_NewestPaymentFirst()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var recent = await PaidAsync(s, paidOn: "2026-11-09");
        var older = await PaidAsync(s, paidOn: "2026-02-10");
        await PaidAsync(s, paidOn: "2025-11-09");
        var edge = await PaidAsync(s, paidOn: "2025-11-10");
        var issued = await PaidAsync(s, paidOn: "2026-03-01");
        await s.Db.ExecuteAsync("""UPDATE "Appointments" SET "ReceiptIssuedOn" = '2026-03-02' WHERE "Id" = @a""", Ct, ("a", issued));
        await AddSessionAsync(s, s.Provider, s.Patient, Slot(), paymentStatus: "pending", ct: Ct);
        await AddSessionAsync(s, s.Provider, s.Patient, Slot(), billingType: "convenio", priceCents: null, paymentStatus: null, ct: Ct);
        await PaidAsync(s, provider: s.OtherProvider, patient: s.OtherPatient);
        await using var db = s.CreateDbContext();

        // Act
        var twelve = await FinanceQueries.PaidAsync(db, s.Provider, s.Patient, 12, Now, Ct);
        var three = await FinanceQueries.PaidAsync(db, s.Provider, s.Patient, 3, Now, Ct);

        // Assert
        twelve!.Sessions.Select(x => x.AppointmentId).Should().Equal(recent, issued, older, edge);
        twelve.Sessions.Single(x => x.AppointmentId == issued).ReceiptIssuedOn.Should().Be(new DateOnly(2026, 3, 2));
        twelve.Sessions[0].Should().Be(new PatientPaidSession(recent, twelve.Sessions[0].StartsAt, 15000, new DateOnly(2026, 11, 9), "pix", null));
        three!.Sessions.Select(x => x.AppointmentId).Should().Equal(recent);
        twelve.Archived.Should().BeFalse();
    }

    [Fact]
    public async Task Paid_OtherProvidersOrDiscardedPatient_IsNull_AndAnArchivedOneIsFlagged()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var archived = await s.Db.AddPatientAsync(s.Provider, "Arq", Ct);
        var discarded = await s.Db.AddPatientAsync(s.Provider, "Desc", Ct);
        await s.Db.MarkDiscardedAsync(discarded, Now, Ct);
        await s.Db.ExecuteAsync("""UPDATE "Patients" SET "ArchivedAt" = now() WHERE "Id" = @p""", Ct, ("p", archived));
        await using var db = s.CreateDbContext();

        // Act
        var foreign = await FinanceQueries.PaidAsync(db, s.Provider, s.OtherPatient, 12, Now, Ct);
        var gone = await FinanceQueries.PaidAsync(db, s.Provider, discarded, 12, Now, Ct);
        var archivedView = await FinanceQueries.PaidAsync(db, s.Provider, archived, 12, Now, Ct);

        // Assert
        foreign.Should().BeNull();
        gone.Should().BeNull();
        archivedView!.Archived.Should().BeTrue();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(37)]
    [InlineData(-1)]
    public async Task Paid_HandlerWithMonthsOutOfRange_Returns400AndLogsNothing(int months)
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        var log = new RecordingLog();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => FinanceEndpoints.GetPaidAsync(http, db, log, s.Provider, s.Patient, months, Now, Ct));

        // Assert
        answer.Status.Should().Be(400);
        answer.Json.GetProperty("errors").TryGetProperty("months", out _).Should().BeTrue();
        log.Reads.Should().BeEmpty();
    }

    [Fact]
    public async Task Paid_Handler_ReturnsTheViewNoStoreAndLogsOneRecordRead_AndUnknownPatientIs404()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await PaidAsync(s, paidOn: "2026-11-09");
        await using var db = s.CreateDbContext();
        var log = new RecordingLog();

        // Act
        var ok = await TissHttp.ExecuteAsync(http => FinanceEndpoints.GetPaidAsync(http, db, log, s.Provider, s.Patient, null, Now, Ct));
        var foreign = await TissHttp.ExecuteAsync(http => FinanceEndpoints.GetPaidAsync(http, db, log, s.Provider, s.OtherPatient, null, Now, Ct));

        // Assert
        ok.Status.Should().Be(200);
        ok.CacheControl.Should().Be("no-store");
        ok.Json.GetProperty("sessions").GetArrayLength().Should().Be(1);
        foreign.Status.Should().Be(404);
        foreign.CacheControl.Should().Be("no-store");
        log.Reads.Select(r => (r.PatientId, r.Resource)).Should().Equal([(s.Patient, "record")]);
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
