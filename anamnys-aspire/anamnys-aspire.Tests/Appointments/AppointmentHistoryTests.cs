using Anamnys.Server.Appointments;
using Anamnys.Server.Appointments.Series;
using Anamnys.Server.Availability;
using Anamnys.Server.Data.Entities;
using Anamnys.Server.Notifications;
using Anamnys.Tests.Availability;
using Anamnys.Tests.Notifications;
using Anamnys.Tests.Series;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Tests.Appointments;

using Appointments = Anamnys.Server.Appointments.Appointments;

// Every appointment mutation path writes its AppointmentHistory row in the same SaveChanges as the change
// (design/specs/2026-12-06-phi-read-logging-design.md §5), on a scratch database from the bootstrap script.
[Collection(SharedAppHostCollection.Name)]
public class AppointmentHistoryTests(SharedAppHostFixture fixture)
{
    private static readonly DateTimeOffset Now = AvailabilityScene.Now;
    private static readonly DateTimeOffset Tomorrow = Now.AddDays(1);
    private static readonly Uri PortalBase = new("http://localhost:5274/patient");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CreateAppointmentRequest Create(Guid patientId, DateTimeOffset startsAt) =>
        new(patientId, startsAt, 50, "online", true);

    private static async Task<Guid> CreateAppointmentAsync(AvailabilityScene s, DateTimeOffset startsAt)
    {
        await using var db = s.CreateDbContext();
        var result = await Appointments.CreateWithReasonsAsync(db, s.Provider, Create(s.Patient, startsAt), Now, Ct);
        result.Outcome.Should().Be(AppointmentOutcome.Ok);
        return result.Id!.Value;
    }

    private static async Task<AppointmentOutcome> SetStatusAsync(AvailabilityScene s, Guid id, string status)
    {
        await using var db = s.CreateDbContext();
        return await Appointments.SetStatusAsync(db, s.Provider, id, new ChangeAppointmentStatusRequest(status, null), Now, Ct);
    }

    private static async Task<List<AppointmentHistoryEntry>> HistoryAsync(AvailabilityScene s, Guid? appointmentId = null)
    {
        await using var db = s.CreateDbContext();
        return await db.AppointmentHistory.AsNoTracking()
            .Where(h => h.ProviderId == s.Provider && (appointmentId == null || h.AppointmentId == appointmentId))
            .OrderBy(h => h.At).ThenBy(h => h.ToStartsAt).ThenBy(h => h.Action)
            .ToListAsync(Ct);
    }

    // ---- Single appointments ----

    [Fact]
    public async Task CreateWithReasons_Saved_RecordsCreatedByProvider()
    {
        // Arrange
        await using var s = await AvailabilityScene.CreateAsync(fixture, Ct);

        // Act
        var id = await CreateAppointmentAsync(s, Tomorrow);

        // Assert
        var row = (await HistoryAsync(s)).Should().ContainSingle().Subject;
        row.Should().Match<AppointmentHistoryEntry>(h => h.AppointmentId == id && h.PatientId == s.Patient && h.SeriesId == null
            && h.ActorType == "provider" && h.Action == "created" && h.FromStartsAt == null && h.ToStartsAt == Tomorrow
            && h.FromStatus == null && h.ToStatus == "scheduled" && h.At == Now);
    }

    [Fact]
    public async Task CreateWithReasons_Overlapping_LeavesNoHistoryRow()
    {
        // Arrange
        await using var s = await AvailabilityScene.CreateAsync(fixture, Ct);
        await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Tomorrow, "scheduled", Ct);
        await using var db = s.CreateDbContext();

        // Act
        var result = await Appointments.CreateWithReasonsAsync(db, s.Provider, Create(s.Patient, Tomorrow.AddMinutes(30)), Now, Ct);

