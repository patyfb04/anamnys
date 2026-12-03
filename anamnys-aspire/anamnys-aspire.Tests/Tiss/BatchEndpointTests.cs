using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Anamnys.Server.Tiss;
using Anamnys.Tests.Auth;
using Anamnys.Tests.Notes;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static Anamnys.Tests.Tiss.TissScene;

namespace Anamnys.Tests.Tiss;

// design/specs/2026-11-28-tiss-guides-design.md §3 "Batches": "Gerar lote" takes the ready guides of one insurer and period,
// locks them (and the provider's retention lock, as a discard does), builds the XML, validates it against the official schema,
// stores XML and PDFs privately; downloads are 1-hour presigned links, audited; "sent" submits the guides; delete frees them.
[Collection(SharedAppHostCollection.Name)]
public class BatchEndpointTests(SharedAppHostFixture fixture)
{
    static BatchEndpointTests() => QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string AnyId = "00000000-0000-0000-0000-000000000001";
    private static readonly DateOnly From = new(2026, 11, 1);
    private static readonly DateOnly To = new(2026, 11, 9);

    [Theory]
    [InlineData("GET", "tiss-batches")]
    [InlineData("POST", "tiss-batches")]
    [InlineData("GET", "tiss-batches/" + AnyId + "/xml")]
    [InlineData("GET", "tiss-batches/" + AnyId + "/pdfs")]
    [InlineData("POST", "tiss-batches/" + AnyId + "/sent")]
    [InlineData("DELETE", "tiss-batches/" + AnyId)]
    public async Task Route_WithoutSession_Returns401(string method, string path)
    {
        // Arrange
        using var client = new HttpClient { BaseAddress = TissHttp.ProviderBaseAddress };
        await BrowserSession.WaitForDevServerAsync(client, "/provider/", Ct);
        using var request = new HttpRequestMessage(new HttpMethod(method), "/api/phi/" + path);
        if (method is "POST" or "PUT")
        {
            request.Content = JsonContent.Create(new { });
        }

        // Act
        using var response = await client.SendAsync(request, Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Generate_ReadyGuidesOfInsurerAndPeriod_StoresValidXmlAndPdfsAndAudits()
    {
        // Arrange
        await using var s = await SceneAsync();
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var first = await ReadyAsync(s, plan, s.Insurer, "10", new DateOnly(2026, 11, 2));
        var second = await ReadyAsync(s, plan, s.Insurer, "11", new DateOnly(2026, 11, 9));
        var outside = await ReadyAsync(s, plan, s.Insurer, "12", new DateOnly(2026, 10, 31));
        var draft = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, serviceDate: new DateOnly(2026, 11, 3), number: "13");
        var amil = await s.AddInsurerAsync(s.Provider, "Amil", Ct);
        var amilPlan = await s.AddPlanAsync(s.Provider, s.Patient, amil, false, Ct, card: "77");
        var otherInsurer = await ReadyAsync(s, amilPlan, amil, "14", new DateOnly(2026, 11, 4));
        var session = await s.Db.AddSessionAsync(s.Provider, s.Patient, Now.AddDays(-8), Ct);
        await s.Db.ExecuteAsync("""UPDATE "Sessions" SET "Modality" = 'online' WHERE "Id" = @s""", Ct, ("s", session));
        await s.Db.ExecuteAsync("""UPDATE "TissGuides" SET "SessionId" = @s WHERE "Id" = @g""", Ct, ("s", session), ("g", second));
        // A plan edit after "ready" never reaches the batch: the guide carries the card it was marked ready with.
        await s.Db.ExecuteAsync("""UPDATE "PatientPlans" SET "CardNumber" = 'NEWCARD999' WHERE "Id" = @p""", Ct, ("p", plan));
        var store = new FakeNoteFileStore();
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => BatchService.GenerateAsync(http, db, store, s.Provider, new BatchRequest(s.Insurer, From, To), Now, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status201Created, answer.Body);
        answer.CacheControl.Should().Be("no-store");
        answer.Json.EnumerateObject().Select(p => p.Name).Should().Equal("id", "batchNumber", "guideCount", "guidesWithDismissedWarnings");
        var id = answer.Json.GetProperty("id").GetGuid();
        answer.Json.GetProperty("batchNumber").GetInt32().Should().Be(1);
        answer.Json.GetProperty("guideCount").GetInt32().Should().Be(2);

        await using var check = s.CreateDbContext();
        var batch = await check.TissBatches.AsNoTracking().SingleAsync(b => b.Id == id, Ct);
        batch.TissVersion.Should().Be("4.03.00");
        batch.PeriodFrom.Should().Be(From);
        batch.PeriodTo.Should().Be(To);
        batch.XmlObjectKey.Should().Be($"tiss/{s.Provider}/{id}.xml");
        batch.PdfObjectKey.Should().Be($"tiss/{s.Provider}/{id}.zip");
        var guides = await check.TissGuides.AsNoTracking().Where(g => g.ProviderId == s.Provider).ToDictionaryAsync(g => g.Id, Ct);
        guides[first].BatchId.Should().Be(id);
        guides[second].BatchId.Should().Be(id);
        guides[first].Status.Should().Be("ready");
        guides[outside].BatchId.Should().BeNull();
        guides[draft].BatchId.Should().BeNull();
        guides[otherInsurer].BatchId.Should().BeNull();

        var xmlBytes = store.Objects[batch.XmlObjectKey!];
        TissSchemaValidator.Validate(xmlBytes).Should().BeEmpty();
        var xml = Encoding.Latin1.GetString(xmlBytes);
        xml.Should().Contain("<ans:numeroCarteira>0001234567890</ans:numeroCarteira>").And.NotContain("NEWCARD999");
        xml.Should().Contain("<ans:numeroGuiaPrestador>10</ans:numeroGuiaPrestador>").And.Contain("<ans:numeroGuiaPrestador>11</ans:numeroGuiaPrestador>");
        xml.Should().Contain("<ans:regimeAtendimento>05</ans:regimeAtendimento>").And.Contain("<ans:regimeAtendimento>01</ans:regimeAtendimento>");
        xml.Should().Contain("<ans:UF>35</ans:UF>").And.Contain("<ans:conselhoProfissional>09</ans:conselhoProfissional>");
        xml.Should().NotContain("Ana").And.NotContain("F41");
        xml.Should().Contain($"<ans:hash>{batch.Hash}</ans:hash>");

        using var archive = new ZipArchive(new MemoryStream(store.Objects[batch.PdfObjectKey!]), ZipArchiveMode.Read);
        archive.Entries.Select(e => e.FullName).Should().Equal("guia-10.pdf", "guia-11.pdf");

        (await s.AuditAsync("tiss_batch_generated", Ct)).Should().ContainSingle()
            .Which.Should().Be($"generated  {id} 1 2");
    }

    [Fact]
    public async Task Generate_ConsultationCodes_AreConsultaFirstThenFollowUp()
    {
        // Arrange: two of Ana's consultations in the period (the first is her first guide at this insurer, the second follows
        // it) and a session code, which stays "outras terapias".
        await using var s = await SceneAsync();
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var first = await ReadyAsync(s, plan, s.Insurer, "20", new DateOnly(2026, 11, 2), procedure: "50001221");
        var second = await ReadyAsync(s, plan, s.Insurer, "21", new DateOnly(2026, 11, 5), procedure: "50001221");
        await ReadyAsync(s, plan, s.Insurer, "22", new DateOnly(2026, 11, 6));
        var store = new FakeNoteFileStore();
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => BatchService.GenerateAsync(http, db, store, s.Provider, new BatchRequest(s.Insurer, From, To), Now, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status201Created, answer.Body);
        var xml = Encoding.Latin1.GetString(store.Objects.Single(o => o.Key.EndsWith(".xml")).Value);
        var guides = xml.Split("<ans:guiaSP-SADT>").Skip(1).ToList();
        guides.Should().HaveCount(3);
        guides[0].Should().Contain("<ans:numeroGuiaPrestador>20<").And.Contain("<ans:tipoAtendimento>04<").And.Contain("<ans:tipoConsulta>1<");
        guides[1].Should().Contain("<ans:numeroGuiaPrestador>21<").And.Contain("<ans:tipoAtendimento>04<").And.Contain("<ans:tipoConsulta>2<");
        guides[2].Should().Contain("<ans:tipoAtendimento>03<").And.NotContain("tipoConsulta");
        first.Should().NotBe(second);
    }

    [Fact]
    public async Task Generate_MissingRequiredValue_Returns422WithPathsAndStoresNothing()
    {
        // Arrange: the provider has only the council region "06" (no state for dm_UF), and one guide has no card snapshot.
        await using var s = await SceneAsync(uf: null);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var guide = await ReadyAsync(s, plan, s.Insurer, "10", new DateOnly(2026, 11, 2));
        await ReadyAsync(s, plan, s.Insurer, "11", new DateOnly(2026, 11, 3), card: null);
        var store = new FakeNoteFileStore();
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => BatchService.GenerateAsync(http, db, store, s.Provider, new BatchRequest(s.Insurer, From, To), Now, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        answer.Code.Should().Be("missing_values");
        var paths = answer.Json.GetProperty("errors").EnumerateArray().Select(e => e.GetProperty("path").GetString()).ToList();
        paths.Should().Contain("guiaSP-SADT/dadosSolicitante/profissionalSolicitante/UF")
            .And.Contain("guiaSP-SADT[2]/dadosBeneficiario/numeroCarteira");
        answer.Json.GetProperty("errors")[0].EnumerateObject().Select(p => p.Name).Should().Equal("path", "message");
        answer.Body.Should().NotContain("06\"").And.NotContain("0001234567890").And.NotContain("Ana");
        store.Puts.Should().Be(0);
        await using var check = s.CreateDbContext();
        (await check.TissBatches.CountAsync(b => b.ProviderId == s.Provider, Ct)).Should().Be(0);
        (await check.TissGuides.AsNoTracking().SingleAsync(g => g.Id == guide, Ct)).BatchId.Should().BeNull();
    }

    [Fact]
    public async Task Generate_BadRequestsAndNothingToSend_AnswerTheirCodes()
    {
        // Arrange
        await using var s = await SceneAsync();
        var store = new FakeNoteFileStore();
        await using var db = s.CreateDbContext();

        // Act
        var noBody = await TissHttp.ExecuteAsync(http => BatchService.GenerateAsync(http, db, store, s.Provider, null, Now, Ct));
        var reversed = await TissHttp.ExecuteAsync(http => BatchService.GenerateAsync(http, db, store, s.Provider, new BatchRequest(s.Insurer, To, From), Now, Ct));
        var foreign = await TissHttp.ExecuteAsync(http => BatchService.GenerateAsync(http, db, store, s.Provider, new BatchRequest(s.OtherInsurer, From, To), Now, Ct));
        var empty = await TissHttp.ExecuteAsync(http => BatchService.GenerateAsync(http, db, store, s.Provider, new BatchRequest(s.Insurer, From, To), Now, Ct));

        // Assert
        noBody.Status.Should().Be(StatusCodes.Status400BadRequest);
        noBody.Code.Should().Be("invalid_request");
        reversed.Code.Should().Be("invalid_request");
        foreign.Status.Should().Be(StatusCodes.Status404NotFound);
        empty.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        empty.Code.Should().Be("no_ready_guides");
        store.Puts.Should().Be(0);
    }

    [Fact]
    public async Task ListLinksSentAndDelete_FollowTheLifecycle()
    {
        // Arrange
        await using var s = await SceneAsync();
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var guide = await ReadyAsync(s, plan, s.Insurer, "10", new DateOnly(2026, 11, 2));
        var store = new FakeNoteFileStore();
        await using var db = s.CreateDbContext();
        var created = await TissHttp.ExecuteAsync(http => BatchService.GenerateAsync(http, db, store, s.Provider, new BatchRequest(s.Insurer, From, To), Now, Ct));
        var id = created.Json.GetProperty("id").GetGuid();
        var foreignBatch = await s.AddBatchAsync(s.OtherProvider, s.OtherInsurer, Ct);

        // Act
        var list = await TissHttp.ExecuteAsync(http => BatchService.ListAsync(http, db, s.Provider, Ct));
        var xml = await TissHttp.ExecuteAsync(http => BatchService.LinkAsync(http, db, store, s.Provider, id, true, Now, Ct));
        var pdfs = await TissHttp.ExecuteAsync(http => BatchService.LinkAsync(http, db, store, s.Provider, id, false, Now, Ct));
        var foreignLink = await TissHttp.ExecuteAsync(http => BatchService.LinkAsync(http, db, store, s.Provider, foreignBatch, true, Now, Ct));
        var sent = await TissHttp.ExecuteAsync(http => BatchService.SentAsync(http, db, s.Provider, id, Now, Ct));
        var sentAgain = await TissHttp.ExecuteAsync(http => BatchService.SentAsync(http, db, s.Provider, id, Now, Ct));
        var deleteSent = await TissHttp.ExecuteAsync(http => BatchService.DeleteAsync(http, db, store, s.Provider, id, Now, Ct));
        var foreignSent = await TissHttp.ExecuteAsync(http => BatchService.SentAsync(http, db, s.Provider, foreignBatch, Now, Ct));

        // Assert
        list.CacheControl.Should().Be("no-store");
        list.Json.GetArrayLength().Should().Be(1);
        list.Json[0].EnumerateObject().Select(p => p.Name).Should().Equal(
            "id", "batchNumber", "insurerId", "insurerName", "periodFrom", "periodTo", "tissVersion", "hash", "guideCount", "createdAt",
            "sentAt", "filesRemovedAt", "guidesWithDismissedWarnings");
        list.Json[0].GetProperty("guideCount").GetInt32().Should().Be(1);
        list.Json[0].GetProperty("insurerName").GetString().Should().Be("Unimed");

        xml.Status.Should().Be(StatusCodes.Status200OK);
        xml.CacheControl.Should().Be("no-store");
        xml.Json.EnumerateObject().Select(p => p.Name).Should().Equal("url");
        var xmlUrl = xml.Json.GetProperty("url").GetString()!;
        xmlUrl.Should().StartWith($"http://store.test/tiss/{s.Provider}/{id}.xml?name=1_").And.EndWith(".xml&ttl=3600");
        pdfs.Json.GetProperty("url").GetString().Should().StartWith($"http://store.test/tiss/{s.Provider}/{id}.zip?name=lote-1-guias.zip&ttl=3600");
        foreignLink.Status.Should().Be(StatusCodes.Status404NotFound);
        (await s.AuditAsync("tiss_batch_downloaded", Ct)).Should().BeEquivalentTo($"xml  {id}", $"pdfs  {id}");

        sent.Status.Should().Be(StatusCodes.Status200OK);
        sent.Json.GetProperty("sentAt").GetDateTimeOffset().Should().Be(Now);
        sentAgain.Code.Should().Be("already_sent");
        deleteSent.Code.Should().Be("already_sent");
        foreignSent.Status.Should().Be(StatusCodes.Status404NotFound);
        (await s.AuditAsync("tiss_batch_sent", Ct)).Should().Equal($"sent  {id} 1");
        await using var check = s.CreateDbContext();
        var submitted = await check.TissGuides.AsNoTracking().SingleAsync(g => g.Id == guide, Ct);
        submitted.Status.Should().Be("submitted");
        submitted.SubmittedAt.Should().Be(Now);
        submitted.BatchId.Should().Be(id);
    }

    [Fact]
    public async Task Delete_UnsentBatch_FreesTheGuidesAndRemovesTheFiles()
    {
        // Arrange
        await using var s = await SceneAsync();
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var guide = await ReadyAsync(s, plan, s.Insurer, "10", new DateOnly(2026, 11, 2));
        var store = new FakeNoteFileStore();
        await using var db = s.CreateDbContext();
        var created = await TissHttp.ExecuteAsync(http => BatchService.GenerateAsync(http, db, store, s.Provider, new BatchRequest(s.Insurer, From, To), Now, Ct));
        var id = created.Json.GetProperty("id").GetGuid();
        var inBatch = await TissHttp.ExecuteAsync(http => GuideEndpoints.BackToDraftAsync(http, db, s.Provider, guide, Now, Ct));

        // Act
        var deleted = await TissHttp.ExecuteAsync(http => BatchService.DeleteAsync(http, db, store, s.Provider, id, Now, Ct));
        var again = await TissHttp.ExecuteAsync(http => BatchService.DeleteAsync(http, db, store, s.Provider, id, Now, Ct));
        var backToDraft = await TissHttp.ExecuteAsync(http => GuideEndpoints.BackToDraftAsync(http, db, s.Provider, guide, Now, Ct));

        // Assert
        inBatch.Code.Should().Be("in_batch");
        deleted.Status.Should().Be(StatusCodes.Status204NoContent);
        again.Status.Should().Be(StatusCodes.Status404NotFound);
        store.Deleted.Should().BeEquivalentTo($"tiss/{s.Provider}/{id}.xml", $"tiss/{s.Provider}/{id}.zip");
        store.Objects.Should().BeEmpty();
        backToDraft.Status.Should().Be(StatusCodes.Status200OK);
        await using var check = s.CreateDbContext();
        (await check.TissBatches.AnyAsync(b => b.Id == id, Ct)).Should().BeFalse();
        (await s.AuditAsync("tiss_guide_changed", Ct)).Should().Contain($"batch_deleted  {guide} {id}");
    }

    [Fact]
    public async Task Link_FilesRemovedByADiscard_Returns409()
    {
        // Arrange
        await using var s = await SceneAsync();
        var batch = await s.AddBatchAsync(s.Provider, s.Insurer, Ct);
        await s.Db.ExecuteAsync("""UPDATE "TissBatches" SET "XmlObjectKey" = NULL, "PdfObjectKey" = NULL, "FilesRemovedAt" = now() WHERE "Id" = @b""", Ct, ("b", batch));
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => BatchService.LinkAsync(http, db, new FakeNoteFileStore(), s.Provider, batch, true, Now, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status409Conflict);
        answer.Code.Should().Be("files_removed");
        (await s.AuditAsync("tiss_batch_downloaded", Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task Generate_GuideLockedByAConcurrentChange_WaitsAndLeavesOutTheGuideMovedBackToDraft()
    {
        // Arrange: another transaction holds the guide's row (as PUT/ready/back-to-draft do) and moves it back to draft.
        await using var s = await SceneAsync();
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var guide = await ReadyAsync(s, plan, s.Insurer, "10", new DateOnly(2026, 11, 2));
        await using var other = await s.Db.OpenAsync(Ct);
        await using var tx = await other.BeginTransactionAsync(Ct);
        await Exec(other, tx, $"""SELECT 1 FROM "TissGuides" WHERE "Id" = '{guide}' FOR UPDATE""");
        var store = new FakeNoteFileStore();
        await using var db = s.CreateDbContext();

        // Act
        var generating = TissHttp.ExecuteAsync(http => BatchService.GenerateAsync(http, db, store, s.Provider, new BatchRequest(s.Insurer, From, To), Now, Ct));
        await Task.Delay(1500, Ct);
        var waited = !generating.IsCompleted;
        await Exec(other, tx, $"""UPDATE "TissGuides" SET "Status" = 'draft', "ReadyAt" = NULL, "CardNumber" = NULL WHERE "Id" = '{guide}'""");
        await tx.CommitAsync(Ct);
        var answer = await generating;

        // Assert
        waited.Should().BeTrue();
        answer.Code.Should().Be("no_ready_guides");
        store.Puts.Should().Be(0);
    }

    [Fact]
    public async Task Generate_RetentionLockHeldByADiscard_WaitsForIt()
    {
        // Arrange: the provider's retention lock, which a patient discard holds for its whole transaction.
        await using var s = await SceneAsync();
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        await ReadyAsync(s, plan, s.Insurer, "10", new DateOnly(2026, 11, 2));
        await using var other = await s.Db.OpenAsync(Ct);
        await using var tx = await other.BeginTransactionAsync(Ct);
        await Exec(other, tx, $"SELECT pg_advisory_xact_lock(hashtextextended('retention:{s.Provider}', 0))");
        var store = new FakeNoteFileStore();
        await using var db = s.CreateDbContext();

        // Act
        var generating = TissHttp.ExecuteAsync(http => BatchService.GenerateAsync(http, db, store, s.Provider, new BatchRequest(s.Insurer, From, To), Now, Ct));
        await Task.Delay(1500, Ct);
        var waited = !generating.IsCompleted;
        await tx.RollbackAsync(Ct);
        var answer = await generating;

        // Assert
        waited.Should().BeTrue();
        answer.Status.Should().Be(StatusCodes.Status201Created);
    }

    // The scene's psychologist (CRP region "06") with the council state the TISS guide needs, or none.
    private async Task<TissScene> SceneAsync(string? uf = "SP")
    {
        var s = await CreateAsync(fixture, Ct);
        await s.Db.ExecuteAsync("""UPDATE "Providers" SET "CouncilUf" = @uf WHERE "Id" = @p""", Ct, ("uf", (object?)uf ?? DBNull.Value), ("p", s.Provider));
        return s;
    }

    private static async Task Exec(Npgsql.NpgsqlConnection connection, Npgsql.NpgsqlTransaction tx, string sql)
    {
        await using var command = new Npgsql.NpgsqlCommand(sql, connection, tx);
        await command.ExecuteNonQueryAsync(Ct);
    }

    // A guide marked ready the way the API does it: status, ReadyAt and the card snapshot of its plan.
    private static async Task<Guid> ReadyAsync(
        TissScene s, Guid plan, Guid insurer, string number, DateOnly date, string? card = "0001234567890", string procedure = "50000470")
    {
        var id = await s.AddGuideAsync(s.Provider, s.Patient, plan, insurer, Ct, status: "ready", serviceDate: date, number: number, procedure: procedure);
        await s.Db.ExecuteAsync("""UPDATE "TissGuides" SET "CardNumber" = @c, "Cid10" = 'F41.1' WHERE "Id" = @g""", Ct,
            ("c", (object?)card ?? DBNull.Value), ("g", id));
        return id;
    }
}
