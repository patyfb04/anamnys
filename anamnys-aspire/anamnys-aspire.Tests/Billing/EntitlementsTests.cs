using Anamnys.Server.Billing;
using Anamnys.Tests.Retention;
using FluentAssertions;

namespace Anamnys.Tests.Billing;

// design/specs/2026-12-13-plan-entitlements-design.md §4, §7. On a scratch database from the bootstrap script, which carries
// the seeded plans (version 1) and their keys.
[Collection(SharedAppHostCollection.Name)]
public class EntitlementsTests(SharedAppHostFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    internal static readonly DateTimeOffset EnabledAt = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
    internal static readonly DateTimeOffset Now = EnabledAt.AddDays(5);
    private static readonly BillingOptions On = new() { Enabled = true, EnabledAt = EnabledAt };

    private static readonly string[] ProfissionalKeys =
        [FeatureKeys.ExternalDocuments, FeatureKeys.Scales, FeatureKeys.Longitudinal, FeatureKeys.Sharing];

    [Fact]
    public async Task ResolveAsync_BillingDisabled_HasAllSixKeys_WhateverTheSubscription()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await AddProviderAsync(s, EnabledAt.AddDays(1));
        await SubscribeAsync(s, provider, "essencial", 1, "cancelled");
        await using var db = s.CreateDbContext();

        // Act
        var set = await Entitlements.ResolveAsync(db, new BillingOptions(), provider, Now, Ct);

        // Assert
        set.Keys.Should().BeEquivalentTo(FeatureKeys.All);
        set.Keys.Should().HaveCount(6);
        (set.Status, set.PlanCode, set.TrialEndsAt).Should().Be(("billing_disabled", null, null));
    }

    [Fact]
    public async Task ResolveAsync_TrialingEssencialEndingLater_HasTheCompletoKeys()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await AddProviderAsync(s, EnabledAt.AddDays(1));
        var endsAt = Now.AddDays(3);
        await SubscribeAsync(s, provider, "essencial", 1, "trialing", endsAt);
        await using var db = s.CreateDbContext();

        // Act
        var set = await Entitlements.ResolveAsync(db, On, provider, Now, Ct);

        // Assert
        set.Keys.Should().BeEquivalentTo(FeatureKeys.All);
        (set.Status, set.PlanCode, set.TrialEndsAt).Should().Be(("trialing", "essencial", endsAt));
    }

    [Fact]
    public async Task ResolveAsync_Trialing_UsesTheActiveCompletoVersion()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        await AddVersionAsync(s, "completo", 2, FeatureKeys.Tiss);
        var provider = await AddProviderAsync(s, EnabledAt.AddDays(1));
        await SubscribeAsync(s, provider, "profissional", 1, "trialing", Now.AddDays(3));
        await using var db = s.CreateDbContext();

        // Act
        var set = await Entitlements.ResolveAsync(db, On, provider, Now, Ct);

        // Assert
        set.Keys.Should().BeEquivalentTo([FeatureKeys.Tiss]);
        set.Status.Should().Be("trialing");
    }

    [Fact]
    public async Task ResolveAsync_TrialingThatEnded_HasNothing()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await AddProviderAsync(s, EnabledAt.AddDays(1));
        await SubscribeAsync(s, provider, "completo", 1, "trialing", Now.AddMinutes(-1));
        await using var db = s.CreateDbContext();

        // Act
        var set = await Entitlements.ResolveAsync(db, On, provider, Now, Ct);

        // Assert
        set.Keys.Should().BeEmpty();
        (set.Status, set.PlanCode, set.TrialEndsAt).Should().Be(("none", null, null));
    }

    [Theory]
    [InlineData("active")]
    [InlineData("past_due")]
    public async Task ResolveAsync_ActiveOrPastDue_HasTheKeysOfItsOwnPlan(string status)
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await AddProviderAsync(s, EnabledAt.AddDays(1));
        await SubscribeAsync(s, provider, "profissional", 1, status);
        await using var db = s.CreateDbContext();

        // Act
        var set = await Entitlements.ResolveAsync(db, On, provider, Now, Ct);

        // Assert
        set.Keys.Should().BeEquivalentTo(ProfissionalKeys);
        (set.Status, set.PlanCode, set.TrialEndsAt).Should().Be((status, "profissional", null));
    }

    [Fact]
    public async Task ResolveAsync_VersionOneAndVersionTwoOfEssencial_EachSubscriberKeepsItsVersionKeys()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        await AddVersionAsync(s, "essencial", 2, FeatureKeys.Scales);
        var onVersion1 = await AddProviderAsync(s, EnabledAt.AddDays(1));
        var onVersion2 = await AddProviderAsync(s, EnabledAt.AddDays(1));
        await SubscribeAsync(s, onVersion1, "essencial", 1, "active");
        await SubscribeAsync(s, onVersion2, "essencial", 2, "active");
        await using var db = s.CreateDbContext();

        // Act
        var first = await Entitlements.ResolveAsync(db, On, onVersion1, Now, Ct);
        var second = await Entitlements.ResolveAsync(db, On, onVersion2, Now, Ct);

        // Assert
        first.Keys.Should().BeEmpty();
        second.Keys.Should().BeEquivalentTo([FeatureKeys.Scales]);
        (first.Status, first.PlanCode, second.Status, second.PlanCode).Should().Be(("active", "essencial", "active", "essencial"));
    }

    // The provider existed before EnabledAt and now is inside the 14 days: a subscription row (rules 2-3) wins over rule 4.
    [Theory]
    [InlineData("paused")]
    [InlineData("cancelled")]
    [InlineData("suspended")]
    public async Task ResolveAsync_PausedCancelledOrSuspended_HasNothing_EvenInsideTheLaunchTrial(string status)
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await AddProviderAsync(s, EnabledAt.AddDays(-30));
        await SubscribeAsync(s, provider, "completo", 1, status);
        await using var db = s.CreateDbContext();

        // Act
        var set = await Entitlements.ResolveAsync(db, On, provider, Now, Ct);

        // Assert
        set.Keys.Should().BeEmpty();
        (set.Status, set.PlanCode, set.TrialEndsAt).Should().Be(("none", null, null));
    }

    [Fact]
    public async Task ResolveAsync_NoSubscription_CreatedBeforeEnabledAt_InsideFourteenDays_IsTrialingWithoutWritingARow()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await AddProviderAsync(s, EnabledAt.AddDays(-30));
        await using var db = s.CreateDbContext();

        // Act
        var set = await Entitlements.ResolveAsync(db, On, provider, EnabledAt.AddDays(14).AddMinutes(-1), Ct);

        // Assert
        set.Keys.Should().BeEquivalentTo(FeatureKeys.All);
        (set.Status, set.PlanCode, set.TrialEndsAt).Should().Be(("trialing", null, EnabledAt.AddDays(14)));
        (await s.CountAsync("""SELECT count(*) FROM "Subscriptions" """, Ct)).Should().Be(0);
    }

    [Fact]
    public async Task ResolveAsync_NoSubscription_CreatedBeforeEnabledAt_AfterFourteenDays_HasNothing()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await AddProviderAsync(s, EnabledAt.AddDays(-30));
        await using var db = s.CreateDbContext();

        // Act
        var set = await Entitlements.ResolveAsync(db, On, provider, EnabledAt.AddDays(14), Ct);

        // Assert
        set.Keys.Should().BeEmpty();
        (set.Status, set.PlanCode, set.TrialEndsAt).Should().Be(("none", null, null));
    }

    [Fact]
    public async Task ResolveAsync_NoSubscription_CreatedAfterEnabledAt_HasNothing()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var provider = await AddProviderAsync(s, EnabledAt.AddHours(1));
        await using var db = s.CreateDbContext();

        // Act
        var set = await Entitlements.ResolveAsync(db, On, provider, Now, Ct);

        // Assert
        set.Keys.Should().BeEmpty();
        set.Status.Should().Be("none");
    }

    private static async Task<Guid> AddProviderAsync(RetentionScratch s, DateTimeOffset createdAt)
    {
        var provider = await s.AddProviderAsync(Ct);
        await s.ExecuteAsync("""UPDATE "Providers" SET "CreatedAt" = @at WHERE "Id" = @p""", Ct, ("at", createdAt), ("p", provider));
        return provider;
    }

    private static Task SubscribeAsync(
        RetentionScratch s, Guid provider, string code, int version, string status, DateTimeOffset? trialEndsAt = null) =>
        s.ExecuteAsync(
            """
            INSERT INTO "Subscriptions" ("ProviderId","PlanId","Status","TrialEndsAt")
            SELECT @p, "Id", @st, @ends::timestamptz FROM "Plans" WHERE "Code" = @code AND "Version" = @v
            """, Ct, ("p", provider), ("st", status), ("ends", (object?)trialEndsAt ?? DBNull.Value), ("code", code), ("v", version));

    // A new version of a plan with the given keys; the previous version becomes inactive (spec §3).
    private static async Task AddVersionAsync(RetentionScratch s, string code, int version, params string[] keys)
    {
        await s.ExecuteAsync("""UPDATE "Plans" SET "Active" = false WHERE "Code" = @code""", Ct, ("code", code));
        await s.ExecuteAsync(
            """INSERT INTO "Plans" ("Code","Name","Version") VALUES (@code, @code, @v)""", Ct, ("code", code), ("v", version));
        foreach (var key in keys)
        {
            await s.ExecuteAsync(
                """INSERT INTO "PlanFeatures" ("PlanId","FeatureKey") SELECT "Id", @k FROM "Plans" WHERE "Code" = @code AND "Version" = @v""",
                Ct, ("k", key), ("code", code), ("v", version));
        }
    }
}
