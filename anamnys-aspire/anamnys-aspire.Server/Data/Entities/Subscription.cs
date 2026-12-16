namespace Anamnys.Server.Data.Entities;

// The provider's subscription (one per provider, Subscriptions_ProviderId_key), pointing at one plan version. Its state
// changes arrive with the payment webhooks (F-53); F-50 only reads it (Billing/Entitlements).
public class Subscription
{
    public Guid Id { get; set; }
    public Guid ProviderId { get; set; }
    public Guid PlanId { get; set; }
    public string Status { get; set; } = SubscriptionStatus.Trialing;
    public DateTimeOffset? PeriodStart { get; set; }
    public DateTimeOffset? PeriodEnd { get; set; }
    public DateTimeOffset? TrialEndsAt { get; set; }
    public string? PaddleCustomerId { get; set; }
    public string? PaddleSubscriptionId { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public DateTimeOffset? SuspendedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

// Subscriptions_Status_ck.
public static class SubscriptionStatus
{
    public const string Trialing = "trialing";
    public const string Active = "active";
    public const string PastDue = "past_due";
    public const string Paused = "paused";
    public const string Cancelled = "cancelled";
    public const string Suspended = "suspended";
}
