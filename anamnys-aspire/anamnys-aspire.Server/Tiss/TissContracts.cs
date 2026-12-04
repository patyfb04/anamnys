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
    string? Cid10, string? AuthorizationNumber, DateOnly? AuthorizationDate = null, OptionalGuid AuthorizationId = default);

// A nullable id that tells "absent from the JSON" (IsSet false: keep what is stored) from an explicit null (clear it).
[System.Text.Json.Serialization.JsonConverter(typeof(OptionalGuidConverter))]
public readonly record struct OptionalGuid(bool IsSet, Guid? Value)
{
    public static implicit operator OptionalGuid(Guid? value) => new(true, value);
}

public sealed class OptionalGuidConverter : System.Text.Json.Serialization.JsonConverter<OptionalGuid>
{
    public override bool HandleNull => true;

    public override OptionalGuid Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) =>
        reader.TokenType == System.Text.Json.JsonTokenType.Null ? new(true, null) : new(true, reader.GetGuid());

    public override void Write(System.Text.Json.Utf8JsonWriter writer, OptionalGuid value, System.Text.Json.JsonSerializerOptions options)
    {
        if (value.Value is { } id)
        {
            writer.WriteStringValue(id);
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}

public sealed record GuideListItem(
    Guid Id, string? GuideNumber, string Status, Guid NoteId, Guid PatientId, string PatientName, Guid InsurerId, string InsurerName,
    string? ProcedureCode, string? ProcedureDescription, DateOnly ServiceDate, int? DurationMinutes, int Quantity, decimal? UnitValue,
    decimal? TotalValue, Guid? BatchId, DateTimeOffset? ReadyAt, DateTimeOffset CreatedAt, IReadOnlyList<GuideWarning> Warnings, int PendingWarnings,
    DateOnly? ReturnedAt, IReadOnlyList<DenialView> Denials, decimal? PaidAmount);

// A pre-submission check that failed (design/specs/2026-12-02-pre-submission-checks-design.md §3), computed from the guide and the
// insurer's rule, never stored. Params by rule key: min_duration {required, actual}, max_month and max_year {limit, count},
// cid_prefix {expected, actual}, document_required {label}; authorization_required and cid_required carry none. Dismissed: the
// provider acknowledged it for the guide's current checked inputs.
public sealed record GuideWarning(string RuleKey, IReadOnlyDictionary<string, object?> Params, bool Dismissed = false);

// POST tiss-guides/{id}/ready body (optional): acknowledgeWarnings dismisses the pending warnings and goes on.
public sealed record ReadyRequest(bool AcknowledgeWarnings = false);

// Insurer rules (design/specs/2026-12-02-pre-submission-checks-design.md §3): GET/PUT insurers/{id}/rules.
public sealed record RuleItem(
    string? ProcedureCode, int? MinDurationMinutes, int? MaxSessionsPerMonth, int? MaxSessionsPerYear, bool RequiresAuthorization,
    bool RequiresCid, IReadOnlyList<string>? CidPrefixes, string? RequiredDocument);

public sealed record RulesRequest(IReadOnlyList<RuleItem?>? Rules);

public sealed record RuleView(
    string ProcedureCode, string ProcedureDescription, int? MinDurationMinutes, int? MaxSessionsPerMonth, int? MaxSessionsPerYear,
    bool RequiresAuthorization, bool RequiresCid, IReadOnlyList<string>? CidPrefixes, string? RequiredDocument, DateTimeOffset UpdatedAt);

public sealed record GuidePlanView(Guid Id, string CardNumber, string? PlanName, DateOnly? ValidUntil);

public sealed record GuideDetail(
    Guid Id, string? GuideNumber, string Status, Guid NoteId, Guid? SessionId, Guid PatientId, string PatientName, Guid PatientPlanId,
    GuidePlanView Plan, Guid InsurerId, string InsurerName, string? ProcedureCode, string? ProcedureDescription, DateOnly ServiceDate,
    int? DurationMinutes, int Quantity, decimal? UnitValue, decimal? TotalValue, string? Cid10, string? AuthorizationNumber,
    DateOnly? AuthorizationDate, Guid? AuthorizationId, int? AuthorizationBalance, Guid? BatchId, DateTimeOffset? ReadyAt, DateTimeOffset? SubmittedAt,
    DateTimeOffset CreatedAt, decimal? SuggestedUnitValue,
    IReadOnlyList<string> MissingFields, IReadOnlyList<GuideWarning> Warnings, int PendingWarnings,
    DateOnly? ReturnedAt, IReadOnlyList<DenialView> Denials, decimal? PaidAmount);

public sealed record BatchRequest(Guid? InsurerId, DateOnly? From, DateOnly? To);

public sealed record BatchCreated(Guid Id, int BatchNumber, int GuideCount, int GuidesWithDismissedWarnings);

public sealed record BatchView(
    Guid Id, int BatchNumber, Guid InsurerId, string InsurerName, DateOnly PeriodFrom, DateOnly PeriodTo, string TissVersion, string Hash,
    int GuideCount, DateTimeOffset CreatedAt, DateTimeOffset? SentAt, DateTimeOffset? FilesRemovedAt, int GuidesWithDismissedWarnings = 0);

public sealed record BatchLink(Uri Url);

// Insurer authorizations (design/specs/2026-12-02-insurer-authorizations-design.md §3). Performed = the guides linked to it (any
// status); balance = sessionsAuthorized - performed; status = ativa | alerta | encerrada (AuthorizationRules).
public sealed record AuthorizationRequest(
    Guid? PatientPlanId, string? ProcedureCode, string? Number, DateOnly? AuthorizationDate, int? SessionsAuthorized, DateOnly? ValidFrom,
    DateOnly? ValidUntil, string? Note);

public sealed record AuthorizationView(
    Guid Id, Guid PatientPlanId, string InsurerName, string ProcedureCode, string Number, DateOnly AuthorizationDate, int SessionsAuthorized,
    int Performed, int Balance, DateOnly ValidFrom, DateOnly ValidUntil, string Status, string? Note, Guid PatientId, string PatientName,
    string? PlanName, Guid InsurerId, string ProcedureDescription);

public sealed record ForecastWarning(string Code, Guid AuthorizationId, Guid? AppointmentId, DateOnly? ValidUntil, int? Balance);

public sealed record ForecastView(IReadOnlyList<ForecastWarning> Warnings);

// Denial history (design/specs/2026-12-03-denial-history-design.md §3). A return: the statement date, the outcome ("paid" or "denied") and
// the denied lines (reason code of the TUSS Table 38, amount, optional note up to 200 characters). paidAmount = the guide value minus the
// denied sum, set once the return is registered.
public sealed record DenialLine(string? ReasonCode, decimal? Amount, string? Note);

public sealed record ReturnRequest(DateOnly? ReturnedAt, string? Outcome, IReadOnlyList<DenialLine?>? Denials);

public sealed record AppealRequest(string? Status, DateOnly? SentAt, decimal? RecoveredAmount);

public sealed record DenialView(
    Guid Id, string ReasonCode, string ReasonDescription, decimal Amount, string? Note, string AppealStatus, DateOnly? AppealSentAt,
    decimal? RecoveredAmount, DateTimeOffset? ResolvedAt, DateTimeOffset ReceivedAt);

public sealed record DenialReasonView(string Code, string Description);

public sealed record ReasonReportRow(string Code, string Description, int Count, decimal AmountDenied, decimal AmountRecovered, decimal RecoveryRate);

public sealed record InsurerReportRow(Guid InsurerId, string Name, decimal SentAmount, decimal DeniedAmount, decimal DeniedPercent);

public sealed record PendingAppealRow(
    Guid DenialId, Guid GuideId, string? GuideNumber, Guid PatientId, string PatientName, Guid InsurerId, string InsurerName, DateOnly ServiceDate,
    DateOnly ReturnedAt, string ReasonCode, string ReasonDescription, decimal Amount, string AppealStatus, DateOnly? AppealSentAt);

public sealed record DenialReport(
    IReadOnlyList<ReasonReportRow> TopReasons, IReadOnlyList<InsurerReportRow> ByInsurer, IReadOnlyList<PendingAppealRow> PendingAppeals);
