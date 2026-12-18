using System.Net;
using System.Net.Http.Json;
using Anamnys.Server.AccessLogs;
using Anamnys.Server.DocumentReading;
using Anamnys.Server.Email;
using Anamnys.Server.Finance;
using Anamnys.Tests.AccessLogs;
using Anamnys.Tests.Auth;
using Anamnys.Tests.Notifications;
using Anamnys.Tests.Tiss;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Tests.Finance;

using static FinanceSeed;

// design/specs/2026-12-17-session-receipts-design.md §2, §3, §5 on a scratch database: the comprovante PDF (ids rules, content), its
// e-mail (attachment, no_email, failure, history) and the handlers' answers. Now is Tuesday 2026-11-10, 12:00 in São Paulo.
[Collection(SharedAppHostCollection.Name)]
public class ComprovanteTests(SharedAppHostFixture fixture)
{
    private const string AnyId = "00000000-0000-0000-0000-000000000001";
    private static readonly DateTimeOffset Now = TissScene.Now;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    static ComprovanteTests() => QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

    private static int _slot;

    // A distinct 70-minute slot on 2026-11-03 per call, so the sessions of one provider never overlap.
    private static DateTimeOffset Slot() => Local(2026, 11, 3, 0).AddMinutes(Interlocked.Increment(ref _slot) % 20 * 70);

    private static Task<Guid> PaidAsync(
        TissScene s, Guid? provider = null, Guid? patient = null, string paidOn = "2026-11-05", int? priceCents = 15000, string method = "pix",
        DateTimeOffset? at = null) =>
        AddSessionAsync(s, provider ?? s.Provider, patient ?? s.Patient, at ?? Slot(), priceCents: priceCents, paymentStatus: "paid",
            paidOn: DateOnly.Parse(paidOn), method: method, ct: Ct);

    private static string TextOf(byte[] pdf) =>
        System.Text.RegularExpressions.Regex.Replace(
            string.Join("\n", PdfTextReader.Read(pdf, 5, Ct).Pages.Select(p => p.Text)), @"\s+", " ");

    private static async Task<ComprovanteResult> BuildAsync(TissScene s, params Guid[] ids)
    {
        await using var db = s.CreateDbContext();
        return await ComprovanteService.BuildAsync(db, s.Provider, ids, Now, Ct);
    }

    private static async Task<ComprovanteResult> EmailAsync(TissScene s, IEmailSender? sender, params Guid[] ids)
    {
        await using var db = s.CreateDbContext();
        return await ComprovanteService.EmailAsync(db, sender, s.Provider, ids, Now, Ct);
    }

    private static Task SetPatientAsync(TissScene s, string column, string value) =>
        s.Db.ExecuteAsync($"""UPDATE "Patients" SET "{column}" = @v WHERE "Id" = @p""", Ct, ("v", value), ("p", s.Patient));

    private static async Task<List<string>> EmailedRowsAsync(TissScene s)
    {
        await using var db = s.CreateDbContext();
        var rows = await db.AppointmentHistory.AsNoTracking().Where(h => h.Action == "comprovante_emailed")
            .Select(h => new { h.AppointmentId, h.Detail }).ToListAsync(Ct);
        return [.. rows.Select(r => $"{r.AppointmentId}|{r.Detail}")];
    }

