using System.Net;
using Anamnys.Server.AccessLogs;
using Anamnys.Server.Billing;
using Anamnys.Server.Dashboard;
using Anamnys.Tests.AccessLogs;
using Anamnys.Tests.Auth;
using Anamnys.Tests.Tiss;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Tests.Dashboard;

// design/specs/2026-12-16-provider-dashboard-design.md §1, §3. 401 through the running app; the handler's answer (status, body,
// no-store, read log) on a scratch database.
[Collection(SharedAppHostCollection.Name)]
public class DashboardEndpointTests(SharedAppHostFixture fixture)
{
    private static readonly Uri ProviderBaseAddress = new("http://localhost:5273/");
    private static readonly DateTimeOffset Now = TissScene.Now;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Route_WithoutSession_Returns401()
    {
        // Arrange
        using var client = new HttpClient { BaseAddress = ProviderBaseAddress };
        await BrowserSession.WaitForDevServerAsync(client, "/provider/", Ct);

        // Act
        using var response = await client.GetAsync("/api/phi/dashboard", Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task RouteTable_Dashboard_DeclaresNoReadLogList()
    {
        // Arrange
        var endpoints = await ReadLogCoverageTests.PhiEndpointsAsync();

        // Act
        var route = endpoints.Single(e => e.Route == "/api/phi/dashboard");

        // Assert
        (route.Method, route.NoReadLog, route.LogsRead).Should().Be(("GET", "list", (string?)null));
    }

    [Fact]
    public async Task Get_Handler_ReturnsTheViewNoStoreAndLogsOneRecordReadPerDistinctPatient()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var bia = await s.Db.AddPatientAsync(s.Provider, "Bia", Ct);
        await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Now.AddHours(1), "scheduled", Ct);
        await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Now.AddHours(2), "scheduled", Ct);
        await s.Db.AddAppointmentAsync(s.Provider, bia, Now.AddHours(3), "scheduled", Ct);
        await s.Db.AddAppointmentAsync(s.OtherProvider, s.OtherPatient, Now.AddHours(1), "scheduled", Ct);
        await using var db = s.CreateDbContext();
        var log = new RecordingLog();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => DashboardEndpoints.GetAsync(http, db, new BillingOptions(), log, s.Provider, Now, Ct));

        // Assert
        answer.Status.Should().Be(200);
        answer.CacheControl.Should().Be("no-store");
        answer.Json.GetProperty("today").GetArrayLength().Should().Be(3);
        var counts = answer.Json.GetProperty("counts");
        (counts.GetProperty("notesToReview").GetInt32(), counts.GetProperty("notesProcessing").GetInt32(),
            counts.GetProperty("pendingTotal").GetInt32(), counts.GetProperty("receivableCents").GetInt64()).Should().Be((0, 0, 0, 0L));
        answer.Json.GetProperty("pending").GetProperty("failedNotes").GetProperty("total").GetInt32().Should().Be(0);
        answer.Json.GetProperty("pending").GetProperty("safetyPlans").GetProperty("total").GetInt32().Should().Be(0);
        answer.Json.GetProperty("recentActivity").GetArrayLength().Should().Be(0);
        log.Reads.Select(r => (r.PatientId, r.Resource)).Should().BeEquivalentTo([(s.Patient, "record"), (bia, "record")]);
    }

    [Fact]
    public async Task Get_Handler_LogsTheReadsOfPatientsNamedOnlyInTheRecentActivity()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        var note = await s.Db.AddNoteAsync(s.Provider, s.Patient, Now.AddDays(-2), Ct, signedAt: Now.AddHours(-3));
        await using var db = s.CreateDbContext();
        var log = new RecordingLog();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => DashboardEndpoints.GetAsync(http, db, new BillingOptions(), log, s.Provider, Now, Ct));

        // Assert
        var activity = answer.Json.GetProperty("recentActivity")[0];
        (activity.GetProperty("kind").GetString(), activity.GetProperty("targetId").GetGuid(), activity.GetProperty("patientName").GetString())
            .Should().Be(("note_signed", note, "Ana Silva"));
        (activity.TryGetProperty("sessionDate", out var sessionDate) ? sessionDate.ValueKind : System.Text.Json.JsonValueKind.Null)
            .Should().Be(System.Text.Json.JsonValueKind.Null);
        log.Reads.Select(r => (r.PatientId, r.Resource)).Should().BeEquivalentTo([(s.Patient, "record")]);
    }

    [Fact]
    public async Task Get_Handler_WithNothingToShow_LogsNothing()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await using var db = s.CreateDbContext();
        var log = new RecordingLog();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => DashboardEndpoints.GetAsync(http, db, new BillingOptions(), log, s.Provider, Now, Ct));

        // Assert
        answer.Status.Should().Be(200);
        log.Reads.Should().BeEmpty();
    }

    [Fact]
    public async Task Get_Handler_WritesTheReadsToTheAccessLog()
    {
        // Arrange
        await using var s = await TissScene.CreateAsync(fixture, Ct);
        await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Now.AddHours(1), "scheduled", Ct);
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http =>
            DashboardEndpoints.GetAsync(http, db, new BillingOptions(), new AccessLogWriter(db), s.Provider, Now, Ct));

        // Assert
        answer.Status.Should().Be(200);
        await using var read = s.CreateDbContext();
        var rows = await read.AccessLogs.AsNoTracking().Where(l => l.ProviderId == s.Provider).ToListAsync(Ct);
        rows.Select(r => (r.PatientId, r.Resource, r.Count)).Should().BeEquivalentTo([((Guid?)s.Patient, "record", 1)]);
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
