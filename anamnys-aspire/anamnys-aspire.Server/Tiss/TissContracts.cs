namespace Anamnys.Server.Tiss;

// Request and response shapes of the TISS provider API (design/specs/2026-11-28-tiss-guides-design.md §3), documented in
// anamnys-aspire.Server.http. Dates are "yyyy-MM-dd"; money is a JSON number with at most two decimals.
public sealed record InsurerRequest(string? Name, string? AnsRegistry, string? ProviderCode, string? PortalUrl);

public sealed record InsurerView(
    Guid Id, string Name, string? AnsRegistry, string? ProviderCode, string? PortalUrl, DateTimeOffset? ArchivedAt);

public sealed record PriceItem(string? ProcedureCode, decimal? UnitValue, DateOnly? ValidFrom);

public sealed record PricesRequest(IReadOnlyList<PriceItem?>? Prices);

public sealed record PriceView(string ProcedureCode, string Description, decimal UnitValue, DateOnly ValidFrom);

public sealed record ProcedureView(string Code, string Description, string Profession, int? MinDurationMinutes, string CheckedAgainst);

public sealed record PlanRequest(Guid? InsurerId, string? CardNumber, string? PlanName, DateOnly? ValidUntil, bool IsPrimary);

public sealed record PlanView(
    Guid Id, Guid InsurerId, string InsurerName, bool InsurerArchived, string CardNumber, string? PlanName, DateOnly? ValidUntil,
    bool IsPrimary, DateTimeOffset CreatedAt, int GuideCount);

public sealed record GuideUpdateRequest(
    Guid? PatientPlanId, string? ProcedureCode, DateOnly? ServiceDate, int? DurationMinutes, int? Quantity, decimal? UnitValue,
    string? Cid10, string? AuthorizationNumber, DateOnly? AuthorizationDate = null);

public sealed record GuideListItem(
    Guid Id, string? GuideNumber, string Status, Guid NoteId, Guid PatientId, string PatientName, Guid InsurerId, string InsurerName,
    string? ProcedureCode, string? ProcedureDescription, DateOnly ServiceDate, int? DurationMinutes, int Quantity, decimal? UnitValue,
    decimal? TotalValue, Guid? BatchId, DateTimeOffset? ReadyAt, DateTimeOffset CreatedAt);

public sealed record GuidePlanView(Guid Id, string CardNumber, string? PlanName, DateOnly? ValidUntil);

public sealed record GuideDetail(
    Guid Id, string? GuideNumber, string Status, Guid NoteId, Guid? SessionId, Guid PatientId, string PatientName, Guid PatientPlanId,
    GuidePlanView Plan, Guid InsurerId, string InsurerName, string? ProcedureCode, string? ProcedureDescription, DateOnly ServiceDate,
    int? DurationMinutes, int Quantity, decimal? UnitValue, decimal? TotalValue, string? Cid10, string? AuthorizationNumber,
    DateOnly? AuthorizationDate, Guid? BatchId, DateTimeOffset? ReadyAt, DateTimeOffset? SubmittedAt, DateTimeOffset CreatedAt, decimal? SuggestedUnitValue,
    IReadOnlyList<string> MissingFields);

public sealed record BatchRequest(Guid? InsurerId, DateOnly? From, DateOnly? To);

public sealed record BatchCreated(Guid Id, int BatchNumber, int GuideCount);

public sealed record BatchView(
    Guid Id, int BatchNumber, Guid InsurerId, string InsurerName, DateOnly PeriodFrom, DateOnly PeriodTo, string TissVersion, string Hash,
    int GuideCount, DateTimeOffset CreatedAt, DateTimeOffset? SentAt, DateTimeOffset? FilesRemovedAt);

public sealed record BatchLink(Uri Url);
