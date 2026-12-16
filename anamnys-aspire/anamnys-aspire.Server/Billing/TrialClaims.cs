using Anamnys.Server.Data;
using Anamnys.Server.Data.Entities;
using Anamnys.Server.Profile;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Server.Billing;

public enum TrialClaimOutcome
{
    Claimed,
    AlreadyUsed,
    NoCouncil,
}

// One free trial per council registration (design/specs/2026-12-13-plan-entitlements-design.md §3-4), whatever the e-mail.
// Checkout (F-52) calls it; the number and state are stored trimmed and upper-cased, and a registration already in
// TrialClaims (TrialClaims_Council_key) is AlreadyUsed.
public static class TrialClaims
{
    public static async Task<TrialClaimOutcome> ClaimAsync(AnamnysDbContext db, Provider provider, DateTimeOffset now, CancellationToken ct)
    {
        if (!ProfessionalCouncil.IsComplete(provider))
        {
            return TrialClaimOutcome.NoCouncil;
        }

        var number = Normalize(provider.CouncilNumber!);
        var state = Normalize(provider.CouncilState!);
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "TrialClaims" ("Id","CouncilType","CouncilNumber","CouncilState","ProviderId","ClaimedAt")
            VALUES ({Guid.NewGuid()}, {provider.CouncilType}, {number}, {state}, {provider.Id}, {now})
            ON CONFLICT ("CouncilType","CouncilNumber","CouncilState") DO NOTHING
            """, ct);
        return inserted == 1 ? TrialClaimOutcome.Claimed : TrialClaimOutcome.AlreadyUsed;
    }

    private static string Normalize(string value) => value.Trim().ToUpperInvariant();
}
