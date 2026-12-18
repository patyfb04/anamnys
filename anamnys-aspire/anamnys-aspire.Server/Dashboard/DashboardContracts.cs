namespace Anamnys.Server.Dashboard;

// design/specs/2026-12-16-provider-dashboard-design.md §1, revised in §5 (2026-12-17).
public sealed record DashboardView(
    DashboardCounts Counts, IReadOnlyList<DashboardAppointment> Today, DashboardPending Pending, IReadOnlyList<DashboardActivity> RecentActivity);

// NotesToReview: Draft or ReadyForReview; NotesProcessing: Processing (both with structure not failed). PendingTotal: the sum of
// the totals of every pending list (a null list counts 0).
public sealed record DashboardCounts(int NotesToReview, int NotesProcessing, int PendingTotal, long ReceivableCents);

public sealed record DashboardAppointment(
    Guid AppointmentId, Guid PatientId, string PatientName, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Status, string Modality,
    bool OwnRoom);

public sealed record DashboardList<T>(int Total, IReadOnlyList<T> Items);

public sealed record DashboardPending(
    DashboardList<DashboardFailedNote> FailedNotes, DashboardList<DashboardSafetyPlan> SafetyPlans,
    DashboardList<DashboardAuthorization>? Authorizations, DashboardList<DashboardDenial>? Denials, DashboardList<DashboardReceipt> Receipts);

public sealed record DashboardFailedNote(Guid NoteId, Guid PatientId, string PatientName, DateTimeOffset CreatedAt);

public sealed record DashboardSafetyPlan(Guid PatientId, string PatientName, DateOnly ReviewOn);

public sealed record DashboardAuthorization(Guid AuthorizationId, Guid PatientId, string PatientName, string Status, int Balance, DateOnly ValidUntil);

public sealed record DashboardDenial(Guid GuideId, Guid PatientId, string PatientName, DateOnly ServiceDate, decimal Amount);

// F-69: a paid particular session still without its Receita Saúde receipt, the oldest payments first.
public sealed record DashboardReceipt(Guid AppointmentId, Guid PatientId, string PatientName, DateOnly PaidOn, int? PriceCents);

// One recent event (§5). TargetId: the note, intake, consent or appointment the event is about. SessionDate: the session's
// practice-zone date, only for payment_registered.
public sealed record DashboardActivity(string Kind, DateTimeOffset At, Guid PatientId, string PatientName, Guid TargetId, DateOnly? SessionDate);

public static class DashboardActivityKinds
{
    public const string NoteReady = "note_ready";
    public const string NoteSigned = "note_signed";
    public const string IntakeReceived = "intake_received";
    public const string ConsentSigned = "consent_signed";
    public const string PaymentRegistered = "payment_registered";
}