        // Assert
        result.Outcome.Should().Be(AppointmentOutcome.Overlap);
        (await HistoryAsync(s)).Should().BeEmpty();
    }

    [Fact]
    public async Task UpdateWithReasons_MovedStart_RecordsOldAndNewStartAndStatus()
    {
        // Arrange
        await using var s = await AvailabilityScene.CreateAsync(fixture, Ct);
        var id = await CreateAppointmentAsync(s, Tomorrow);
        (await SetStatusAsync(s, id, "confirmed")).Should().Be(AppointmentOutcome.Ok);
        await using var db = s.CreateDbContext();

        // Act
        var result = await Appointments.UpdateWithReasonsAsync(
            db, s.Provider, id, new UpdateAppointmentRequest(Tomorrow.AddHours(2), 50, "online", true), Now, Ct);

        // Assert
        result.Outcome.Should().Be(AppointmentOutcome.Ok);
        var row = (await HistoryAsync(s, id)).Should().ContainSingle(h => h.Action == "rescheduled").Subject;
        row.ActorType.Should().Be("provider");
        row.FromStartsAt.Should().Be(Tomorrow);
        row.ToStartsAt.Should().Be(Tomorrow.AddHours(2));
        row.FromStatus.Should().Be("confirmed");
        row.ToStatus.Should().Be("scheduled");
    }

    [Fact]
    public async Task UpdateWithReasons_ModalityOnlyOnScheduled_WritesNoRow()
    {
        // Arrange
        await using var s = await AvailabilityScene.CreateAsync(fixture, Ct);
        var id = await CreateAppointmentAsync(s, Tomorrow);
        await using var db = s.CreateDbContext();

        // Act
        var result = await Appointments.UpdateWithReasonsAsync(
            db, s.Provider, id, new UpdateAppointmentRequest(Tomorrow, 50, "presencial", true), Now, Ct);

        // Assert
        result.Outcome.Should().Be(AppointmentOutcome.Ok);
        (await HistoryAsync(s, id)).Select(h => h.Action).Should().Equal("created");
    }

    [Fact]
    public async Task UpdateWithReasons_ModalityOnlyOnConfirmed_RecordsStatusChanged()
    {
        // Arrange
        await using var s = await AvailabilityScene.CreateAsync(fixture, Ct);
        var id = await CreateAppointmentAsync(s, Tomorrow);
        (await SetStatusAsync(s, id, "confirmed")).Should().Be(AppointmentOutcome.Ok);
        await using var db = s.CreateDbContext();

        // Act
        var result = await Appointments.UpdateWithReasonsAsync(
            db, s.Provider, id, new UpdateAppointmentRequest(Tomorrow, 50, "presencial", true), Now, Ct);

        // Assert
        result.Outcome.Should().Be(AppointmentOutcome.Ok);
        var rows = await HistoryAsync(s, id);
        rows.Should().NotContain(h => h.Action == "rescheduled");
        rows.Should().ContainSingle(h => h.Action == "status_changed").Which.Should().Match<AppointmentHistoryEntry>(h =>
            h.ActorType == "provider" && h.FromStartsAt == null && h.ToStartsAt == Tomorrow
            && h.FromStatus == "confirmed" && h.ToStatus == "scheduled");
    }

    [Fact]
    public async Task UpdateWithReasons_IntoATakenSlot_LeavesNoHistoryRow()
    {
        // Arrange
        await using var s = await AvailabilityScene.CreateAsync(fixture, Ct);
        var id = await CreateAppointmentAsync(s, Tomorrow);
        await s.Db.AddAppointmentAsync(s.Provider, s.Patient, Tomorrow.AddHours(2), "scheduled", Ct);
        await using var db = s.CreateDbContext();

        // Act
        var result = await Appointments.UpdateWithReasonsAsync(
            db, s.Provider, id, new UpdateAppointmentRequest(Tomorrow.AddHours(2), 50, "online", true), Now, Ct);

        // Assert
        result.Outcome.Should().Be(AppointmentOutcome.Overlap);
        (await HistoryAsync(s, id)).Select(h => h.Action).Should().Equal("created");
    }

    [Theory]
    [InlineData("confirmed", "confirmed")]
    [InlineData("cancelled", "cancelled")]
    public async Task SetStatus_FromScheduled_RecordsTheStatusChange(string status, string action)
    {
        // Arrange
        await using var s = await AvailabilityScene.CreateAsync(fixture, Ct);
        var id = await CreateAppointmentAsync(s, Tomorrow);

        // Act
        var outcome = await SetStatusAsync(s, id, status);

        // Assert
        outcome.Should().Be(AppointmentOutcome.Ok);
        var row = (await HistoryAsync(s, id)).Should().ContainSingle(h => h.Action == action).Subject;
        row.Should().Match<AppointmentHistoryEntry>(h => h.ActorType == "provider" && h.FromStartsAt == null
            && h.ToStartsAt == Tomorrow && h.FromStatus == "scheduled" && h.ToStatus == status);
    }

    [Fact]
    public async Task SetStatus_AttendedNoShowAndUndo_RecordEachChange()
    {
        // Arrange
        await using var s = await AvailabilityScene.CreateAsync(fixture, Ct);
        var past = Now.AddHours(-2);
        var attended = await CreateAppointmentAsync(s, past);
        var missed = await CreateAppointmentAsync(s, past.AddDays(-1));

        // Act
        (await SetStatusAsync(s, attended, "attended")).Should().Be(AppointmentOutcome.Ok);
        (await SetStatusAsync(s, attended, "scheduled")).Should().Be(AppointmentOutcome.Ok);
        (await SetStatusAsync(s, missed, "no_show")).Should().Be(AppointmentOutcome.Ok);

        // Assert
        var rows = await HistoryAsync(s, attended);
        rows.Should().ContainSingle(h => h.Action == "attended" && h.FromStatus == "scheduled" && h.ToStatus == "attended");
        rows.Should().NotContain(h => h.Action == "rescheduled");
        rows.Should().ContainSingle(h => h.Action == "status_changed" && h.FromStartsAt == null && h.ToStartsAt == past
            && h.FromStatus == "attended" && h.ToStatus == "scheduled");
        (await HistoryAsync(s, missed)).Should().ContainSingle(h => h.Action == "no_show" && h.ActorType == "provider"
            && h.FromStatus == "scheduled" && h.ToStatus == "no_show");
    }

    [Fact]
    public async Task SetStatus_NotStarted_LeavesNoHistoryRow()
    {
        // Arrange
        await using var s = await AvailabilityScene.CreateAsync(fixture, Ct);
        var id = await CreateAppointmentAsync(s, Tomorrow);

        // Act
        var outcome = await SetStatusAsync(s, id, "attended");

        // Assert
        outcome.Should().Be(AppointmentOutcome.NotStarted);
        (await HistoryAsync(s, id)).Select(h => h.Action).Should().Equal("created");
    }

    // ---- Patient and system ----

    [Fact]
    public async Task ConfirmByToken_RecordsConfirmedByPatient()
    {
        // Arrange
        await using var s = await AvailabilityScene.CreateAsync(fixture, Ct);
        var id = await CreateAppointmentAsync(s, Tomorrow);
        var sender = new RecordingEmailSender();
        await using (var db = s.CreateDbContext())
        {
            await NotificationWorkerSteps.SendDueAsync(db, sender, PortalBase, Now, Ct, providerId: s.Provider);
        }
        var token = TokenFrom(sender.Sent.Single(m => m.Text.Contains("/patient/confirmar/", StringComparison.Ordinal)).Text);
        await using var requestDb = s.CreateDbContext();

        // Act
        var outcome = await AppointmentConfirmations.ConfirmByTokenAsync(requestDb, token, Now.AddMinutes(1), Ct);

        // Assert
        outcome.Should().Be(TokenConfirmOutcome.Confirmed);
        var row = (await HistoryAsync(s, id)).Should().ContainSingle(h => h.Action == "confirmed").Subject;
        row.Should().Match<AppointmentHistoryEntry>(h => h.ActorType == "patient" && h.FromStatus == "scheduled"
            && h.ToStatus == "confirmed" && h.ToStartsAt == Tomorrow && h.At == Now.AddMinutes(1));
    }

    [Fact]
    public async Task ConfirmFromPortal_RecordsConfirmedByPatient()
    {
        // Arrange
        await using var s = await AvailabilityScene.CreateAsync(fixture, Ct);
        var id = await CreateAppointmentAsync(s, Tomorrow);
        var account = Guid.NewGuid();
        await s.Db.ExecuteAsync(
            """
            INSERT INTO "PatientAccounts" ("Id", "ExternalSubject", "Email", "FirstName", "LastName")
            VALUES (@account, @sub, @email, 'Portal', 'User');
            UPDATE "Patients" SET "AccountId" = @account WHERE "Id" = @id;
            """,
            Ct, ("account", account), ("sub", Guid.NewGuid()), ("email", $"{account:N}@portal.test"), ("id", s.Patient));
        await using var db = s.CreateDbContext();

        // Act
        var outcome = await AppointmentConfirmations.ConfirmFromPortalAsync(db, account, id, Now.AddMinutes(1), Ct);

        // Assert
        outcome.Should().Be(PortalConfirmOutcome.Ok);
        (await HistoryAsync(s, id)).Should().ContainSingle(h => h.Action == "confirmed" && h.ActorType == "patient"
            && h.FromStatus == "scheduled" && h.ToStatus == "confirmed");
    }

    [Fact]
    public async Task CancelOverdue_RecordsCancelledBySystem()
    {
        // Arrange
        await using var s = await AvailabilityScene.CreateAsync(fixture, Ct);
        var id = await CreateAppointmentAsync(s, Tomorrow);
        await using var db = s.CreateDbContext();
        await NotificationWorkerSteps.SendDueAsync(db, new RecordingEmailSender(), PortalBase, Now, Ct, providerId: s.Provider);

        // Act
        var cancelled = await NotificationWorkerSteps.CancelOverdueAsync(db, Now.AddMinutes(61), Ct, providerId: s.Provider);

        // Assert
        cancelled.Should().Be(1);
        (await HistoryAsync(s, id)).Should().ContainSingle(h => h.Action == "cancelled" && h.ActorType == "system"
            && h.FromStatus == "scheduled" && h.ToStatus == "cancelled" && h.At == Now.AddMinutes(61));
    }

    // ---- Blocks ----

    [Fact]
    public async Task BlockCreate_CancellingAffected_RecordsBlockCancelledForEach()
    {
        // Arrange
        await using var s = await AvailabilityScene.CreateAsync(fixture, Ct);
        var monday10 = new DateTimeOffset(2026, 11, 16, 13, 0, 0, TimeSpan.Zero);
        var scheduled = await s.Db.AddAppointmentAsync(s.Provider, s.Patient, monday10, "scheduled", Ct);
        var confirmed = await s.Db.AddAppointmentAsync(s.Provider, s.Patient, monday10.AddDays(1), "confirmed", Ct);
        await using var db = s.CreateDbContext();

        // Act
        var result = await Blocks.CreateAsync(db, s.Provider,
            new BlockRequest("vacation", monday10, monday10.AddDays(4), AllDay: true, CancelAffected: true,
                ExpectedAppointmentIds: [scheduled, confirmed]),
            Now, Ct);

        // Assert
        result.Outcome.Should().Be(BlockOutcome.Ok);
        var rows = await HistoryAsync(s);
        rows.Should().HaveCount(2).And.OnlyContain(h => h.Action == "block_cancelled" && h.ActorType == "provider" && h.ToStatus == "cancelled");
        rows.Should().ContainSingle(h => h.AppointmentId == scheduled && h.FromStatus == "scheduled");
        rows.Should().ContainSingle(h => h.AppointmentId == confirmed && h.FromStatus == "confirmed");
    }

    [Fact]
    public async Task BlockCreate_ExpectedIdsChanged_LeavesNoHistoryRow()
    {
        // Arrange
        await using var s = await AvailabilityScene.CreateAsync(fixture, Ct);
        var monday10 = new DateTimeOffset(2026, 11, 16, 13, 0, 0, TimeSpan.Zero);
        await s.Db.AddAppointmentAsync(s.Provider, s.Patient, monday10, "scheduled", Ct);
        await using var db = s.CreateDbContext();

        // Act
        var result = await Blocks.CreateAsync(db, s.Provider,
            new BlockRequest("vacation", monday10, monday10.AddDays(4), AllDay: true, CancelAffected: true, ExpectedAppointmentIds: []),
            Now, Ct);

        // Assert
        result.Outcome.Should().Be(BlockOutcome.Changed);
        (await HistoryAsync(s)).Should().BeEmpty();
    }

    // ---- Series ----

    [Fact]
    public async Task SeriesCreate_RecordsSeriesCreatedByProvider_AndEachOccurrenceCreatedBySystem()
    {
        // Arrange
        await using var s = await AvailabilityScene.CreateAsync(fixture, Ct);

        // Act
        var created = await SeriesScene.CreateSeriesAsync(s, Ct, SeriesScene.Weekly(s.Patient, count: 3));

        // Assert
        var occurrences = await SeriesScene.OccurrencesAsync(s, Ct, created.SeriesId);
        var rows = await HistoryAsync(s);
        rows.Should().ContainSingle(h => h.Action == "series_created").Which.Should().Match<AppointmentHistoryEntry>(h =>
            h.ActorType == "provider" && h.SeriesId == created.SeriesId && h.AppointmentId == null && h.ToStartsAt == SeriesScene.Tuesday14);
        var generated = rows.Where(h => h.Action == "created").ToList();
        generated.Select(h => h.AppointmentId).Should().BeEquivalentTo(occurrences.Select(a => (Guid?)a.Id));
        generated.Should().OnlyContain(h => h.ActorType == "system" && h.SeriesId == created.SeriesId && h.ToStatus == "scheduled");
    }

    [Fact]
    public async Task SeriesExtension_RecordsGeneratedOccurrencesBySystem()
    {
        // Arrange
        await using var s = await AvailabilityScene.CreateAsync(fixture, Ct);
        var created = await SeriesScene.CreateSeriesAsync(s, Ct);
        var before = (await HistoryAsync(s)).Count(h => h.Action == "created");
        await using var db = s.CreateDbContext();

        // Act
        var run = await SeriesExtensionJob.RunOnceAsync(db, Now.AddDays(7), Ct, providerId: s.Provider);

        // Assert
        run.Created.Should().Be(1);
        var last = (await SeriesScene.OccurrencesAsync(s, Ct, created.SeriesId))[^1];
        var rows = (await HistoryAsync(s)).Where(h => h.Action == "created").ToList();
        rows.Should().HaveCount(before + 1);
        rows.Should().ContainSingle(h => h.AppointmentId == last.Id).Which.Should().Match<AppointmentHistoryEntry>(h =>
            h.ActorType == "system" && h.SeriesId == created.SeriesId && h.ToStartsAt == last.StartsAt && h.At == Now.AddDays(7));
    }

    [Fact]
    public async Task SeriesSplit_RecordsTheSplit_TheRemovedAndRelinkedOccurrences_AndTheRegeneratedOnes()
    {
        // Arrange: four weekly sessions from Tuesday 17/11; the third is confirmed, so it stays and is re-linked.
        await using var s = await AvailabilityScene.CreateAsync(fixture, Ct);
        var created = await SeriesScene.CreateSeriesAsync(s, Ct, SeriesScene.Weekly(s.Patient, count: 4));
        var occurrences = await SeriesScene.OccurrencesAsync(s, Ct, created.SeriesId);
        await SeriesScene.SetStatusAsync(s, occurrences[2].Id, "confirmed", Ct);
        await using var db = s.CreateDbContext();

        // Act: from the second session on, Thursdays at 16:00.
        var split = await SeriesService.SplitAsync(db, s.Provider, created.SeriesId,
            new SplitSeriesRequest(occurrences[1].Id, 4, "16:00", 50, "online", true), Now, Ct);

        // Assert
        split.Outcome.Should().Be(SeriesOutcome.Ok);
        var next = split.Value!.NewSeriesId;
        var rows = await HistoryAsync(s);
        var splits = rows.Where(h => h.Action == "series_split").ToList();
        splits.Should().ContainSingle(h => h.AppointmentId == null).Which.Should().Match<AppointmentHistoryEntry>(h =>
            h.SeriesId == next && h.ActorType == "provider" && h.FromStartsAt == occurrences[1].StartsAt && h.ToStartsAt != null);
        splits.Should().ContainSingle(h => h.AppointmentId == occurrences[2].Id).Which.Should().Match<AppointmentHistoryEntry>(h =>
            h.SeriesId == next && h.FromStartsAt == null && h.ToStartsAt == occurrences[2].StartsAt
            && h.FromStatus == "confirmed" && h.ToStatus == "confirmed");
        foreach (var removed in new[] { occurrences[1], occurrences[3] })
        {
            splits.Should().ContainSingle(h => h.AppointmentId == removed.Id).Which.Should().Match<AppointmentHistoryEntry>(h =>
                h.SeriesId == created.SeriesId && h.FromStartsAt == removed.StartsAt && h.ToStartsAt == null
                && h.FromStatus == "scheduled" && h.ToStatus == null);
        }
        var regenerated = await SeriesScene.OccurrencesAsync(s, Ct, next);
        var newIds = regenerated.Where(a => a.Id != occurrences[2].Id).Select(a => (Guid?)a.Id).ToList();
        newIds.Should().NotBeEmpty();
        rows.Where(h => h.Action == "created" && h.SeriesId == next).Select(h => h.AppointmentId).Should().BeEquivalentTo(newIds);
        rows.Where(h => h.Action == "created" && h.SeriesId == next).Should().OnlyContain(h => h.ActorType == "system");
    }

    [Fact]
    public async Task SeriesEnd_RecordsSeriesEnded_AndEachCancelledOccurrence()
    {
        // Arrange
        await using var s = await AvailabilityScene.CreateAsync(fixture, Ct);
        var created = await SeriesScene.CreateSeriesAsync(s, Ct, SeriesScene.Weekly(s.Patient, count: 4));
        var occurrences = await SeriesScene.OccurrencesAsync(s, Ct, created.SeriesId);
        await using var db = s.CreateDbContext();

        // Act: from the third session (Tuesday 01/12) on.
        var ended = await SeriesService.EndAsync(db, s.Provider, created.SeriesId, new EndSeriesRequest(new DateOnly(2026, 12, 1)), Now, Ct);

        // Assert
        ended.Outcome.Should().Be(SeriesOutcome.Ok);
        ended.Value!.Cancelled.Should().Be(2);
        var rows = await HistoryAsync(s);
        rows.Should().ContainSingle(h => h.Action == "series_ended").Which.Should().Match<AppointmentHistoryEntry>(h =>
            h.SeriesId == created.SeriesId && h.AppointmentId == null && h.ActorType == "provider");
        rows.Where(h => h.Action == "cancelled").Select(h => h.AppointmentId)
            .Should().BeEquivalentTo(new Guid?[] { occurrences[2].Id, occurrences[3].Id });
        rows.Where(h => h.Action == "cancelled").Should().OnlyContain(h =>
            h.SeriesId == created.SeriesId && h.ActorType == "provider" && h.FromStatus == "scheduled" && h.ToStatus == "cancelled");
    }

    private static string TokenFrom(string text)
    {
        const string marker = "/patient/confirmar/";
        var start = text.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        var end = start;
        while (end < text.Length && !char.IsWhiteSpace(text[end]))
        {
            end++;
        }
        return text[start..end];
    }
}
