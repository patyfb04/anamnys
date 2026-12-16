using Anamnys.Server.Billing;
using Anamnys.Tests.Retention;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Tests.Billing;

// design/specs/2026-12-13-plan-entitlements-design.md §3-4, §7: one trial per council registration, whatever the e-mail.
[Collection(SharedAppHostCollection.Name)]
public class TrialClaimsTests(SharedAppHostFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly DateTimeOffset Now = EntitlementsTests.Now;

    [Fact]
    public async Task ClaimAsync_FirstClaimOfTheRegistration_IsClaimed_AndStoresIt()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var providerId = await s.AddProviderAsync(Ct, withCrp: true);
        await using var db = s.CreateDbContext();
        var provider = await db.Providers.SingleAsync(p => p.Id == providerId, Ct);

        // Act
        var outcome = await TrialClaims.ClaimAsync(db, provider, Now, Ct);

        // Assert
        outcome.Should().Be(TrialClaimOutcome.Claimed);
        var claim = await db.TrialClaims.AsNoTracking().SingleAsync(Ct);
        (claim.CouncilType, claim.CouncilNumber, claim.CouncilState, claim.ProviderId, claim.ClaimedAt)
            .Should().Be(("CRP", "123456", "06", providerId, Now));
    }

    [Fact]
    public async Task ClaimAsync_SameRegistrationAgain_IsAlreadyUsed()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var first = await s.AddProviderAsync(Ct, withCrp: true);
        var second = await s.AddProviderAsync(Ct, withCrp: true);
        await using var db = s.CreateDbContext();
        await TrialClaims.ClaimAsync(db, await db.Providers.SingleAsync(p => p.Id == first, Ct), Now, Ct);

        // Act
        var outcome = await TrialClaims.ClaimAsync(db, await db.Providers.SingleAsync(p => p.Id == second, Ct), Now, Ct);

        // Assert
        outcome.Should().Be(TrialClaimOutcome.AlreadyUsed);
        (await s.CountAsync("""SELECT count(*) FROM "TrialClaims" """, Ct)).Should().Be(1);
    }

    [Fact]
    public async Task ClaimAsync_NumberWithSpacesAndLowerCase_CollidesWithTheTrimmedUpperCaseForm()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var first = await s.AddProviderAsync(Ct, withCrp: true, councilType: "CREFITO");
        var second = await s.AddProviderAsync(Ct, withCrp: true, councilType: "CREFITO");
        await s.ExecuteAsync("""UPDATE "Providers" SET "CouncilNumber" = '123456-F' WHERE "Id" = @p""", Ct, ("p", first));
        await s.ExecuteAsync("""UPDATE "Providers" SET "CouncilNumber" = ' 123456-f ' WHERE "Id" = @p""", Ct, ("p", second));
        await using var db = s.CreateDbContext();
        await TrialClaims.ClaimAsync(db, await db.Providers.SingleAsync(p => p.Id == first, Ct), Now, Ct);

        // Act
        var outcome = await TrialClaims.ClaimAsync(db, await db.Providers.SingleAsync(p => p.Id == second, Ct), Now, Ct);

        // Assert
        outcome.Should().Be(TrialClaimOutcome.AlreadyUsed);
        (await db.TrialClaims.AsNoTracking().SingleAsync(Ct)).CouncilNumber.Should().Be("123456-F");
    }

    [Fact]
    public async Task ClaimAsync_ProviderWithoutACompleteCouncil_IsNoCouncil()
    {
        // Arrange
        await using var s = await RetentionScratch.CreateAsync(fixture, Ct);
        var providerId = await s.AddProviderAsync(Ct);
        await using var db = s.CreateDbContext();
        var provider = await db.Providers.SingleAsync(p => p.Id == providerId, Ct);

        // Act
        var outcome = await TrialClaims.ClaimAsync(db, provider, Now, Ct);

        // Assert
        outcome.Should().Be(TrialClaimOutcome.NoCouncil);
        (await s.CountAsync("""SELECT count(*) FROM "TrialClaims" """, Ct)).Should().Be(0);
    }
}
