using Anamnys.Server.AccessLogs;
using Anamnys.Tests.Retention;
using FluentAssertions;

namespace Anamnys.Tests.AccessLogs;

// design/specs/2026-12-06-phi-read-logging-design.md §6, §9: reads and appointment changes merged newest first, 50 per page,
// inside the period, scoped to the provider; one appointment's history oldest first. Scratch database from the bootstrap script.
[Collection(SharedAppHostCollection.Name)]
public class AccessLogQueriesTests(SharedAppHostFixture fixture)
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly (DateTimeOffset From, DateTimeOffset To) Wide = (T0.AddDays(-30), T0.AddDays(30));
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ForPatient_MergesReadsAndChanges_NewestFirst_WithNullsForTheOtherKind()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var (provider, patient) = await SeedAsync(s);
        var note = Guid.NewGuid();
        var appointment = Guid.NewGuid();
        await AddReadAsync(s, provider, patient, "note", note, first: T0, last: T0.AddMinutes(8), count: 3);
        await AddChangeAsync(s, provider, patient, appointment, "rescheduled", T0.AddMinutes(5),
            fromStartsAt: T0.AddDays(1), toStartsAt: T0.AddDays(1).AddHours(2));
        await AddReadAsync(s, provider, patient, "record", null, first: T0.AddMinutes(-20), last: T0.AddMinutes(-20));
        await using var db = s.CreateDbContext();

        // Act
        var page = await AccessLogQueries.ForPatientAsync(db, provider, patient, Wide.From, Wide.To, 1, Ct);

        // Assert
        page.Should().NotBeNull();
        page!.Page.Should().Be(1);
        page.HasMore.Should().BeFalse();
        page.Items.Select(i => (i.Kind, i.Resource ?? i.Action)).Should().Equal(("read", "note"), ("appointment", "rescheduled"), ("read", "record"));
        page.Items[0].Should().Be(new AccessLogItem("read", "note", note, "provider", 3, T0, T0.AddMinutes(8), null, null, null, null, null, null));
        page.Items[1].Should().Be(new AccessLogItem("appointment", null, null, "provider", null, T0.AddMinutes(5), T0.AddMinutes(5), "rescheduled",
            T0.AddDays(1), T0.AddDays(1).AddHours(2), null, null, appointment));
    }

    [Fact]
    public async Task ForPatient_Pages50_AndSaysWhetherThereIsMore()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var (provider, patient) = await SeedAsync(s);
        for (var i = 0; i < 40; i++)
        {
            await AddReadAsync(s, provider, patient, "note", Guid.NewGuid(), T0.AddMinutes(-i), T0.AddMinutes(-i));
        }
        for (var i = 0; i < 11; i++)
        {
            await AddChangeAsync(s, provider, patient, Guid.NewGuid(), "created", T0.AddMinutes(-100 - i));
        }
        await using var db = s.CreateDbContext();

        // Act
        var first = await AccessLogQueries.ForPatientAsync(db, provider, patient, Wide.From, Wide.To, 1, Ct);
        var second = await AccessLogQueries.ForPatientAsync(db, provider, patient, Wide.From, Wide.To, 2, Ct);
        var third = await AccessLogQueries.ForPatientAsync(db, provider, patient, Wide.From, Wide.To, 3, Ct);

        // Assert
        (first!.Items.Count, first.HasMore).Should().Be((50, true));
        (second!.Items.Count, second.HasMore, second.Page).Should().Be((1, false, 2));
        second.Items.Single().LastAt.Should().Be(T0.AddMinutes(-110));
        first.Items.Should().BeInDescendingOrder(i => i.LastAt);
        (third!.Items.Count, third.HasMore).Should().Be((0, false));
    }

    [Fact]
    public async Task ForPatient_KeepsOnlyThePeriod_ByLastAtForReadsAndAtForChanges()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var (provider, patient) = await SeedAsync(s);
        await AddReadAsync(s, provider, patient, "note", null, T0.AddDays(-11), T0.AddDays(-9));  // last read inside
        await AddReadAsync(s, provider, patient, "record", null, T0.AddDays(-12), T0.AddDays(-11)); // before
        await AddChangeAsync(s, provider, patient, Guid.NewGuid(), "created", T0.AddDays(-5));     // inside
        await AddChangeAsync(s, provider, patient, Guid.NewGuid(), "cancelled", T0);               // at "to": excluded
        await using var db = s.CreateDbContext();

        // Act
        var page = await AccessLogQueries.ForPatientAsync(db, provider, patient, T0.AddDays(-10), T0, 1, Ct);

        // Assert
        page!.Items.Select(i => i.Resource ?? i.Action).Should().Equal("created", "note");
    }

    [Fact]
    public async Task ForPatient_ForeignUnknownOrDiscardedPatient_IsNull_AndOtherPatientsRowsStayOut()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var (provider, patient) = await SeedAsync(s);
        var other = await s.AddPatientAsync(provider, "Bia", Ct);
        var stranger = await s.AddProviderAsync(Ct);
        var discarded = await s.AddPatientAsync(provider, "Caio", Ct, discardedAt: T0.AddDays(-1));
        await AddReadAsync(s, provider, other, "note", null, T0, T0);
        await AddChangeAsync(s, provider, other, Guid.NewGuid(), "created", T0);
        await using var db = s.CreateDbContext();

        // Act
        var own = await AccessLogQueries.ForPatientAsync(db, provider, patient, Wide.From, Wide.To, 1, Ct);
        var foreign = await AccessLogQueries.ForPatientAsync(db, stranger, patient, Wide.From, Wide.To, 1, Ct);
        var unknown = await AccessLogQueries.ForPatientAsync(db, provider, Guid.NewGuid(), Wide.From, Wide.To, 1, Ct);
        var gone = await AccessLogQueries.ForPatientAsync(db, provider, discarded, Wide.From, Wide.To, 1, Ct);

        // Assert
        own!.Items.Should().BeEmpty();
        foreign.Should().BeNull();
        unknown.Should().BeNull();
        gone.Should().BeNull();
    }

    [Fact]
    public async Task ForAppointment_OldestFirst_ForeignOrUnknownIsNull_AndADeletedOccurrenceKeepsItsHistory()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var (provider, patient) = await SeedAsync(s);
        var stranger = await s.AddProviderAsync(Ct);
        var appointment = await s.AddAppointmentAsync(provider, patient, T0.AddDays(2), "scheduled", Ct);
        var quiet = await s.AddAppointmentAsync(provider, patient, T0.AddDays(3), "scheduled", Ct);
        var deleted = Guid.NewGuid();
        await AddChangeAsync(s, provider, patient, appointment, "confirmed", T0.AddMinutes(10), actor: "patient", fromStatus: "scheduled",
            toStatus: "confirmed");
        await AddChangeAsync(s, provider, patient, appointment, "created", T0);
        await AddChangeAsync(s, provider, patient, deleted, "created", T0, actor: "system");
        await using var db = s.CreateDbContext();

        // Act
        var history = await AccessLogQueries.ForAppointmentAsync(db, provider, appointment, Ct);
        var empty = await AccessLogQueries.ForAppointmentAsync(db, provider, quiet, Ct);
        var orphan = await AccessLogQueries.ForAppointmentAsync(db, provider, deleted, Ct);
        var foreign = await AccessLogQueries.ForAppointmentAsync(db, stranger, appointment, Ct);
        var unknown = await AccessLogQueries.ForAppointmentAsync(db, provider, Guid.NewGuid(), Ct);

        // Assert
        history!.Items.Should().Equal(
            new AppointmentHistoryItem("provider", "created", null, null, null, null, T0),
            new AppointmentHistoryItem("patient", "confirmed", null, null, "scheduled", "confirmed", T0.AddMinutes(10)));
        empty!.Items.Should().BeEmpty();
        orphan!.Items.Should().ContainSingle().Which.ActorType.Should().Be("system");
        foreign.Should().BeNull();
        unknown.Should().BeNull();
    }

    private static async Task<(Guid Provider, Guid Patient)> SeedAsync(RetentionScratch s)
    {
        var provider = await s.AddProviderAsync(Ct);
        return (provider, await s.AddPatientAsync(provider, "Ana", Ct));
    }

    internal static Task AddReadAsync(
        RetentionScratch s, Guid provider, Guid patient, string resource, Guid? resourceId, DateTimeOffset first, DateTimeOffset last, int count = 1) =>
        s.ExecuteAsync(
            """
            INSERT INTO "AccessLogs" ("ProviderId","ActorType","Actor","Scope","PatientId","Resource","ResourceId","WindowStart","Count","At","LastAt")
            VALUES (@p, 'provider', @p::text, @r, @pa, @r, @rid, date_trunc('hour', @first), @count, @first, @last)
            """, Ct, ("p", provider), ("pa", patient), ("r", resource), ("rid", (object?)resourceId ?? DBNull.Value),
            ("first", first.ToUniversalTime()), ("last", last.ToUniversalTime()), ("count", count));

    internal static Task AddChangeAsync(
        RetentionScratch s, Guid provider, Guid patient, Guid appointment, string action, DateTimeOffset at, string actor = "provider",
        DateTimeOffset? fromStartsAt = null, DateTimeOffset? toStartsAt = null, string? fromStatus = null, string? toStatus = null) =>
        s.ExecuteAsync(
            """
            INSERT INTO "AppointmentHistory" ("ProviderId","PatientId","AppointmentId","ActorType","Action","FromStartsAt","ToStartsAt","FromStatus","ToStatus","At")
            VALUES (@p, @pa, @a, @actor, @action, @fs, @ts, @fst, @tst, @at)
            """, Ct, ("p", provider), ("pa", patient), ("a", appointment), ("actor", actor), ("action", action),
            ("fs", (object?)fromStartsAt?.ToUniversalTime() ?? DBNull.Value), ("ts", (object?)toStartsAt?.ToUniversalTime() ?? DBNull.Value),
            ("fst", (object?)fromStatus ?? DBNull.Value), ("tst", (object?)toStatus ?? DBNull.Value), ("at", at.ToUniversalTime()));
}

// The period of the "Acessos" tab: practice-calendar days (America/Sao_Paulo, UTC-3), both inclusive. Pure.
public class AccessLogPeriodTests
{
    [Fact]
    public void Period_IsFromTheStartOfFromToTheStartOfTheDayAfterTo_InThePracticeZone()
    {
        // Act
        var (from, to) = AccessLogQueries.Period(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));

        // Assert
        from.Should().Be(new DateTimeOffset(2026, 11, 1, 3, 0, 0, TimeSpan.Zero));
        to.Should().Be(new DateTimeOffset(2026, 12, 1, 3, 0, 0, TimeSpan.Zero));
        from.Offset.Should().Be(TimeSpan.Zero);
    }
}
