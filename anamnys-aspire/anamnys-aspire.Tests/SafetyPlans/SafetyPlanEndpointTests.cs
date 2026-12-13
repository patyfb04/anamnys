using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Anamnys.Server.AccessLogs;
using Anamnys.Server.SafetyPlans;
using Anamnys.Tests.AccessLogs;
using Anamnys.Tests.Auth;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuestPDF.Infrastructure;
using static Anamnys.Tests.SafetyPlans.SafetyPlanServiceTests;

namespace Anamnys.Tests.SafetyPlans;

// design/specs/2026-12-12-safety-plan-design.md §4, §7. The routes answer 401 without a session through the running app; the
// handlers' answers (codes, bodies, 404, no-store, PDF) are checked on a scratch database, since the dev database the
// signed-in tests reach may not have the migration applied. The read logging is checked on the route table (the three GETs
// declare safety_plan) and on the writer (the AccessLogs check accepts the kind).
[Collection(SharedAppHostCollection.Name)]
public class SafetyPlanEndpointTests(SharedAppHostFixture fixture)
{
    private static readonly Uri ProviderBaseAddress = new("http://localhost:5273/");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string AnyId = "00000000-0000-0000-0000-000000000001";
    private const string Base = "/api/phi/patients/{patientId:guid}/safety-plan";

    static SafetyPlanEndpointTests() => QuestPDF.Settings.License = LicenseType.Community;

