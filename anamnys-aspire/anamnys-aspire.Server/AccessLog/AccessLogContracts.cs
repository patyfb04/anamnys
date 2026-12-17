namespace Anamnys.Server.AccessLogs;

// design/specs/2026-12-06-phi-read-logging-design.md §6. One line of the patient's "Acessos" tab: a read window
// (kind "read": resource, resourceId, count) or an appointment change (kind "appointment": action, from/to, appointmentId).
// Fields that do not apply to the kind are null. For an appointment change firstAt = lastAt = when it happened.
public sealed record AccessLogItem(
    string Kind,
    string? Resource,
    Guid? ResourceId,
    string ActorType,
    int? Count,
    DateTimeOffset FirstAt,
    DateTimeOffset LastAt,
    string? Action,
    DateTimeOffset? FromStartsAt,
    DateTimeOffset? ToStartsAt,
    string? FromStatus,
    string? ToStatus,
    Guid? AppointmentId);

public sealed record AccessLogPage(IReadOnlyList<AccessLogItem> Items, int Page, bool HasMore);

// One change in the appointment panel's "Histórico", oldest first.
public sealed record AppointmentHistoryItem(
    string ActorType,
    string Action,
    DateTimeOffset? FromStartsAt,
    DateTimeOffset? ToStartsAt,
    string? FromStatus,
    string? ToStatus,
    DateTimeOffset At,
    // F-72: the price (cents) and payment status before and after, and the short detail of a price_changed, payment_changed or
    // billing_type_changed row; null on every other row.
    int? FromPriceCents = null,
    int? ToPriceCents = null,
    string? FromPayment = null,
    string? ToPayment = null,
    string? Detail = null);

public sealed record AppointmentHistoryList(IReadOnlyList<AppointmentHistoryItem> Items);
