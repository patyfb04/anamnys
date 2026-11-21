using System.Net;
using System.Net.Http.Json;
using Anamnys.Server.Data;
using Anamnys.Server.Integrity;
using Anamnys.Server.Notes;
using Anamnys.Server.Retention;
using Anamnys.Tests.Auth;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using static Anamnys.Tests.Integrity.IntegrityTestData;

namespace Anamnys.Tests.Retention;

// F-28 retention of the transcript after signing (design/specs/2026-11-19-transcript-source-design.md §3, §5).
[Collection(SharedAppHostCollection.Name)]
public class TranscriptRetentionTests(SharedAppHostFixture fixture)
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 3, 14, 0, 0, TimeSpan.Zero);
    private static readonly Uri ProviderBaseAddress = new("http://localhost:5273/");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string TranscriptOf = """SELECT count(*) FROM "Notes" WHERE "Id" = @n AND "RawTranscript" IS NOT NULL""";
    private const string PurgedOf = """SELECT count(*) FROM "Notes" WHERE "Id" = @n AND "RawTranscript" IS NULL AND "TranscriptPurgedAt" IS NOT NULL""";

    private static Task SetAsync(RetentionScratch s, Guid provider, int? days, DateTimeOffset startsAt) =>
        s.ExecuteAsync(
            """UPDATE "Providers" SET "TranscriptRetentionDays" = @d, "TranscriptPurgeStartsAt" = @at WHERE "Id" = @p""",
            Ct, ("p", provider), ("d", (object?)days ?? DBNull.Value), ("at", startsAt.ToUniversalTime()));

    private static async Task<bool> HasTranscriptAsync(RetentionScratch s, Guid note) => await s.CountAsync(TranscriptOf, Ct, ("n", note)) == 1;

    [Fact]
    public async Task PurgeDueAsync_DeletesOnlyDueSignedTranscripts_KeepsSectionsAndSeals_AuditsIdsOnly_AndIsIdempotent()
    {
        // Arrange: signed 100 and 10 days before the run (90-day rule), a draft, another provider on "igual ao prontuário".
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct, withCrp: true);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var old = await SignedNoteAsync(s, provider, patient, T0.AddDays(-100), Ct);
        var recent = await SignedNoteAsync(s, provider, patient, T0.AddDays(-10), Ct);
        var draft = await AddReadyNoteAsync(s, provider, patient, Ct);
        await SetAsync(s, provider, 90, T0.AddDays(-200));
        var keeper = await s.AddProviderAsync(Ct, withCrp: true);
        var keeperPatient = await s.AddPatientAsync(keeper, "Bia", Ct);
        var keeperNote = await SignedNoteAsync(s, keeper, keeperPatient, T0.AddDays(-1000), Ct);
        await SetAsync(s, keeper, null, T0.AddDays(-2000));
        var sectionsBefore = await s.CountAsync("""SELECT count(*) FROM "NoteSections" WHERE "NoteId" = @n AND "Content" <> ''""", Ct, ("n", old));
        await using var db = s.CreateDbContext();

        // Act
        var first = await TranscriptRetention.PurgeDueAsync(db, T0, Ct);
        var second = await TranscriptRetention.PurgeDueAsync(db, T0, Ct);

        // Assert
        first.Should().Be(1);
        second.Should().Be(0);
        (await s.CountAsync(PurgedOf, Ct, ("n", old))).Should().Be(1);
        (await HasTranscriptAsync(s, recent)).Should().BeTrue();
        (await HasTranscriptAsync(s, draft)).Should().BeTrue();
        (await HasTranscriptAsync(s, keeperNote)).Should().BeTrue();
        (await s.CountAsync("""SELECT count(*) FROM "NoteSections" WHERE "NoteId" = @n AND "Content" <> ''""", Ct, ("n", old))).Should().Be(sectionsBefore);
        (await s.CountAsync(
            """SELECT count(*) FROM "AuditEntries" WHERE "NoteId" = @n AND "Action" = 'transcript_purged' AND "NewValue" = '90' AND "PreviousValue" IS NULL AND "ActorId" IS NULL""",
            Ct, ("n", old))).Should().Be(1);
        (await s.CountAsync("""SELECT count(*) FROM "AuditEntries" WHERE "Action" = 'transcript_purged'""", Ct)).Should().Be(1);
        (await IntegrityVerifier.VerifyChainAsync(db, provider, Tsa, T0, Ct)).FirstProblem.Should().BeNull();
    }

    [Fact]
    public async Task PurgeDueAsync_BeforeTheTransition_DeletesNothing_AndAfterItDeletesTheDueOnes()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct, withCrp: true);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var note = await SignedNoteAsync(s, provider, patient, T0.AddDays(-400), Ct);
        await SetAsync(s, provider, 30, T0.AddDays(10));
        await using var db = s.CreateDbContext();

        // Act
        var during = await TranscriptRetention.PurgeDueAsync(db, T0, Ct, providerId: provider);
        var stillDuring = await HasTranscriptAsync(s, note);
        var after = await TranscriptRetention.PurgeDueAsync(db, T0.AddDays(10), Ct, providerId: provider);

        // Assert
        during.Should().Be(0);
        stillDuring.Should().BeTrue();
        after.Should().Be(1);
        (await s.CountAsync(PurgedOf, Ct, ("n", note))).Should().Be(1);
    }

    [Fact]
    public async Task Signing_WithZeroAfterTheTransition_DeletesTheTranscriptWithTheSignature_AndTheChainVerifies()
    {
        // Arrange: one provider past the transition, one still in it.
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct, withCrp: true);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        await SetAsync(s, provider, 0, T0.AddDays(-1));
        var waiting = await s.AddProviderAsync(Ct, withCrp: true);
        var waitingPatient = await s.AddPatientAsync(waiting, "Bia", Ct);
        await SetAsync(s, waiting, 0, T0.AddDays(1));

        // Act
        var note = await SignedNoteAsync(s, provider, patient, T0, Ct);
        var waitingNote = await SignedNoteAsync(s, waiting, waitingPatient, T0, Ct);
        bool waitingKeptAtSigning = await HasTranscriptAsync(s, waitingNote);
        await using var db = s.CreateDbContext();
        var afterTransition = await TranscriptRetention.PurgeDueAsync(db, T0.AddDays(1), Ct, providerId: waiting);

        // Assert
        (await s.CountAsync(PurgedOf, Ct, ("n", note))).Should().Be(1);
        (await s.CountAsync(
            """SELECT count(*) FROM "AuditEntries" WHERE "NoteId" = @n AND "Action" = 'transcript_purged' AND "ActorId" = @p AND "NewValue" = '0'""",
            Ct, ("n", note), ("p", provider))).Should().Be(1);
        (await s.CountAsync("""SELECT count(*) FROM "Notes" WHERE "Id" = @n AND "Status" = 'Signed' AND "SignedAt" IS NOT NULL""", Ct, ("n", note)))
            .Should().Be(1);
        (await IntegrityVerifier.VerifyChainAsync(db, provider, Tsa, T0, Ct)).FirstProblem.Should().BeNull();
        waitingKeptAtSigning.Should().BeTrue();
        afterTransition.Should().Be(1);
    }

    [Fact]
    public async Task Signing_WithTheDefaultPeriod_KeepsTheTranscript()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct, withCrp: true);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        await SetAsync(s, provider, 90, T0.AddDays(-1));

        // Act
        var note = await SignedNoteAsync(s, provider, patient, T0, Ct);

        // Assert
        (await HasTranscriptAsync(s, note)).Should().BeTrue();
    }

    [Fact]
    public async Task NoteView_CarriesPurgedAtAndKeptUntil()
    {
        // Arrange: a note kept until SignedAt + 30 days, one past the transition (the later date wins), one purged, a draft.
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct, withCrp: true);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var kept = await SignedNoteAsync(s, provider, patient, T0, Ct);
        var early = await SignedNoteAsync(s, provider, patient, T0.AddDays(-60), Ct);
        var purged = await SignedNoteAsync(s, provider, patient, T0.AddDays(-200), Ct);
        var draft = await AddReadyNoteAsync(s, provider, patient, Ct);
        await SetAsync(s, provider, 30, T0.AddDays(-50));
        await using var db = s.CreateDbContext();
        await TranscriptRetention.PurgeDueAsync(db, T0.AddDays(-45), Ct, providerId: provider);
        await s.ExecuteAsync("""UPDATE "Providers" SET "TranscriptPurgeStartsAt" = @at WHERE "Id" = @p""", Ct,
            ("p", provider), ("at", T0.AddDays(5).ToUniversalTime()));

        // Act
        var keptView = await NoteQueries.GetAsync(db, provider, kept, Ct, now: T0);
        var earlyView = await NoteQueries.GetAsync(db, provider, early, Ct, now: T0);
        var purgedView = await NoteQueries.GetAsync(db, provider, purged, Ct, now: T0);
        var draftView = await NoteQueries.GetAsync(db, provider, draft, Ct, now: T0);
        // A run overdue (the period was shortened, or a run failed): never a date in the past, the next run instead.
        var overdueView = await NoteQueries.GetAsync(db, provider, early, Ct, now: T0.AddDays(20));
        await SetAsync(s, provider, null, T0.AddDays(5));
        var recordView = await NoteQueries.GetAsync(db, provider, kept, Ct, now: T0);

        // Assert: kept until the daily run (03:00 São Paulo = 06:00 UTC) that deletes it, the same rule as nextPurgeAt.
        keptView!.TranscriptKeptUntil.Should().Be(new DateTimeOffset(2026, 12, 4, 6, 0, 0, TimeSpan.Zero));
        keptView.TranscriptKeptUntil.Should().Be(TranscriptRetention.NextRunAt(T0.AddDays(30)));
        keptView.TranscriptPurgedAt.Should().BeNull();
        earlyView!.TranscriptKeptUntil.Should().Be(new DateTimeOffset(2026, 11, 9, 6, 0, 0, TimeSpan.Zero));
        overdueView!.TranscriptKeptUntil.Should().Be(TranscriptRetention.NextRunAt(T0.AddDays(20)));
        overdueView.TranscriptKeptUntil.Should().BeAfter(T0.AddDays(20));
        purgedView!.TranscriptPurgedAt.Should().Be(T0.AddDays(-45));
        purgedView.TranscriptKeptUntil.Should().BeNull();
        purgedView.RawTranscript.Should().BeNull();
        draftView!.TranscriptKeptUntil.Should().BeNull();
        recordView!.TranscriptKeptUntil.Should().BeNull();
    }

    [Fact]
    public async Task Settings_GetAndSave_AreScopedAudited_AndReportThePendingCount()
    {
        // Arrange: two signed notes due at the first run after the transition, one not yet; another provider.
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct, withCrp: true);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        await SignedNoteAsync(s, provider, patient, T0.AddDays(-200), Ct);
        await SignedNoteAsync(s, provider, patient, T0.AddDays(-80), Ct);
        await SignedNoteAsync(s, provider, patient, T0, Ct);
        await SetAsync(s, provider, 90, T0.AddDays(20));
        var other = await s.AddProviderAsync(Ct);
        await using var db = s.CreateDbContext();

        // Act
        var initial = await TranscriptRetention.GetAsync(db, provider, T0, Ct);
        await TranscriptRetention.SaveAsync(db, provider, 365, T0, Ct);
        await TranscriptRetention.SaveAsync(db, provider, 365, T0, Ct);
        var year = await TranscriptRetention.GetAsync(db, provider, T0, Ct);
        await TranscriptRetention.SaveAsync(db, provider, null, T0, Ct);
        var record = await TranscriptRetention.GetAsync(db, provider, T0, Ct);
        var untouched = await TranscriptRetention.GetAsync(db, other, T0, Ct);
        var missing = await TranscriptRetention.GetAsync(db, Guid.NewGuid(), T0, Ct);

        // Assert: the transition is 23/11 11:00 in São Paulo, so the first run is 24/11 03:00 there (06:00 UTC); it deletes
        // what was signed up to 90 days before it.
        var firstRun = new DateTimeOffset(2026, 11, 24, 6, 0, 0, TimeSpan.Zero);
        initial.Should().Be(new TranscriptRetentionDto(90, T0.AddDays(20), 2, firstRun));
        year.Should().Be(new TranscriptRetentionDto(365, T0.AddDays(20), 0, firstRun));
        record.Should().Be(new TranscriptRetentionDto(null, T0.AddDays(20), 0, null));
        untouched!.Days.Should().Be(TranscriptRetention.DefaultDays);
        missing.Should().BeNull();
        (await s.CountAsync(
            """SELECT count(*) FROM "AuditEntries" WHERE "ActorId" = @p AND "Action" = 'transcript_retention_changed' AND "NoteId" IS NULL""",
            Ct, ("p", provider))).Should().Be(2);
        (await s.CountAsync(
            """SELECT count(*) FROM "AuditEntries" WHERE "Action" = 'transcript_retention_changed' AND "PreviousValue" = '365' AND "NewValue" = 'record'""",
            Ct)).Should().Be(1);
    }

    [Theory]
    [InlineData("""{"days":null}""", true, null)]
    [InlineData("""{"days":30}""", true, 30)]
    [InlineData("""{"Days":0}""", true, 0)]
    [InlineData("{}", false, null)]
    [InlineData("""{"day":30}""", false, null)]
    [InlineData("null", false, null)]
    [InlineData("não é json", false, null)]
    public async Task Request_ReadAsync_RequiresDays_AndAcceptsAnExplicitNull(string body, bool read, int? days)
    {
        // Act
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body));
        var request = await TranscriptRetentionRequest.ReadAsync(stream, Ct);

        // Assert: a missing days is never read as "igual ao prontuário".
        (request is not null).Should().Be(read);
        request?.Days.Should().Be(days);
    }

    [Fact]
    public async Task PurgeDueAsync_RunsEveryBatch_AndScopesEachProviderToItsOwnPeriod()
    {
        // Arrange: five due notes under 30 days (batches of 2); a 90-day provider whose 60-day-old note is not due; an
        // empty transcript, which is not a transcript.
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var thirty = await s.AddProviderAsync(Ct, withCrp: true);
        var ana = await s.AddPatientAsync(thirty, "Ana", Ct);
        var due = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            due.Add(await SignedNoteAsync(s, thirty, ana, T0.AddDays(-60 - i), Ct));
        }
        var empty = await SignedNoteAsync(s, thirty, ana, T0.AddDays(-70), Ct);
        await s.ExecuteAsync("""UPDATE "Notes" SET "RawTranscript" = '' WHERE "Id" = @n""", Ct, ("n", empty));
        await SetAsync(s, thirty, 30, T0.AddDays(-400));
        var ninety = await s.AddProviderAsync(Ct, withCrp: true);
        var bia = await s.AddPatientAsync(ninety, "Bia", Ct);
        var notDue = await SignedNoteAsync(s, ninety, bia, T0.AddDays(-60), Ct);
        await SetAsync(s, ninety, 90, T0.AddDays(-400));
        await using var db = s.CreateDbContext();

        // Act
        var purged = await TranscriptRetention.PurgeDueAsync(db, T0, Ct, batchSize: 2);

        // Assert
        purged.Should().Be(5);
        foreach (var note in due)
        {
            (await s.CountAsync(PurgedOf, Ct, ("n", note))).Should().Be(1);
        }
        (await HasTranscriptAsync(s, notDue)).Should().BeTrue();
        (await s.CountAsync("""SELECT count(*) FROM "Notes" WHERE "Id" = @n AND "RawTranscript" = '' AND "TranscriptPurgedAt" IS NULL""", Ct,
            ("n", empty))).Should().Be(1);
        (await s.CountAsync("""SELECT count(*) FROM "AuditEntries" WHERE "Action" = 'transcript_purged' AND "NewValue" = '30'""", Ct)).Should().Be(5);
        (await s.CountAsync("""SELECT count(*) FROM "AuditEntries" WHERE "Action" = 'transcript_purged'""", Ct)).Should().Be(5);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(30, true)]
    [InlineData(90, true)]
    [InlineData(365, true)]
    [InlineData(null, true)]
    [InlineData(45, false)]
    [InlineData(-1, false)]
    [InlineData(366, false)]
    public void Request_Validate_AcceptsOnlyTheFiveOptions(int? days, bool valid)
    {
        // Act
        var errors = new TranscriptRetentionRequest(days).Validate();

        // Assert
        (errors.Count == 0).Should().Be(valid);
    }

    [Theory]
    [InlineData("2026-11-19T05:59:00Z", "2026-11-19T06:00:00Z")]
    [InlineData("2026-11-19T06:00:00Z", "2026-11-19T06:00:00Z")]
    [InlineData("2026-11-19T06:00:01Z", "2026-11-20T06:00:00Z")]
    [InlineData("2026-11-19T23:30:00-03:00", "2026-11-20T06:00:00Z")]
    public void NextRunAt_IsThreeInTheMorningInSaoPaulo(string after, string expected)
    {
        // Act
        var next = TranscriptRetention.NextRunAt(DateTimeOffset.Parse(after, System.Globalization.CultureInfo.InvariantCulture));

        // Assert
        next.Should().Be(DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Job_RunsAtTheFixedHour_ThroughTheTimeProvider()
    {
        // Arrange: 02:00 in São Paulo; a note due.
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await s.AddProviderAsync(Ct, withCrp: true);
        var patient = await s.AddPatientAsync(provider, "Ana", Ct);
        var start = new DateTimeOffset(2026, 11, 19, 5, 0, 0, TimeSpan.Zero);
        var note = await SignedNoteAsync(s, provider, patient, start.AddDays(-40), Ct);
        await SetAsync(s, provider, 30, start.AddDays(-100));
        var clock = new FakeTimeProvider(start);
        var services = new ServiceCollection().AddScoped<AnamnysDbContext>(_ => s.CreateDbContext()).BuildServiceProvider();
        using var job = new TranscriptPurgeJob(services.GetRequiredService<IServiceScopeFactory>(), clock, NullLogger<TranscriptPurgeJob>.Instance);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        // Act
        await job.StartAsync(stop.Token);
        clock.Advance(TimeSpan.FromMinutes(59));
        await Task.Delay(500, Ct);
        var beforeHour = await HasTranscriptAsync(s, note);
        clock.Advance(TimeSpan.FromMinutes(1));
        var purgedAtHour = false;
        for (var i = 0; i < 50 && !purgedAtHour; i++)
        {
            await Task.Delay(100, Ct);
            purgedAtHour = !await HasTranscriptAsync(s, note);
        }
        await job.StopAsync(CancellationToken.None);

        // Assert
        beforeHour.Should().BeTrue();
        purgedAtHour.Should().BeTrue();
    }

    [Fact]
    public async Task Job_RunOnce_LogsAFailureAndReturnsNull()
    {
        // Arrange: a context that cannot reach any database.
        var services = new ServiceCollection()
            .AddScoped<AnamnysDbContext>(_ => new AnamnysDbContext(
                new DbContextOptionsBuilder<AnamnysDbContext>()
                    .UseNpgsql("Host=127.0.0.1;Port=1;Database=x;Username=x;Password=x;Timeout=1").Options))
            .BuildServiceProvider();
        using var job = new TranscriptPurgeJob(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, NullLogger<TranscriptPurgeJob>.Instance);

        // Act
        var result = await job.RunOnceAsync(Ct);

        // Assert
        result.Should().BeNull();
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("PUT")]
    public async Task Route_WithoutSession_Returns401(string method)
    {
        // Arrange
        using var client = new HttpClient { BaseAddress = ProviderBaseAddress };
        await BrowserSession.WaitForDevServerAsync(client, "/provider/", Ct);
        using var request = new HttpRequestMessage(new HttpMethod(method), "/api/phi/providers/me/transcript-retention");
        if (method != "GET")
        {
            request.Content = JsonContent.Create(new { days = 30 });
        }

        // Act
        using var response = await client.SendAsync(request, Ct);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
