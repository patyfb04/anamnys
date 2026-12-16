using System.Collections.Frozen;

namespace Anamnys.Server.Billing;

// The feature keys (design/specs/2026-12-13-plan-entitlements-design.md §2), only where plans differ: what every plan has
// needs no key and is never blocked. PlanFeatures_FeatureKey_ck lists the same six. Referenced by name everywhere; nothing
// compares plan codes outside Entitlements.
public static class FeatureKeys
{
    public const string ExternalDocuments = "external_documents";
    public const string Scales = "scales";
    public const string Longitudinal = "longitudinal";
    public const string Sharing = "sharing";
    public const string OwnRoom = "own_room";
    public const string Tiss = "tiss";

    public static readonly FrozenSet<string> All =
        new[] { ExternalDocuments, Scales, Longitudinal, Sharing, OwnRoom, Tiss }.ToFrozenSet(StringComparer.Ordinal);
}
