using Anamnys.Server.Notifications;
using Anamnys.Server.Tiss;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using static Anamnys.Tests.Tiss.TissScene;

namespace Anamnys.Tests.Tiss;

// design/specs/2026-12-02-insurer-authorizations-design.md §2 "Notifications", §3 "Daily job", §5: one bell notice when an
// authorization enters "alerta" and one when it is "encerrada", never repeated; discarded patients skipped; provider-scoped.
[Collection(SharedAppHostCollection.Name)]
public class AuthorizationAlertJobTests(SharedAppHostFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<Anamnys.Server.Data.Entities.Notification>> NoticesAsync(TissScene s, Guid provider)
    {
        await using var db = s.CreateDbContext();
        return await db.Notifications.AsNoTracking()
            .Where(n => n.ProviderId == provider && n.SubjectType == "insurer_authorization")
            .OrderBy(n => n.Kind).ToListAsync(Ct);
    }

    private static async Task LinkGuidesAsync(TissScene s, Guid plan, Guid authorization, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct);
            await s.LinkGuideAsync(guide, authorization, Ct);
        }
    }

    [Fact]
    public async Task RunOnce_TenOfTwelveSessionsAndFifteenDaysLeft_InsertsOneAlertNoticeAndNothingOnTheSecondRun()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var auth = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, sessions: 12, until: Today.AddDays(15));
        await LinkGuidesAsync(s, plan, auth, 10);
        await using var db = s.CreateDbContext();

        // Act
        var first = await AuthorizationAlertJob.RunOnceAsync(db, Now, Ct, providerId: s.Provider);
        var second = await AuthorizationAlertJob.RunOnceAsync(db, Now, Ct, providerId: s.Provider);

        // Assert
        first.Should().Be((1, 0));
        second.Should().Be((0, 0));
        var notices = await NoticesAsync(s, s.Provider);
        notices.Should().ContainSingle();
        notices[0].Kind.Should().Be("authorization_low");
        notices[0].SubjectId.Should().Be(auth);
        notices[0].Channel.Should().Be("in_app");
        notices[0].ReadAt.Should().BeNull();
        var page = await ProviderNotifications.ListAsync(db, s.Provider, 1, Ct);
        page.Items.Should().ContainSingle(i => i.Kind == "authorization_low" && i.PatientId == s.Patient && i.PatientName!.StartsWith("Ana"));
        page.UnreadCount.Should().Be(1);
    }

    [Fact]
    public async Task RunOnce_AlertThenExhausted_AddsTheClosedNoticeOnceMore()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var auth = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, sessions: 4);
        await LinkGuidesAsync(s, plan, auth, 2);
        await using var db = s.CreateDbContext();
        await AuthorizationAlertJob.RunOnceAsync(db, Now, Ct, providerId: s.Provider);
        await LinkGuidesAsync(s, plan, auth, 2);

        // Act
        var closed = await AuthorizationAlertJob.RunOnceAsync(db, Now, Ct, providerId: s.Provider);
        var again = await AuthorizationAlertJob.RunOnceAsync(db, Now, Ct, providerId: s.Provider);

        // Assert
        closed.Should().Be((0, 1));
        again.Should().Be((0, 0));
        (await NoticesAsync(s, s.Provider)).Select(n => n.Kind).Should().Equal("authorization_closed", "authorization_low");
    }

    [Fact]
    public async Task RunOnce_ExpiredAndActive_ClosedGetsANoticeAndActiveGetsNone()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "VENCIDA", from: Today.AddDays(-90), until: Today.AddDays(-1));
        await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "ATIVA", sessions: 12, until: Today.AddDays(16));
        await using var db = s.CreateDbContext();

        // Act
        var run = await AuthorizationAlertJob.RunOnceAsync(db, Now, Ct, providerId: s.Provider);

        // Assert
        run.Should().Be((0, 1));
        (await NoticesAsync(s, s.Provider)).Should().ContainSingle(n => n.Kind == "authorization_closed");
    }

    [Fact]
    public async Task RunOnce_OneNoticeAlreadyExists_DoesNotStopTheOthers()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var first = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "A", from: Today.AddDays(-90), until: Today.AddDays(-1));
        var second = await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, number: "B", from: Today.AddDays(-90), until: Today.AddDays(-2));
        await s.Db.ExecuteAsync("""
            INSERT INTO "Notifications" ("ProviderId","Kind","SubjectType","SubjectId","Channel","ScheduledFor","SentAt","DeliveryStatus","DedupeKey")
            VALUES (@p, 'authorization_closed', 'insurer_authorization', @a, 'in_app', now(), now(), 'sent', @k)
            """, Ct, ("p", s.Provider), ("a", first), ("k", AuthorizationAlertJob.DedupeKey(AuthorizationAlertJob.ClosedKind, first)));
        await using var db = s.CreateDbContext();

        // Act
        var run = await AuthorizationAlertJob.RunOnceAsync(db, Now, Ct, providerId: s.Provider);

        // Assert
        run.Should().Be((0, 1));
        (await NoticesAsync(s, s.Provider)).Select(n => n.SubjectId).Should().BeEquivalentTo([first, second]);
    }

    [Fact]
    public async Task RunOnce_DiscardedPatientAndOtherProvider_AreSkippedOrScoped()
    {
        // Arrange
        await using var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        await s.AddAuthorizationAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, sessions: 2);
        var otherPlan = await s.AddPlanAsync(s.OtherProvider, s.OtherPatient, s.OtherInsurer, true, Ct);
        await s.AddAuthorizationAsync(s.OtherProvider, s.OtherPatient, otherPlan, s.OtherInsurer, Ct, sessions: 2);
        await s.Db.ExecuteAsync("""UPDATE "Patients" SET "DiscardedAt" = now() WHERE "Id" = @p""", Ct, ("p", s.Patient));
        await using var db = s.CreateDbContext();

        // Act
        var run = await AuthorizationAlertJob.RunOnceAsync(db, Now, Ct, providerId: s.Provider);
        var rest = await AuthorizationAlertJob.RunOnceAsync(db, Now, Ct);

        // Assert
        run.Should().Be((0, 0));
        rest.Should().Be((1, 0));
        (await NoticesAsync(s, s.Provider)).Should().BeEmpty();
        (await NoticesAsync(s, s.OtherProvider)).Should().ContainSingle();
    }
}
