namespace Anamnys.Server.AccessLogs;

// design/specs/2026-12-06-phi-read-logging-design.md §4. Every GET of the /api/phi group (and every POST that returns patient
// content) declares either the kind of patient item it reads, which ReadLogFilter records after a 2xx, or why it is not
// logged. ReadLogCoverageTests fails the build of the test run when a route declares neither.
public sealed record LogsReadMetadata(string Resource);

public sealed record NoReadLogMetadata(string Reason);

public static class ReadLogKinds
{
    // The AccessLogs.Resource check holds the same list (design/migrations/2026-12-06-phi-read-logging.sql; safety_plan added by
    // 2026-12-12-safety-plan.sql).
    public static readonly IReadOnlySet<string> Resources = new HashSet<string>(StringComparer.Ordinal)
    {
        "record", "note", "transcript", "marks", "document", "external_document", "facts", "intake", "scales", "analysis",
        "quotes", "speech_markers", "timeline", "attendance", "plans", "authorizations", "guide", "consent", "dossier", "excerpt",
        "integrity", "share", "export", "safety_plan",
    };

    // list: many patients at once; settings: the provider's own settings; catalog: reference data; own_profile: the signed-in
    // user's own data (the provider profile, the patient portal); access_log: the access log screens themselves.
    public static readonly IReadOnlySet<string> Reasons = new HashSet<string>(StringComparer.Ordinal)
    {
        "list", "settings", "catalog", "own_profile", "access_log",
    };
}

public static class ReadLogEndpointExtensions
{
    // The patient comes from the route value "patientId" or, when the route is keyed by another id, from http.ReadOf(...)
    // in the handler.
    public static TBuilder LogsRead<TBuilder>(this TBuilder builder, string resource) where TBuilder : IEndpointConventionBuilder
    {
        if (!ReadLogKinds.Resources.Contains(resource))
        {
            throw new ArgumentOutOfRangeException(nameof(resource), resource, "Unknown read-log resource kind.");
        }
        return builder.WithMetadata(new LogsReadMetadata(resource));
    }

    public static TBuilder NoReadLog<TBuilder>(this TBuilder builder, string reason) where TBuilder : IEndpointConventionBuilder
    {
        if (!ReadLogKinds.Reasons.Contains(reason))
        {
            throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown no-read-log reason.");
        }
        return builder.WithMetadata(new NoReadLogMetadata(reason));
    }
}
