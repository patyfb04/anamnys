using System.Net;
using System.Net.Http.Json;
using Anamnys.Server.Data.Entities;
using Anamnys.Server.Finance;
using Anamnys.Server.Patients;
using Anamnys.Tests.AccessLogs;
using Anamnys.Tests.Auth;
using Anamnys.Tests.Tiss;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Tests.Finance;

using static FinanceSeed;
using Appointments = Anamnys.Server.Appointments.Appointments;

// design/specs/2026-12-17-session-receipts-design.md §2, §3, §5 on a scratch database from the bootstrap script: the patient's CPF and
// payer, marking and clearing the Receita Saúde receipt (one session and in bulk), the receipt cleared when the session leaves
// paid, and the handlers' answers. Now is Tuesday 2026-11-10, 12:00 in São Paulo.
[Collection(SharedAppHostCollection.Name)]
public class ReceiptTests(SharedAppHostFixture fixture)
{
    private const string AnyId = "00000000-0000-0000-0000-000000000001";
    private const string Cpf1 = "52998224725";
    private const string Cpf2 = "11144477735";
    private static readonly DateTimeOffset Now = TissScene.Now;
    private static readonly DateOnly Today = TissScene.Today;
    private static readonly DateOnly Birth = new(1990, 1, 2);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("PUT", "/api/phi/appointments/" + AnyId + "/receipt")]
    [InlineData("POST", "/api/phi/finance/receipts/mark")]
    public async Task Routes_WithoutSession_Return401(string method, string path)
    {
        // Arrange
        using var client = new HttpClient { BaseAddress = TissHttp.ProviderBaseAddress };
        await BrowserSession.WaitForDevServerAsync(client, "/provider/", Ct);
        using var request = new HttpRequestMessage(new HttpMethod(method), path) { Content = JsonContent.Create(new { }) };

        // Act
        using var response = await client.SendAsync(request, Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task RouteTable_ReceiptMutations_DeclareNothing()
    {
        // Arrange
        var endpoints = await ReadLogCoverageTests.PhiEndpointsAsync();

        // Act
        var receipts = endpoints.Where(e => e.Route is "/api/phi/appointments/{appointmentId:guid}/receipt" or "/api/phi/finance/receipts/mark").ToList();

        // Assert
        receipts.Select(e => (e.Method, e.Route, e.NoReadLog, e.LogsRead)).Should().BeEquivalentTo(
        [
            ("PUT", "/api/phi/appointments/{appointmentId:guid}/receipt", (string?)null, (string?)null),
            ("POST", "/api/phi/finance/receipts/mark", (string?)null, (string?)null),
        ]);
    }

    // ---- Patient fields ----

    [Fact]
    public async Task Patient_CreateUpdateAndRead_RoundTripsTheCpfAndThePayer_StoredBare()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        var create = new CreatePatientRequest("Ana", "Souza", "ana@example.com", Birth, null, null, null, null, "529.982.247-25", " Maria Souza ", "111.444.777-35");

        // Act
        var id = await PatientRecords.CreateAsync(db, s.Provider, create, Now, Ct);
        var created = await PatientRecords.GetAsync(db, s.Provider, id, Now, Ct);
        await PatientRecords.UpdateAsync(db, s.Provider, id, new UpdatePatientRequest("Ana", "Souza", "ana@example.com", Birth, null, Cpf2), Now, Ct);
        var updated = await PatientRecords.GetAsync(db, s.Provider, id, Now, Ct);

        // Assert
        create.Validate(Today).Should().BeEmpty();
        (created!.Cpf, created.PayerName, created.PayerCpf).Should().Be((Cpf1, "Maria Souza", Cpf2));
        (updated!.Cpf, updated.PayerName, updated.PayerCpf).Should().Be((Cpf2, null, null), "the update replaces the fields as a whole");
        await using var read = s.CreateDbContext();
        (await read.Patients.AsNoTracking().SingleAsync(p => p.Id == id, Ct)).Cpf.Should().Be(Cpf2);
    }

    [Fact]
    public void Validate_InvalidCpfOrHalfAPayer_ReturnsFieldErrors()
    {
        // Arrange
        UpdatePatientRequest Update(string? cpf, string? payerName, string? payerCpf) =>
            new("Ana", "Souza", "ana@example.com", Birth, null, cpf, payerName, payerCpf);

        // Act
        var badCpf = Update("52998224726", null, null).Validate(Today);
        var badPayerCpf = Update(null, "Maria", "11111111111").Validate(Today);
        var nameOnly = Update(null, "Maria", null).Validate(Today);
        var cpfOnly = Update(null, null, Cpf2).Validate(Today);
        var longName = Update(null, new string('a', 201), Cpf2).Validate(Today);
        var blanks = Update("  ", " ", "").Validate(Today);
        var ok = Update("529.982.247-25", "Maria", "111.444.777-35").Validate(Today);

        // Assert
        badCpf.Should().ContainKey("cpf").WhoseValue.Should().Equal("CPF inválido.");
        badPayerCpf.Should().ContainKey("payerCpf").WhoseValue.Should().Equal("CPF inválido.");
        nameOnly.Keys.Should().Equal("payerCpf");
        cpfOnly.Keys.Should().Equal("payerName");
        longName.Keys.Should().Equal("payerName");
        blanks.Should().BeEmpty();
        ok.Should().BeEmpty();
    }

    [Fact]
    public async Task Patient_Checks_RefuseABadCpfAndHalfAPayer()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);

        // Act
        var formatted = () => s.Db.ExecuteAsync("""UPDATE "Patients" SET "Cpf" = '529.982.247-25' WHERE "Id" = @p""", Ct, ("p", s.Patient));
        var halfPayer = () => s.Db.ExecuteAsync("""UPDATE "Patients" SET "PayerName" = 'Maria' WHERE "Id" = @p""", Ct, ("p", s.Patient));

        // Assert
        await formatted.Should().ThrowAsync<Npgsql.PostgresException>();
        await halfPayer.Should().ThrowAsync<Npgsql.PostgresException>();
    }

    // ---- Marking one session ----

    private static int _slot;

    // A distinct hour on 2026-11-03 per call, so the sessions of one provider never overlap.
    private static DateTimeOffset Slot() => Local(2026, 11, 3, 0).AddMinutes(Interlocked.Increment(ref _slot) % 20 * 70);

    private static Task<Guid> PaidAsync(TissScene s, Guid? provider = null, Guid? patient = null, string paidOn = "2026-11-05", string? billingType = "particular") =>
        AddSessionAsync(s, provider ?? s.Provider, patient ?? s.Patient, Slot(), billingType: billingType,
            paymentStatus: billingType == "particular" ? "paid" : null, paidOn: billingType == "particular" ? DateOnly.Parse(paidOn) : null,
            method: billingType == "particular" ? "pix" : null, ct: Ct);

    private static async Task<FinanceResult> SetReceiptAsync(TissScene s, Guid id, DateOnly? issuedOn, Guid? provider = null)
    {
        await using var db = s.CreateDbContext();
        return await FinanceService.SetReceiptAsync(db, provider ?? s.Provider, id, issuedOn, Now, Ct);
    }

    private static async Task<List<AppointmentHistoryEntry>> ReceiptHistoryAsync(TissScene s, Guid id)
    {
        await using var db = s.CreateDbContext();
        return await db.AppointmentHistory.AsNoTracking()
            .Where(h => h.AppointmentId == id && (h.Action == "receipt_issued" || h.Action == "receipt_cleared"))
            .OrderBy(h => h.At).ThenBy(h => h.Action).ToListAsync(Ct);
    }

    private static async Task<DateOnly?> ReceiptOfAsync(TissScene s, Guid id)
    {
        await using var db = s.CreateDbContext();
        return (await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == id, Ct)).ReceiptIssuedOn;
    }

    [Fact]
    public async Task SetReceipt_PaidParticularSession_StoresTheDateAndWritesReceiptIssued()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var id = await PaidAsync(s);

        // Act
        var result = await SetReceiptAsync(s, id, new DateOnly(2026, 11, 8));

        // Assert
        result.Outcome.Should().Be(FinanceOutcome.Ok);
        result.Finance!.ReceiptIssuedOn.Should().Be(new DateOnly(2026, 11, 8));
        (await ReceiptOfAsync(s, id)).Should().Be(new DateOnly(2026, 11, 8));
        var rows = await ReceiptHistoryAsync(s, id);
        rows.Should().ContainSingle().Which.Should().Match<AppointmentHistoryEntry>(h =>
            h.Action == "receipt_issued" && h.Detail == "2026-11-08" && h.ToPayment == "paid" && h.ActorType == "provider");
    }

    [Fact]
    public async Task SetReceipt_NullIssuedOn_ClearsAndWritesReceiptCleared_AndARepeatWritesNothing()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var id = await PaidAsync(s);
        await SetReceiptAsync(s, id, new DateOnly(2026, 11, 8));

        // Act
        var same = await SetReceiptAsync(s, id, new DateOnly(2026, 11, 8));
        var cleared = await SetReceiptAsync(s, id, null);
        var again = await SetReceiptAsync(s, id, null);

        // Assert
        (same.Outcome, cleared.Outcome, again.Outcome).Should().Be((FinanceOutcome.Ok, FinanceOutcome.Ok, FinanceOutcome.Ok));
        cleared.Finance!.ReceiptIssuedOn.Should().BeNull();
        (await ReceiptOfAsync(s, id)).Should().BeNull();
        (await ReceiptHistoryAsync(s, id)).Select(h => (h.Action, h.Detail)).Should().Equal(("receipt_cleared", "2026-11-08"), ("receipt_issued", "2026-11-08"));
    }

    [Fact]
    public async Task SetReceipt_NotPaidOrConvenio_Returns400AndChangesNothing()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var pending = await AddSessionAsync(s, s.Provider, s.Patient, Slot(), ct: Ct);
        var exempt = await AddSessionAsync(s, s.Provider, s.Patient, Slot(), paymentStatus: "exempt", ct: Ct);
        var convenio = await PaidAsync(s, billingType: "convenio");

        // Act
        var results = new[] { await SetReceiptAsync(s, pending, Today), await SetReceiptAsync(s, exempt, Today), await SetReceiptAsync(s, convenio, Today) };

        // Assert
        results.Should().OnlyContain(r => r.Outcome == FinanceOutcome.Invalid && r.Errors!.ContainsKey("receipt"));
        (await ReceiptOfAsync(s, pending)).Should().BeNull();
        (await ReceiptHistoryAsync(s, pending)).Should().BeEmpty();
    }

    [Fact]
    public async Task SetReceipt_DateOutsidePaidOnToTomorrow_Returns400OnIssuedOn()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var id = await PaidAsync(s, paidOn: "2026-11-05");

        // Act
        var beforePayment = await SetReceiptAsync(s, id, new DateOnly(2026, 11, 4));
        var onPaymentDay = await SetReceiptAsync(s, id, new DateOnly(2026, 11, 5));
        var tomorrow = await SetReceiptAsync(s, id, Today.AddDays(1));
        var dayAfterTomorrow = await SetReceiptAsync(s, id, Today.AddDays(2));

        // Assert
        beforePayment.Outcome.Should().Be(FinanceOutcome.Invalid);
        beforePayment.Errors!.Keys.Should().Equal("issuedOn");
        onPaymentDay.Outcome.Should().Be(FinanceOutcome.Ok);
        tomorrow.Outcome.Should().Be(FinanceOutcome.Ok);
        dayAfterTomorrow.Outcome.Should().Be(FinanceOutcome.Invalid);
        (await ReceiptOfAsync(s, id)).Should().Be(Today.AddDays(1));
    }

    [Fact]
    public async Task SetReceipt_ForeignOrMissingAppointment_ReturnsNotFound()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var foreign = await PaidAsync(s, s.OtherProvider, s.OtherPatient);

        // Act
        var scoped = await SetReceiptAsync(s, foreign, Today);
        var missing = await SetReceiptAsync(s, Guid.NewGuid(), Today);

        // Assert
        (scoped.Outcome, missing.Outcome).Should().Be((FinanceOutcome.NotFound, FinanceOutcome.NotFound));
        (await ReceiptOfAsync(s, foreign)).Should().BeNull();
    }

    [Fact]
    public async Task SetReceipt_ArchivedPatient_IsRefusedWith409Archived_ForMarkingAndClearing()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var id = await PaidAsync(s);
        await SetReceiptAsync(s, id, Today);
        await s.Db.ExecuteAsync("""UPDATE "Patients" SET "ArchivedAt" = now() WHERE "Id" = @p""", Ct, ("p", s.Patient));
        await using var db = s.CreateDbContext();

        // Act
        var mark = await TissHttp.ExecuteAsync(http => FinanceEndpoints.SetReceiptAsync(http, db, s.Provider, id, new ReceiptRequest(Today.AddDays(1)), Now, Ct));
        var clear = await TissHttp.ExecuteAsync(http => FinanceEndpoints.SetReceiptAsync(http, db, s.Provider, id, new ReceiptRequest(null), Now, Ct));

        // Assert
        (mark.Status, mark.Code).Should().Be((409, "archived"));
        (clear.Status, clear.Code).Should().Be((409, "archived"));
        (await ReceiptOfAsync(s, id)).Should().Be(Today);
    }

    [Fact]
    public async Task SetReceipt_Handler_AnswersByOutcome_WithNoStore()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var paid = await PaidAsync(s);
        var pending = await AddSessionAsync(s, s.Provider, s.Patient, Slot(), ct: Ct);
        await using var db = s.CreateDbContext();

        // Act
        var ok = await TissHttp.ExecuteAsync(http => FinanceEndpoints.SetReceiptAsync(http, db, s.Provider, paid, new ReceiptRequest(Today), Now, Ct));
        var bad = await TissHttp.ExecuteAsync(http => FinanceEndpoints.SetReceiptAsync(http, db, s.Provider, pending, new ReceiptRequest(Today), Now, Ct));
        var missing = await TissHttp.ExecuteAsync(http => FinanceEndpoints.SetReceiptAsync(http, db, s.Provider, Guid.NewGuid(), new ReceiptRequest(Today), Now, Ct));

        // Assert
        ok.Status.Should().Be(200);
        ok.CacheControl.Should().Be("no-store");
        ok.Json.GetProperty("receiptIssuedOn").GetString().Should().Be("2026-11-10");
        bad.Status.Should().Be(400);
        bad.Json.GetProperty("errors").EnumerateObject().Select(p => p.Name).Should().Equal("receipt");
        missing.Status.Should().Be(404);
    }

    // ---- Leaving paid clears the receipt ----

    private static async Task<Guid> IssuedAsync(TissScene s)
    {
        var id = await PaidAsync(s);
        await SetReceiptAsync(s, id, new DateOnly(2026, 11, 8));
        return id;
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("exempt")]
    public async Task Update_PaidBackToPendingOrExempt_ClearsTheReceiptWithAReceiptClearedRow(string status)
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var id = await IssuedAsync(s);
        await using var db = s.CreateDbContext();

        // Act
        var result = await FinanceService.UpdateAsync(db, s.Provider, id, new FinanceUpdate(null, null, status, null, null), Now, Ct);

        // Assert
        result.Outcome.Should().Be(FinanceOutcome.Ok);
        result.Finance!.ReceiptIssuedOn.Should().BeNull();
        (await ReceiptOfAsync(s, id)).Should().BeNull();
        var cleared = (await ReceiptHistoryAsync(s, id)).Single(h => h.Action == "receipt_cleared");
        (cleared.Detail, cleared.FromPayment, cleared.ToPayment).Should().Be(("2026-11-08", "paid", status));
    }

    [Fact]
    public async Task Update_ParticularToConvenio_ClearsTheReceipt()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var id = await IssuedAsync(s);
        await using var db = s.CreateDbContext();

        // Act
        var result = await FinanceService.UpdateAsync(db, s.Provider, id, new FinanceUpdate("convenio", null, null, null, null), Now, Ct);

        // Assert
        result.Outcome.Should().Be(FinanceOutcome.Ok);
        (await ReceiptOfAsync(s, id)).Should().BeNull();
        (await ReceiptHistoryAsync(s, id)).Select(h => h.Action).Should().Equal("receipt_cleared", "receipt_issued");
    }

    [Fact]
    public async Task Update_PaidSessionStaysPaidWithAnotherMethod_KeepsTheReceipt()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var id = await IssuedAsync(s);
        await using var db = s.CreateDbContext();

        // Act
        var result = await FinanceService.UpdateAsync(db, s.Provider, id, new FinanceUpdate(null, null, null, null, "cash"), Now, Ct);

        // Assert
        result.Outcome.Should().Be(FinanceOutcome.Ok);
        (await ReceiptOfAsync(s, id)).Should().Be(new DateOnly(2026, 11, 8));
        (await ReceiptHistoryAsync(s, id)).Should().ContainSingle(h => h.Action == "receipt_issued");
    }

    [Fact]
    public async Task Update_PaidOnMovedAfterTheReceiptDate_ClearsTheReceiptWithAReceiptClearedRow()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var id = await IssuedAsync(s);
        await using var db = s.CreateDbContext();

        // Act
        var result = await FinanceService.UpdateAsync(db, s.Provider, id, new FinanceUpdate(null, null, null, new DateOnly(2026, 11, 9), null), Now, Ct);

        // Assert
        result.Outcome.Should().Be(FinanceOutcome.Ok);
        result.Finance!.PaidOn.Should().Be(new DateOnly(2026, 11, 9));
        (await ReceiptOfAsync(s, id)).Should().BeNull();
        (await ReceiptHistoryAsync(s, id)).Single(h => h.Action == "receipt_cleared").Detail.Should().Be("2026-11-08");
    }

    [Fact]
    public async Task Update_PaidOnMovedButNotAfterTheReceiptDate_KeepsTheReceipt()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var id = await IssuedAsync(s);
        await using var db = s.CreateDbContext();

        // Act
        await FinanceService.UpdateAsync(db, s.Provider, id, new FinanceUpdate(null, null, null, new DateOnly(2026, 11, 8), null), Now, Ct);

        // Assert
        (await ReceiptOfAsync(s, id)).Should().Be(new DateOnly(2026, 11, 8));
    }

    [Fact]
    public async Task SetReceipt_DiscardedPatient_IsRefusedForMarkingAndClearing()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var id = await IssuedAsync(s);
        await s.Db.ExecuteAsync("""UPDATE "Patients" SET "DiscardedAt" = now() WHERE "Id" = @p""", Ct, ("p", s.Patient));

        // Act
        var mark = await SetReceiptAsync(s, id, Today);
        var clear = await SetReceiptAsync(s, id, null);

        // Assert
        (mark.Outcome, clear.Outcome).Should().Be((FinanceOutcome.Invalid, FinanceOutcome.Invalid));
        (await ReceiptOfAsync(s, id)).Should().Be(new DateOnly(2026, 11, 8));
    }

    [Fact]
    public async Task MarkReceipts_Exactly500Ids_IsAccepted()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var id = await PaidAsync(s);
        var ids = new[] { id }.Concat(Enumerable.Repeat(id, 499)).ToArray();

        // Act
        var answer = await MarkAsync(s, new MarkReceiptsRequest(ids, Today));

        // Assert
        answer.Status.Should().Be(200);
        answer.Json.GetProperty("updated").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task AppointmentList_CarriesReceiptIssuedOn()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var id = await IssuedAsync(s);
        await using var db = s.CreateDbContext();

        // Act
        var list = await Appointments.ListAsync(db, s.Provider, Local(2026, 11, 1), Local(2026, 11, 30), [], Ct);

        // Assert
        list.Items.Single(i => i.Id == id).ReceiptIssuedOn.Should().Be(new DateOnly(2026, 11, 8));
    }

    // ---- Bulk ----

    private static async Task<Answer> MarkAsync(TissScene s, MarkReceiptsRequest request)
    {
        await using var db = s.CreateDbContext();
        return await TissHttp.ExecuteAsync(http => FinanceEndpoints.MarkReceiptsAsync(http, db, s.Provider, request, Now, Ct));
    }

    [Fact]
    public async Task MarkReceipts_PaidParticularSessions_MarksAllWithOneRowEach_AndSkipsTheAlreadyMarked()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var a = await PaidAsync(s);
        var b = await PaidAsync(s);
        var already = await PaidAsync(s);
        await SetReceiptAsync(s, already, Today);

        // Act
        var answer = await MarkAsync(s, new MarkReceiptsRequest([a, b, already], Today));

        // Assert
        answer.Status.Should().Be(200);
        answer.CacheControl.Should().Be("no-store");
        answer.Json.GetProperty("updated").GetInt32().Should().Be(2);
        (await ReceiptOfAsync(s, a)).Should().Be(Today);
        (await ReceiptOfAsync(s, b)).Should().Be(Today);
        (await ReceiptHistoryAsync(s, a)).Should().ContainSingle().Which.Detail.Should().Be("2026-11-10");
        (await ReceiptHistoryAsync(s, already)).Should().ContainSingle();
    }

    [Fact]
    public async Task MarkReceipts_OneBadId_IsAllOrNothing_AndReturnsTheBadIds()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var good = await PaidAsync(s);
        var pending = await AddSessionAsync(s, s.Provider, s.Patient, Slot(), ct: Ct);
        var convenio = await PaidAsync(s, billingType: "convenio");
        var foreign = await PaidAsync(s, s.OtherProvider, s.OtherPatient);
        var paidLater = await PaidAsync(s, paidOn: "2026-11-09");
        var date = new DateOnly(2026, 11, 8);

        // Act
        var answer = await MarkAsync(s, new MarkReceiptsRequest([good, pending, convenio, foreign, paidLater, Guid.NewGuid()], date));

        // Assert
        answer.Status.Should().Be(400);
        var bad = answer.Json.GetProperty("errors").GetProperty("appointmentIds").EnumerateArray().Select(e => e.GetString()).ToList();
        bad.Should().BeEquivalentTo(new[] { pending, convenio, foreign, paidLater }.Select(i => i.ToString()).Append(bad.Last()));
        bad.Should().HaveCount(5);
        (await ReceiptOfAsync(s, good)).Should().BeNull();
    }

    [Fact]
    public async Task MarkReceipts_ArchivedPatient_IsRejected()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var archived = await PaidAsync(s);
        await s.Db.ExecuteAsync("""UPDATE "Patients" SET "ArchivedAt" = now() WHERE "Id" = @p""", Ct, ("p", s.Patient));

        // Act
        var a = await MarkAsync(s, new MarkReceiptsRequest([archived], Today));

        // Assert
        a.Status.Should().Be(400);
        (await ReceiptOfAsync(s, archived)).Should().BeNull();
    }

    [Fact]
    public async Task MarkReceipts_BadRequest_Returns400WithFieldErrors()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var id = await PaidAsync(s);

        // Act
        var empty = await MarkAsync(s, new MarkReceiptsRequest([], null));
        var tooMany = await MarkAsync(s, new MarkReceiptsRequest([.. Enumerable.Range(0, 501).Select(_ => Guid.NewGuid())], Today));
        var future = await MarkAsync(s, new MarkReceiptsRequest([id], Today.AddDays(2)));
        var ancient = await MarkAsync(s, new MarkReceiptsRequest([id], new DateOnly(1999, 12, 31)));
        var tomorrow = await MarkAsync(s, new MarkReceiptsRequest([id], Today.AddDays(1)));

        // Assert
        Fields(empty).Should().BeEquivalentTo("appointmentIds", "issuedOn");
        Fields(tooMany).Should().Equal("appointmentIds");
        Fields(future).Should().Equal("issuedOn");
        Fields(ancient).Should().Equal("issuedOn");
        tomorrow.Status.Should().Be(200);

        static IEnumerable<string> Fields(Answer a) => a.Json.GetProperty("errors").EnumerateObject().Select(p => p.Name);
    }
}
