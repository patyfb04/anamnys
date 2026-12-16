using Anamnys.Server.Data;
using Anamnys.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Server.Billing;

// What a provider may use now (design/specs/2026-12-13-plan-entitlements-design.md §4). Status: billing_disabled, trialing,
// active, past_due or none. PlanCode is the subscription's plan (the chosen one, also while trialing); null without one.
public sealed record EntitlementSet(IReadOnlySet<string> Keys, string Status, string? PlanCode, DateTimeOffset? TrialEndsAt);

// The one place that turns a subscription into feature keys; nothing else compares plan codes. Rules in order:
// 1. billing off: every key. 2. trialing with TrialEndsAt ahead: the active completo version's keys, whatever plan was chosen.
// 3. active or past_due: the keys of the subscription's own plan version. 4. no subscription, provider created before
// Billing:EnabledAt and now before EnabledAt + 14 days: trial as in 2 (no row written). 5. anything else: no keys.
public static class Entitlements
{
    public static readonly TimeSpan TrialLength = TimeSpan.FromDays(14);

    private const string TrialPlanCode = "completo";

    private static readonly IReadOnlySet<string> NoKeys = new HashSet<string>();

    public static async Task<EntitlementSet> ResolveAsync(
        AnamnysDbContext db, BillingOptions options, Guid providerId, DateTimeOffset now, CancellationToken ct)
    {
        if (!options.Enabled)
        {
            return new EntitlementSet(FeatureKeys.All, "billing_disabled", null, null);
        }

        var subscription = await db.Subscriptions.AsNoTracking()
            .Where(s => s.ProviderId == providerId)
            .Join(db.Plans, s => s.PlanId, p => p.Id, (s, p) => new { s.Status, s.PlanId, s.TrialEndsAt, p.Code })
            .SingleOrDefaultAsync(ct);

        if (subscription is { Status: SubscriptionStatus.Trialing, TrialEndsAt: { } endsAt } && endsAt > now)
        {
            return new EntitlementSet(await TrialKeysAsync(db, ct), subscription.Status, subscription.Code, endsAt);
        }
        if (subscription is { Status: SubscriptionStatus.Active or SubscriptionStatus.PastDue })
        {
            return new EntitlementSet(await KeysAsync(db, subscription.PlanId, ct), subscription.Status, subscription.Code, null);
        }
        if (subscription is null && options.EnabledAt is { } enabledAt && now < enabledAt + TrialLength)
        {
            var createdAt = await db.Providers.AsNoTracking()
                .Where(p => p.Id == providerId).Select(p => (DateTimeOffset?)p.CreatedAt).SingleOrDefaultAsync(ct);
            if (createdAt < enabledAt)
            {
                return new EntitlementSet(await TrialKeysAsync(db, ct), SubscriptionStatus.Trialing, null, enabledAt + TrialLength);
            }
        }
        return new EntitlementSet(NoKeys, "none", null, null);
    }

    private static async Task<IReadOnlySet<string>> TrialKeysAsync(AnamnysDbContext db, CancellationToken ct)
    {
        var planId = await db.Plans.AsNoTracking()
            .Where(p => p.Code == TrialPlanCode && p.Active)
            .OrderByDescending(p => p.Version).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct);
        return planId is { } id ? await KeysAsync(db, id, ct) : NoKeys;
    }

    private static async Task<IReadOnlySet<string>> KeysAsync(AnamnysDbContext db, Guid planId, CancellationToken ct) =>
        (await db.PlanFeatures.AsNoTracking().Where(f => f.PlanId == planId).Select(f => f.FeatureKey).ToListAsync(ct)).ToHashSet();
}
