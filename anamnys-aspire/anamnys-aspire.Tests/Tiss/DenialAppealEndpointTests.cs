using System.Text.Json;
using Anamnys.Server.Tiss;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static Anamnys.Tests.Tiss.TissScene;

namespace Anamnys.Tests.Tiss;

// design/specs/2026-12-03-denial-history-design.md §3: PUT denials/{id}/appeal. none to sent (with a date), sent to recovered (amount up
// to the denied amount) or kept, and sent back to none to undo; the guide row is locked; provider-scoped, no-store, audited with ids and
// codes only. The answer is the guide's detail.
[Collection(SharedAppHostCollection.Name)]
public class DenialAppealEndpointTests(SharedAppHostFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(TissScene Scene, Guid Guide, Guid Denial)> DeniedAsync(string appeal = "none", decimal? recovered = null)
    {
        var s = await CreateAsync(fixture, Ct);
        var plan = await s.AddPlanAsync(s.Provider, s.Patient, s.Insurer, true, Ct);
        var guide = await s.AddGuideAsync(s.Provider, s.Patient, plan, s.Insurer, Ct, status: "submitted");
        await s.ReturnGuideAsync(guide, "paid", Today);
        var denial = await s.AddDenialAsync(s.Provider, guide, "1001", 100m, appeal: appeal, recovered: recovered, sentAt: Today);
        return (s, guide, denial);
    }

    private static async Task<(string Status, DateOnly? SentAt, decimal? Recovered, bool Resolved)> StateAsync(TissScene s, Guid denial)
    {
        await using var db = s.CreateDbContext();
        var d = await db.Denials.SingleAsync(x => x.Id == denial, Ct);
        return (d.AppealStatus, d.AppealSentAt, d.RecoveredAmount, d.ResolvedAt is not null);
    }

    [Fact]
    public async Task Appeal_SentThenRecovered_WalksTheTransitionsAndAuditsIdsAndCodesOnly()
    {
        // Arrange
        var (s, guide, denial) = await DeniedAsync();
        await using var scene = s;
        await using var db = s.CreateDbContext();

        // Act
        var sent = await TissHttp.ExecuteAsync(http => DenialEndpoints.AppealAsync(http, db, s.Provider, denial, new("sent", Today, null), Now, Ct));
        var recovered = await TissHttp.ExecuteAsync(http => DenialEndpoints.AppealAsync(http, db, s.Provider, denial, new("recovered", null, 60.5m), Now.AddDays(1), Ct));

        // Assert
        sent.Status.Should().Be(StatusCodes.Status200OK);
        sent.CacheControl.Should().Be("no-store");
        sent.Json.GetProperty("id").GetGuid().Should().Be(guide);
        var sentDenial = sent.Json.GetProperty("denials").EnumerateArray().Single();
        sentDenial.GetProperty("appealStatus").GetString().Should().Be("sent");
        sentDenial.GetProperty("appealSentAt").GetString().Should().Be("2026-11-10");
        recovered.Json.GetProperty("denials").EnumerateArray().Single().GetProperty("recoveredAmount").GetDecimal().Should().Be(60.5m);
        (await StateAsync(s, denial)).Should().Be(("recovered", Today, 60.5m, true));
        var audit = await s.AuditAsync("denial_appeal_changed", Ct);
        audit.Should().HaveCount(2);
        audit[0].Should().Be($"none>sent  {denial} {guide} 1001");
        audit[1].Should().Be($"sent>recovered  {denial} {guide} 1001");
    }

    [Fact]
    public async Task Appeal_SentWithoutADate_UsesTodayInTheProvidersZone()
    {
        // Arrange
        var (s, _, denial) = await DeniedAsync();
        await using var scene = s;
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => DenialEndpoints.AppealAsync(http, db, s.Provider, denial, new("sent", null, null), Now, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status200OK);
        (await StateAsync(s, denial)).SentAt.Should().Be(Today);
    }

    [Fact]
    public async Task Appeal_Kept_ResolvesWithoutAnAmount()
    {
        // Arrange
        var (s, _, denial) = await DeniedAsync("sent");
        await using var scene = s;
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => DenialEndpoints.AppealAsync(http, db, s.Provider, denial, new("kept", null, null), Now, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status200OK);
        (await StateAsync(s, denial)).Should().Be(("kept", Today, null, true));
    }

    [Fact]
    public async Task Appeal_SentBackToNone_UndoesTheSend()
    {
        // Arrange
        var (s, _, denial) = await DeniedAsync("sent");
        await using var scene = s;
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => DenialEndpoints.AppealAsync(http, db, s.Provider, denial, new("none", null, null), Now, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status200OK);
        (await StateAsync(s, denial)).Should().Be(("none", null, null, false));
    }

    [Theory]
    [InlineData("none", "recovered")]
    [InlineData("none", "kept")]
    [InlineData("none", "none")]
    [InlineData("sent", "sent")]
    [InlineData("recovered", "none")]
    [InlineData("recovered", "kept")]
    [InlineData("kept", "none")]
    [InlineData("kept", "sent")]
    public async Task Appeal_DisallowedTransition_Is409_AndChangesNothing(string from, string to)
    {
        // Arrange
        var (s, _, denial) = await DeniedAsync(from, recovered: from == "recovered" ? 10m : null);
        await using var scene = s;
        await using var db = s.CreateDbContext();
        var body = new AppealRequest(to, Today, to == "recovered" ? 10m : null);

        // Act
        var answer = await TissHttp.ExecuteAsync(http => DenialEndpoints.AppealAsync(http, db, s.Provider, denial, body, Now, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status409Conflict);
        answer.Code.Should().Be("invalid_transition");
        (await StateAsync(s, denial)).Status.Should().Be(from);
        (await s.AuditAsync("denial_appeal_changed", Ct)).Should().BeEmpty();
    }

    public static TheoryData<string, string> InvalidBodies => new()
    {
        { "no body", "invalid_status" },
        { "no status", "invalid_status" },
        { "unknown status", "invalid_status" },
        { "future sent date", "invalid_sent_at" },
        { "sent before the return", "invalid_sent_at" },
        { "recovered without amount", "invalid_recovered_amount" },
        { "recovered zero", "invalid_recovered_amount" },
        { "recovered above the denied amount", "invalid_recovered_amount" },
        { "recovered three decimals", "invalid_recovered_amount" },
    };

    [Theory]
    [MemberData(nameof(InvalidBodies))]
    public async Task Appeal_InvalidBody_Is400_AndChangesNothing(string name, string code)
    {
        // Arrange
        var sentFirst = name.StartsWith("recovered", StringComparison.Ordinal);
        var (s, _, denial) = await DeniedAsync(sentFirst ? "sent" : "none");
        await using var scene = s;
        await using var db = s.CreateDbContext();
        AppealRequest? body = name switch
        {
            "no body" => null,
            "no status" => new(null, null, null),
            "unknown status" => new("done", null, null),
            "future sent date" => new("sent", Today.AddDays(1), null),
            "sent before the return" => new("sent", Today.AddDays(-1), null),
            "recovered without amount" => new("recovered", null, null),
            "recovered zero" => new("recovered", null, 0m),
            "recovered above the denied amount" => new("recovered", null, 100.01m),
            "recovered three decimals" => new("recovered", null, 10.001m),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };

        // Act
        var answer = await TissHttp.ExecuteAsync(http => DenialEndpoints.AppealAsync(http, db, s.Provider, denial, body, Now, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status400BadRequest);
        answer.Code.Should().Be(code);
        (await StateAsync(s, denial)).Status.Should().Be(sentFirst ? "sent" : "none");
    }

    [Fact]
    public async Task Appeal_RecoveredUpToTheDeniedAmount_IsAccepted()
    {
        // Arrange
        var (s, _, denial) = await DeniedAsync("sent");
        await using var scene = s;
        await using var db = s.CreateDbContext();

        // Act
        var answer = await TissHttp.ExecuteAsync(http => DenialEndpoints.AppealAsync(http, db, s.Provider, denial, new("recovered", null, 100m), Now, Ct));

        // Assert
        answer.Status.Should().Be(StatusCodes.Status200OK);
        (await StateAsync(s, denial)).Recovered.Should().Be(100m);
    }

    [Fact]
    public async Task Appeal_ForeignOrUnknownDenial_Is404()
    {
        // Arrange
        var (s, _, denial) = await DeniedAsync();
        await using var scene = s;
        await using var db = s.CreateDbContext();

        // Act
        var foreign = await TissHttp.ExecuteAsync(http => DenialEndpoints.AppealAsync(http, db, s.OtherProvider, denial, new("sent", null, null), Now, Ct));
        var unknown = await TissHttp.ExecuteAsync(http => DenialEndpoints.AppealAsync(http, db, s.Provider, Guid.NewGuid(), new("sent", null, null), Now, Ct));

        // Assert
        foreign.Status.Should().Be(StatusCodes.Status404NotFound);
        unknown.Status.Should().Be(StatusCodes.Status404NotFound);
        (await StateAsync(s, denial)).Status.Should().Be("none");
    }

    [Fact]
    public async Task Appeal_TwoConcurrentSends_OneWinsAndTheOtherSeesTheNewState()
    {
        // Arrange
        var (s, _, denial) = await DeniedAsync();
        await using var scene = s;
        await using var dbA = s.CreateDbContext();
        await using var dbB = s.CreateDbContext();

        // Act
        var a = TissHttp.ExecuteAsync(http => DenialEndpoints.AppealAsync(http, dbA, s.Provider, denial, new("sent", null, null), Now, Ct));
        var b = TissHttp.ExecuteAsync(http => DenialEndpoints.AppealAsync(http, dbB, s.Provider, denial, new("sent", null, null), Now, Ct));
        var answers = await Task.WhenAll(a, b);

        // Assert
        answers.Count(x => x.Status == StatusCodes.Status200OK).Should().Be(1);
        answers.Single(x => x.Status != StatusCodes.Status200OK).Status.Should().Be(StatusCodes.Status409Conflict);
        (await s.AuditAsync("denial_appeal_changed", Ct)).Should().HaveCount(1);
    }
}
