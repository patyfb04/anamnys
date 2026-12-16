namespace Anamnys.Server.Data.Entities;

// One feature key a plan version unlocks (Billing/FeatureKeys; PlanFeatures_FeatureKey_ck lists the six keys).
public class PlanFeature
{
    public Guid PlanId { get; set; }
    public string FeatureKey { get; set; } = "";
}