    [Theory]
    [InlineData("/api/phi/finance/comprovante")]
    [InlineData("/api/phi/finance/comprovante/email")]
    public async Task Routes_WithoutSession_Return401(string path)
    {
        // Arrange
        using var client = new HttpClient { BaseAddress = TissHttp.ProviderBaseAddress };
        await BrowserSession.WaitForDevServerAsync(client, "/provider/", Ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(new { appointmentIds = new[] { AnyId } }) };

        // Act
        using var response = await client.SendAsync(request, Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task RouteTable_ComprovanteRoutes_DeclareNoReadLogList()
    {
        // Arrange
        var endpoints = await ReadLogCoverageTests.PhiEndpointsAsync();

        // Act
        var routes = endpoints.Where(e => e.Route.StartsWith("/api/phi/finance/comprovante", StringComparison.Ordinal)).ToList();

        // Assert
        routes.Select(e => (e.Method, e.Route, e.NoReadLog, e.LogsRead)).Should().BeEquivalentTo(
        [
            ("POST", "/api/phi/finance/comprovante", (string?)"list", (string?)null),
            ("POST", "/api/phi/finance/comprovante/email", (string?)"list", (string?)null),
        ]);
    }

    [Fact]
    public async Task Build_PaidParticularSessions_RendersThePdfWithTheContentAndTheExactFooter()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await SetPatientAsync(s, "Cpf", "52998224725");
        var second = await PaidAsync(s, paidOn: "2026-11-06", priceCents: 20050, method: "card", at: Local(2026, 11, 4, 10));
        var first = await PaidAsync(s, paidOn: "2026-11-05", priceCents: 15000, method: "pix", at: Local(2026, 11, 2, 10));

        // Act
        var result = await BuildAsync(s, second, first);

        // Assert
        result.Outcome.Should().Be(ComprovanteOutcome.Ok);
        result.FileName.Should().Be("comprovante-2026-11-10.pdf");
        result.PatientId.Should().Be(s.Patient);
        System.Text.Encoding.ASCII.GetString(result.Pdf![..5]).Should().Be("%PDF-");
        var text = TextOf(result.Pdf!);
        text.Should().Contain("COMPROVANTE DE PAGAMENTO")
            .And.Contain("Dra. Teste, CRP 123456/06")
            .And.Contain("Paciente: Ana Silva")
            .And.Contain("CPF do paciente: 529.982.247-25")
            .And.Contain("02/11/2026").And.Contain("04/11/2026").And.Contain("05/11/2026").And.Contain("06/11/2026")
            .And.Contain("Pix").And.Contain("Cartão")
            .And.Contain("R$").And.Contain("350,50")
            .And.Contain("São Paulo, 10 de novembro de 2026")
            .And.Contain("Comprovante de pagamento sem valor fiscal. Para dedução no Imposto de Renda, utilize o recibo emitido pelo Receita Saúde.");
        text.IndexOf("02/11/2026", StringComparison.Ordinal).Should().BeLessThan(text.IndexOf("04/11/2026", StringComparison.Ordinal), "sessions go by date");
        text.Should().NotContain("Assinado").And.NotContain("nº");
    }

    [Fact]
    public async Task Build_PatientWithAPayer_ShowsThePayerAndNotThePatientsCpf()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await s.Db.ExecuteAsync("""UPDATE "Patients" SET "Cpf" = '52998224725', "PayerName" = 'Maria Souza', "PayerCpf" = '11144477735' WHERE "Id" = @p""", Ct, ("p", s.Patient));
        var id = await PaidAsync(s);

        // Act
        var result = await BuildAsync(s, id);

        // Assert
        var text = TextOf(result.Pdf!);
        text.Should().Contain("Pago por: Maria Souza, CPF 111.444.777-35").And.NotContain("529.982.247-25");
    }

    [Fact]
    public async Task Build_NoCpfNoCouncilNoCity_OmitsThoseLines()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await s.Db.ExecuteAsync("""UPDATE "Providers" SET "CouncilType" = NULL, "CouncilNumber" = NULL, "CouncilState" = NULL, "PracticeCity" = NULL WHERE "Id" = @p""", Ct, ("p", s.Provider));
        var id = await PaidAsync(s);

        // Act
        var result = await BuildAsync(s, id);

