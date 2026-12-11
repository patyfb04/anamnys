using System.Net;
using System.Text.Json;
using Anamnys.Server.AccessLogs;
using Anamnys.Tests.Auth;
using Anamnys.Tests.Retention;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Anamnys.Tests.AccessLogs;

// design/specs/2026-12-06-phi-read-logging-design.md §6, §9. The routes answer 401 without a session through the running app;
// the handlers' answers (shape, 404 foreign, 400 period, default 90 days, no-store) are checked on a scratch database.
[Collection(SharedAppHostCollection.Name)]
public class AccessLogEndpointsTests(SharedAppHostFixture fixture)
{
    private static readonly Uri ProviderBaseAddress = new("http://localhost:5273/");
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 15, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/api/phi/patients/00000000-0000-0000-0000-000000000001/access-log")]
    [InlineData("/api/phi/appointments/00000000-0000-0000-0000-000000000001/history")]
    public async Task Route_WithoutSession_Returns401(string path)
    {
        // Arrange
        using var client = new HttpClient { BaseAddress = ProviderBaseAddress };
        await BrowserSession.WaitForDevServerAsync(client, "/provider/", Ct);

        // Act
        using var response = await client.GetAsync(path, Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task PatientLog_AnswersTheShapeWithNoStore_AndDefaultsToTheLast90Days()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var note = Guid.NewGuid();
        await AccessLogQueriesTests.AddReadAsync(s, provider, patient, "note", note, Now.AddDays(-1), Now.AddDays(-1), count: 2);
        await AccessLogQueriesTests.AddChangeAsync(s, provider, patient, Guid.NewGuid(), "created", Now.AddDays(-2));
        await AccessLogQueriesTests.AddReadAsync(s, provider, patient, "record", null, Now.AddDays(-120), Now.AddDays(-120));
        await using var db = s.CreateDbContext();

        // Act
        var answer = await ExecuteAsync(http => AccessLogEndpoints.PatientLogAsync(http, db, provider, patient, null, null, null, Now, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status200OK);
        answer.CacheControl.Should().Be("no-store");
        using var json = JsonDocument.Parse(answer.Body);
        var root = json.RootElement;
        root.EnumerateObject().Select(p => p.Name).Should().Equal("items", "page", "hasMore");
        root.GetProperty("page").GetInt32().Should().Be(1);
        root.GetProperty("hasMore").GetBoolean().Should().BeFalse();
        var items = root.GetProperty("items").EnumerateArray().ToList();
        items.Should().HaveCount(2);
        items[0].EnumerateObject().Select(p => p.Name).Should().Equal(
            "kind", "resource", "resourceId", "actorType", "count", "firstAt", "lastAt", "action", "fromStartsAt", "toStartsAt",
            "fromStatus", "toStatus", "appointmentId");
        items[0].GetProperty("kind").GetString().Should().Be("read");
        items[0].GetProperty("resourceId").GetGuid().Should().Be(note);
        items[0].GetProperty("count").GetInt32().Should().Be(2);
        items[0].GetProperty("action").ValueKind.Should().Be(JsonValueKind.Null);
        items[1].GetProperty("kind").GetString().Should().Be("appointment");
        items[1].GetProperty("count").ValueKind.Should().Be(JsonValueKind.Null);
        answer.Body.Should().NotContain(provider.ToString());
    }

    [Fact]
    public async Task PatientLog_ForeignPatient_Is404_AndABadPeriodIs400_BothNoStore()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var stranger = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        await using var db = s.CreateDbContext();

        // Act
        var foreign = await ExecuteAsync(http => AccessLogEndpoints.PatientLogAsync(http, db, stranger, patient, null, null, null, Now, Ct));
        var garbled = await ExecuteAsync(http => AccessLogEndpoints.PatientLogAsync(http, db, provider, patient, "06/12/2026", null, null, Now, Ct));
        var reversed = await ExecuteAsync(http =>
            AccessLogEndpoints.PatientLogAsync(http, db, provider, patient, "2026-12-06", "2026-12-01", null, Now, Ct));

        // Assert
        foreign.Status.Should().Be(StatusCodes.Status404NotFound);
        garbled.Status.Should().Be(StatusCodes.Status400BadRequest);
        reversed.Status.Should().Be(StatusCodes.Status400BadRequest);
        reversed.Body.Should().Contain("invalid_range");
        new[] { foreign, garbled, reversed }.Should().OnlyContain(a => a.CacheControl == "no-store");
    }

    [Fact]
    public async Task PatientLog_ExplicitPeriod_IsInclusiveOnThePracticeCalendar()
    {
        // Arrange: 2026-12-01 02:30Z is still 2026-11-30 in São Paulo.
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var lateNovember = new DateTimeOffset(2026, 12, 1, 2, 30, 0, TimeSpan.Zero);
        await AccessLogQueriesTests.AddReadAsync(s, provider, patient, "note", null, lateNovember, lateNovember);
        await using var db = s.CreateDbContext();

        // Act
        var november = await ExecuteAsync(http =>
            AccessLogEndpoints.PatientLogAsync(http, db, provider, patient, "2026-11-01", "2026-11-30", null, Now, Ct));
        var december = await ExecuteAsync(http =>
            AccessLogEndpoints.PatientLogAsync(http, db, provider, patient, "2026-12-01", "2026-12-06", null, Now, Ct));

        // Assert
        using (var json = JsonDocument.Parse(november.Body))
        {
            json.RootElement.GetProperty("items").GetArrayLength().Should().Be(1);
        }
        using (var json = JsonDocument.Parse(december.Body))
        {
            json.RootElement.GetProperty("items").GetArrayLength().Should().Be(0);
        }
    }

    [Fact]
    public async Task AppointmentLog_AnswersTheShapeWithNoStore_AndForeignIs404()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct);
        var stranger = await s.AddProviderAsync(Ct);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var appointment = await s.AddAppointmentAsync(provider, patient, Now.AddDays(2), "scheduled", Ct);
        await AccessLogQueriesTests.AddChangeAsync(s, provider, patient, appointment, "rescheduled", Now,
            fromStartsAt: Now.AddDays(1), toStartsAt: Now.AddDays(2));
        await using var db = s.CreateDbContext();

        // Act
        var answer = await ExecuteAsync(http => AccessLogEndpoints.AppointmentLogAsync(http, db, provider, appointment, Ct));
        var foreign = await ExecuteAsync(http => AccessLogEndpoints.AppointmentLogAsync(http, db, stranger, appointment, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status200OK);
        answer.CacheControl.Should().Be("no-store");
        using var json = JsonDocument.Parse(answer.Body);
        json.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal("items");
        var item = json.RootElement.GetProperty("items").EnumerateArray().Single();
        item.EnumerateObject().Select(p => p.Name).Should().Equal(
            "actorType", "action", "fromStartsAt", "toStartsAt", "fromStatus", "toStatus", "at");
        item.GetProperty("action").GetString().Should().Be("rescheduled");
        foreign.Status.Should().Be(StatusCodes.Status404NotFound);
        foreign.CacheControl.Should().Be("no-store");
    }

    private sealed record Answer(int Status, string? CacheControl, string Body);

    // Runs a handler's result the way the pipeline does, against an in-memory response.
    private static async Task<Answer> ExecuteAsync(Func<HttpContext, Task<IResult>> handler)
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        using var body = new MemoryStream();
        http.Response.Body = body;
        var result = await handler(http);
        await result.ExecuteAsync(http);
        return new Answer(http.Response.StatusCode, http.Response.Headers.CacheControl.ToString(), System.Text.Encoding.UTF8.GetString(body.ToArray()));
    }
}