    [Theory]
    [InlineData("GET", "")]
    [InlineData("GET", "/versions/" + AnyId)]
    [InlineData("GET", "/versions/" + AnyId + "/pdf")]
    [InlineData("POST", "/draft")]
    [InlineData("PUT", "/draft")]
    [InlineData("DELETE", "/draft")]
    [InlineData("POST", "/draft/sign")]
    public async Task Route_WithoutSession_Returns401(string method, string path)
    {
        // Arrange
        using var client = new HttpClient { BaseAddress = ProviderBaseAddress };
        await BrowserSession.WaitForDevServerAsync(client, "/provider/", Ct);
        using var request = new HttpRequestMessage(new HttpMethod(method), $"/api/phi/patients/{AnyId}/safety-plan{path}");
        if (method == "PUT")
        {
            request.Content = JsonContent.Create(new { });
        }

        // Act
        using var response = await client.SendAsync(request, Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task RouteTable_TheThreeGetsLogSafetyPlan_AndTheMutationsDeclareNothing()
    {
        // Arrange
        var endpoints = await ReadLogCoverageTests.PhiEndpointsAsync();

        // Act
        var routes = endpoints.Where(e => e.Route.StartsWith(Base, StringComparison.Ordinal)).ToList();

        // Assert
        routes.Select(e => e.Key).Should().BeEquivalentTo(
            $"GET {Base}", $"GET {Base}/versions/{{id:guid}}", $"GET {Base}/versions/{{id:guid}}/pdf",
            $"POST {Base}/draft", $"PUT {Base}/draft", $"DELETE {Base}/draft", $"POST {Base}/draft/sign");
        routes.Where(e => e.Method == "GET").Should().OnlyContain(e => e.LogsRead == "safety_plan" && e.Declarations == 1);
        routes.Where(e => e.Method != "GET").Should().OnlyContain(e => e.Declarations == 0);
    }

    [Fact]
    public async Task AccessLogWriter_SafetyPlanRead_WritesARowWithTheKind()
    {
        // Arrange
        await using var s = await SafetyPlanScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        var version = Guid.NewGuid();

        // Act
        await new AccessLogWriter(db).WriteAsync(new AccessRead(s.Provider, s.Patient, "safety_plan", version, Now), Ct);

        // Assert
        var row = await db.AccessLogs.AsNoTracking().SingleAsync(Ct);
        (row.PatientId, row.Resource, row.ResourceId).Should().Be((s.Patient, "safety_plan", version));
    }

    [Fact]
    public async Task DraftHandlers_AnswerTheirCodesAndBodies_AllNoStore()
    {
        // Arrange
        await using var s = await SafetyPlanScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();

        // Act
        var empty = await ExecuteAsync(http => SafetyPlanEndpoints.GetAsync(http, db, s.Provider, s.Patient, Now, Ct));
        var created = await ExecuteAsync(http => SafetyPlanEndpoints.CreateDraftAsync(http, db, s.Provider, s.Patient, Now, Ct));
        var again = await ExecuteAsync(http => SafetyPlanEndpoints.CreateDraftAsync(http, db, s.Provider, s.Patient, Now, Ct));
        var invalid = await ExecuteAsync(http => SafetyPlanEndpoints.UpdateDraftAsync(
            http, db, s.Provider, s.Patient, Filled() with { WarningSigns = new string('a', 4001), Contacts = [new(null, "188", null)] }, Now, Ct));
        var signEmpty = await ExecuteAsync(http => SafetyPlanEndpoints.SignAsync(http, db, s.Provider, s.Patient, Now, Ct));
        var saved = await ExecuteAsync(http => SafetyPlanEndpoints.UpdateDraftAsync(http, db, s.Provider, s.Patient, Filled(), Now, Ct));
        var discarded = await ExecuteAsync(http => SafetyPlanEndpoints.DiscardDraftAsync(http, db, s.Provider, s.Patient, Ct));
        var discardAgain = await ExecuteAsync(http => SafetyPlanEndpoints.DiscardDraftAsync(http, db, s.Provider, s.Patient, Ct));
        var signNone = await ExecuteAsync(http => SafetyPlanEndpoints.SignAsync(http, db, s.Provider, s.Patient, Now, Ct));

        // Assert
        empty.Status.Should().Be(StatusCodes.Status200OK);
        using (var json = JsonDocument.Parse(empty.Body))
        {
            json.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal("current", "draft", "history");
            json.RootElement.GetProperty("current").ValueKind.Should().Be(JsonValueKind.Null);
            json.RootElement.GetProperty("history").GetArrayLength().Should().Be(0);
        }
        created.Status.Should().Be(StatusCodes.Status201Created);
        using (var json = JsonDocument.Parse(created.Body))
        {
            json.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal(
                "id", "version", "status", "warningSigns", "copingStrategies", "contacts", "meansRestriction", "reviewOn", "signedAt",
                "signedByName", "signedByCrp", "supersededAt", "reviewOverdue");
            json.RootElement.GetProperty("status").GetString().Should().Be("draft");
            var cvv = json.RootElement.GetProperty("contacts")[0];
            cvv.EnumerateObject().Select(p => p.Name).Should().Equal("name", "phone", "note");
            cvv.GetProperty("phone").GetString().Should().Be("188");
        }
        again.Status.Should().Be(StatusCodes.Status409Conflict);
        Code(again).Should().Be("draft_exists");
        invalid.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        ErrorKeys(invalid).Should().BeEquivalentTo("warningSigns", "contacts");
        signEmpty.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        ErrorKeys(signEmpty).Should().BeEquivalentTo("sections", "reviewOn");
        saved.Status.Should().Be(StatusCodes.Status200OK);
        using (var json = JsonDocument.Parse(saved.Body))
        {
            json.RootElement.GetProperty("reviewOn").GetString().Should().Be("2027-01-15");
        }
        discarded.Status.Should().Be(StatusCodes.Status204NoContent);
        discardAgain.Status.Should().Be(StatusCodes.Status409Conflict);
        Code(discardAgain).Should().Be("no_draft");
        signNone.Status.Should().Be(StatusCodes.Status409Conflict);
        Code(signNone).Should().Be("no_draft");
        new[] { empty, created, again, invalid, signEmpty, saved, discarded, discardAgain, signNone }
            .Should().OnlyContain(a => a.CacheControl == "no-store");
    }

    [Fact]
    public async Task SignVersionAndPdf_AnswerThePlan_AndTheDraftHasNoPdf()
    {
        // Arrange
        await using var s = await SafetyPlanScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        await SafetyPlanService.CreateDraftAsync(db, s.Provider, s.Patient, Now, Ct);
        await SafetyPlanService.UpdateDraftAsync(db, s.Provider, s.Patient, Filled(), Now, Ct);

        // Act
        var signed = await ExecuteAsync(http => SafetyPlanEndpoints.SignAsync(http, db, s.Provider, s.Patient, Now, Ct));
        Guid signedId;
        using (var json = JsonDocument.Parse(signed.Body))
        {
            signedId = json.RootElement.GetProperty("id").GetGuid();
        }
        var draft = (await SafetyPlanService.CreateDraftAsync(db, s.Provider, s.Patient, Now, Ct)).Plan!;
        var version = await ExecuteAsync(http => SafetyPlanEndpoints.GetVersionAsync(http, db, s.Provider, s.Patient, signedId, Now, Ct));
        var pdf = await ExecuteAsync(http => SafetyPlanEndpoints.PdfAsync(http, db, s.Provider, s.Patient, signedId, Ct));
        var draftPdf = await ExecuteAsync(http => SafetyPlanEndpoints.PdfAsync(http, db, s.Provider, s.Patient, draft.Id, Ct));
        var overview = await ExecuteAsync(http => SafetyPlanEndpoints.GetAsync(http, db, s.Provider, s.Patient, Now, Ct));

        // Assert
        signed.Status.Should().Be(StatusCodes.Status200OK);
        using (var json = JsonDocument.Parse(signed.Body))
        {
            json.RootElement.GetProperty("status").GetString().Should().Be("signed");
            json.RootElement.GetProperty("signedByCrp").GetString().Should().Be("123456/06");
            json.RootElement.GetProperty("reviewOverdue").GetBoolean().Should().BeFalse();
        }
        version.Status.Should().Be(StatusCodes.Status200OK);
        pdf.Status.Should().Be(StatusCodes.Status200OK);
        pdf.ContentType.Should().Be("application/pdf");
        pdf.ContentDisposition.Should().Contain("plano-de-seguranca-v1.pdf");
        System.Text.Encoding.ASCII.GetString(pdf.Bytes[..5]).Should().Be("%PDF-");
        draftPdf.Status.Should().Be(StatusCodes.Status404NotFound);
        using (var json = JsonDocument.Parse(overview.Body))
        {
            json.RootElement.GetProperty("current").GetProperty("id").GetGuid().Should().Be(signedId);
            json.RootElement.GetProperty("draft").GetProperty("version").GetInt32().Should().Be(2);
        }
        new[] { signed, version, pdf, draftPdf, overview }.Should().OnlyContain(a => a.CacheControl == "no-store");
    }

    [Fact]
    public async Task ForeignPatientAndForeignVersion_Are404_AllNoStore()
    {
        // Arrange
        await using var s = await SafetyPlanScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        var signed = await s.SignedAsync(db, Filled(), Ct);
        var otherPatient = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);

        // Act
        var answers = new[]
        {
            await ExecuteAsync(http => SafetyPlanEndpoints.GetAsync(http, db, s.Stranger, s.Patient, Now, Ct)),
            await ExecuteAsync(http => SafetyPlanEndpoints.GetVersionAsync(http, db, s.Stranger, s.Patient, signed.Id, Now, Ct)),
            await ExecuteAsync(http => SafetyPlanEndpoints.PdfAsync(http, db, s.Stranger, s.Patient, signed.Id, Ct)),
            await ExecuteAsync(http => SafetyPlanEndpoints.CreateDraftAsync(http, db, s.Stranger, s.Patient, Now, Ct)),
            await ExecuteAsync(http => SafetyPlanEndpoints.UpdateDraftAsync(http, db, s.Stranger, s.Patient, Filled(), Now, Ct)),
            await ExecuteAsync(http => SafetyPlanEndpoints.DiscardDraftAsync(http, db, s.Stranger, s.Patient, Ct)),
            await ExecuteAsync(http => SafetyPlanEndpoints.SignAsync(http, db, s.Stranger, s.Patient, Now, Ct)),
            await ExecuteAsync(http => SafetyPlanEndpoints.GetVersionAsync(http, db, s.Provider, otherPatient, signed.Id, Now, Ct)),
            await ExecuteAsync(http => SafetyPlanEndpoints.PdfAsync(http, db, s.Provider, otherPatient, signed.Id, Ct)),
            await ExecuteAsync(http => SafetyPlanEndpoints.GetVersionAsync(http, db, s.Provider, s.Patient, Guid.NewGuid(), Now, Ct)),
        };

        // Assert
        answers.Should().OnlyContain(a => a.Status == StatusCodes.Status404NotFound && a.CacheControl == "no-store");
    }

    [Fact]
    public async Task ArchivedPatient_CreateDraft_Is409Archived()
    {
        // Arrange
        await using var s = await SafetyPlanScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        await s.Db.ExecuteAsync("""UPDATE "Patients" SET "ArchivedAt" = now() WHERE "Id" = @pa""", Ct, ("pa", s.Patient));

        // Act
        var answer = await ExecuteAsync(http => SafetyPlanEndpoints.CreateDraftAsync(http, db, s.Provider, s.Patient, Now, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status409Conflict);
        Code(answer).Should().Be("archived");
    }

    private static string? Code(Answer answer)
    {
        using var json = JsonDocument.Parse(answer.Body);
        return json.RootElement.GetProperty("code").GetString();
    }

    private static List<string> ErrorKeys(Answer answer)
    {
        using var json = JsonDocument.Parse(answer.Body);
        return json.RootElement.GetProperty("errors").EnumerateObject().Select(p => p.Name).ToList();
    }

    private sealed record Answer(int Status, string? CacheControl, string? ContentType, string? ContentDisposition, byte[] Bytes)
    {
        public string Body => System.Text.Encoding.UTF8.GetString(Bytes);
    }

    // Runs a handler's result the way the pipeline does, against an in-memory response.
    private static async Task<Answer> ExecuteAsync(Func<HttpContext, Task<IResult>> handler)
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        using var body = new MemoryStream();
        http.Response.Body = body;
        var result = await handler(http);
        await result.ExecuteAsync(http);
        return new Answer(http.Response.StatusCode, http.Response.Headers.CacheControl.ToString(), http.Response.ContentType,
            http.Response.Headers.ContentDisposition.ToString(), body.ToArray());
    }
}