        // Assert
        var text = TextOf(result.Pdf!);
        text.Should().Contain("Profissional: Dra. Teste Paciente").And.NotContain("CPF").And.NotContain("CRP")
            .And.Contain(" 10 de novembro de 2026").And.NotContain("São Paulo");
    }

    [Fact]
    public async Task Build_InvalidIds_ReturnsTheBadOnesOrTheMixedPatientsError()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var bia = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);
        var discarded = await s.Db.AddPatientAsync(s.Provider, "Desc", Ct);
        var ok = await PaidAsync(s);
        var biaPaid = await PaidAsync(s, patient: bia);
        var pending = await AddSessionAsync(s, s.Provider, s.Patient, Slot(), paymentStatus: "pending", ct: Ct);
        var exempt = await AddSessionAsync(s, s.Provider, s.Patient, Slot(), paymentStatus: "exempt", ct: Ct);
        var convenio = await AddSessionAsync(s, s.Provider, s.Patient, Slot(), billingType: "convenio", priceCents: null, paymentStatus: null, ct: Ct);
        var foreign = await PaidAsync(s, provider: s.OtherProvider, patient: s.OtherPatient);
        var discardedPaid = await PaidAsync(s, patient: discarded);
        await s.Db.MarkDiscardedAsync(discarded, Now, Ct);

        // Act
        var badIds = await BuildAsync(s, ok, pending, exempt, convenio, foreign, discardedPaid, Guid.NewGuid());
        var mixed = await BuildAsync(s, ok, biaPaid);

        // Assert
        badIds.Outcome.Should().Be(ComprovanteOutcome.Invalid);
        badIds.Errors!["appointmentIds"].Should().HaveCount(6).And.Contain([pending.ToString(), exempt.ToString(), convenio.ToString(), foreign.ToString(), discardedPaid.ToString()])
            .And.NotContain(ok.ToString());
        mixed.Outcome.Should().Be(ComprovanteOutcome.Invalid);
        mixed.Errors!["appointmentIds"].Should().Equal("Escolha sessões de um único paciente.");
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(100, true)]
    [InlineData(101, false)]
    public void Validate_IdCount_AcceptsOneToOneHundred(int count, bool valid)
    {
        // Arrange
        var request = new ComprovanteRequest([.. Enumerable.Range(0, count).Select(_ => Guid.NewGuid())]);

        // Act
        var errors = request.Validate();

        // Assert
        (errors.Count == 0).Should().Be(valid);
    }

    [Fact]
    public void Validate_NullIds_Fails()
    {
        // Arrange
        var request = new ComprovanteRequest(null);

        // Act
        var errors = request.Validate();

        // Assert
        errors.Should().ContainKey("appointmentIds");
    }

    [Fact]
    public async Task Download_Handler_ReturnsThePdfNoStoreWithTheFileNameAndLogsOneRecordRead()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var a = await PaidAsync(s);
        var b = await PaidAsync(s);
        await using var db = s.CreateDbContext();
        var log = new RecordingLog();

        // Act
        var answer = await TissHttp.ExecuteAsync(http =>
            FinanceEndpoints.ComprovanteAsync(http, db, log, s.Provider, new ComprovanteRequest([a, b]), Now, Ct));

        // Assert
        answer.Status.Should().Be(200);
        answer.CacheControl.Should().Be("no-store");
        System.Text.Encoding.ASCII.GetString(answer.Bytes[..5]).Should().Be("%PDF-");
        log.Reads.Select(r => (r.PatientId, r.Resource)).Should().Equal([(s.Patient, "record")]);
    }

    [Fact]
    public async Task Download_Handler_BadIdsOrNoIds_Return400AndLogNothing()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var pending = await AddSessionAsync(s, s.Provider, s.Patient, Slot(), paymentStatus: "pending", ct: Ct);
        await using var db = s.CreateDbContext();
        var log = new RecordingLog();

        // Act
        var bad = await TissHttp.ExecuteAsync(http => FinanceEndpoints.ComprovanteAsync(http, db, log, s.Provider, new ComprovanteRequest([pending]), Now, Ct));
        var none = await TissHttp.ExecuteAsync(http => FinanceEndpoints.ComprovanteAsync(http, db, log, s.Provider, new ComprovanteRequest([]), Now, Ct));

        // Assert
        bad.Status.Should().Be(400);
        bad.CacheControl.Should().Be("no-store");
        none.Status.Should().Be(400);
        log.Reads.Should().BeEmpty();
    }

    [Fact]
    public async Task Email_PatientWithAnAddress_SendsThePdfAsAnAttachmentAndWritesOneHistoryRowPerSession()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await SetPatientAsync(s, "ContactEmail", "ana@example.com");
        var a = await PaidAsync(s);
        var b = await PaidAsync(s);
        var sender = new RecordingEmailSender();

        // Act
        var result = await EmailAsync(s, sender, a, b);

        // Assert
        result.Outcome.Should().Be(ComprovanteOutcome.Ok);
        var message = sender.Sent.Should().ContainSingle().Subject;
        (message.ToEmail, message.Subject).Should().Be(("ana@example.com", "Comprovante de pagamento"));
        var attachment = message.Attachments.Should().ContainSingle().Subject;
        (attachment.FileName, attachment.ContentType).Should().Be(("comprovante-2026-11-10.pdf", "application/pdf"));
        System.Text.Encoding.ASCII.GetString(attachment.Content[..5]).Should().Be("%PDF-");
        (message.Text + message.Html).Should().NotContainAny("Ana", "Silva", "saúde", "paciente", "sessão", "terapia");
        (await EmailedRowsAsync(s)).Should().BeEquivalentTo([$"{a}|", $"{b}|"], "no detail, no recipient");
    }

    [Fact]
    public async Task Email_PatientWithoutAnAddress_ReturnsNoEmailAndSendsNothing()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var id = await PaidAsync(s);
        var sender = new RecordingEmailSender();

        // Act
        var result = await EmailAsync(s, sender, id);

        // Assert
        result.Outcome.Should().Be(ComprovanteOutcome.NoEmail);
        sender.Sent.Should().BeEmpty();
        (await EmailedRowsAsync(s)).Should().BeEmpty();
    }

    [Fact]
    public async Task Email_SendFailureOrNoSender_ReturnsEmailFailedAndWritesNoHistoryRow()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await SetPatientAsync(s, "ContactEmail", "ana@example.com");
        var id = await PaidAsync(s);
        var sender = new RecordingEmailSender { FailNext = 1 };

        // Act
        var failed = await EmailAsync(s, sender, id);
        var noSender = await EmailAsync(s, null, id);

        // Assert
        failed.Outcome.Should().Be(ComprovanteOutcome.EmailFailed);
        noSender.Outcome.Should().Be(ComprovanteOutcome.EmailFailed);
        (await EmailedRowsAsync(s)).Should().BeEmpty();
    }

    [Fact]
    public async Task Email_ArchivedPatient_IsRefusedAndSendsNothing()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await SetPatientAsync(s, "ContactEmail", "ana@example.com");
        var id = await PaidAsync(s);
        await s.Db.ExecuteAsync("""UPDATE "Patients" SET "ArchivedAt" = now() WHERE "Id" = @p""", Ct, ("p", s.Patient));
        var sender = new RecordingEmailSender();

        // Act
        var result = await EmailAsync(s, sender, id);

        // Assert
        result.Outcome.Should().Be(ComprovanteOutcome.Archived);
        sender.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task Email_Handler_MapsEachOutcomeToItsStatusAndLogsTheReadOnlyOnSuccess()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var other = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);
        await SetPatientAsync(s, "ContactEmail", "ana@example.com");
        var id = await PaidAsync(s);
        var withoutEmail = await PaidAsync(s, patient: other);
        var pending = await AddSessionAsync(s, s.Provider, s.Patient, Slot(), paymentStatus: "pending", ct: Ct);
        await using var db = s.CreateDbContext();
        var log = new RecordingLog();
        var sender = new RecordingEmailSender();
        Task<Answer> Call(Guid[] ids, IEmailSender? with) =>
            TissHttp.ExecuteAsync(http => FinanceEndpoints.ComprovanteEmailAsync(http, db, with, log, s.Provider, new ComprovanteRequest(ids), Now, Ct));

        // Act
        var noEmail = await Call([withoutEmail], sender);
        var bad = await Call([pending], sender);
        var empty = await Call([], sender);
        sender.FailNext = 1;
        var failed = await Call([id], sender);
        var readsBeforeSuccess = log.Reads.Count;
        var ok = await Call([id], sender);

        // Assert
        (noEmail.Status, noEmail.Code).Should().Be((400, "no_email"));
        bad.Status.Should().Be(400);
        empty.Status.Should().Be(400);
        (failed.Status, failed.Code).Should().Be((502, "email_failed"));
        (ok.Status, ok.Bytes.Length).Should().Be((204, 0));
        new[] { noEmail, bad, empty, failed, ok }.Select(a => a.CacheControl).Should().OnlyContain(c => c == "no-store");
        readsBeforeSuccess.Should().Be(0);
        log.Reads.Select(r => (r.PatientId, r.Resource)).Should().Equal([(s.Patient, "record")]);
        sender.Sent.Should().ContainSingle();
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
