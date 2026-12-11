using Anamnys.Server.Data;
using Anamnys.Server.Data.Entities;

namespace Anamnys.Server.Appointments;

// The appointment history (design/specs/2026-12-06-phi-read-logging-design.md §3, §5). Add only stages the row: the
// caller's existing SaveChanges commits or rolls it back with the change. ToStartsAt is the start after the change (null
// when the occurrence was removed); FromStartsAt is set only when the start moved. FromStatus is null on creation, ToStatus
// null on removal. Ids, times and statuses only: never a reason or any other free text.
public static class AppointmentHistoryLog
{
    public const string Provider = "provider";
    public const string Patient = "patient";
    public const string System = "system";

    public const string Created = "created";
    public const string Rescheduled = "rescheduled";
    public const string Cancelled = "cancelled";
    public const string Attended = "attended";
    public const string NoShow = "no_show";
    public const string Confirmed = "confirmed";
    public const string SeriesCreated = "series_created";
    public const string SeriesSplit = "series_split";
    public const string SeriesEnded = "series_ended";
    public const string BlockCancelled = "block_cancelled";
    // A status change no other action names, e.g. back to scheduled.
    public const string StatusChanged = "status_changed";

    public static void Add(
        AnamnysDbContext db, Appointment appointment, string actorType, string action,
        DateTimeOffset? fromStartsAt, DateTimeOffset? toStartsAt, string? fromStatus, string? toStatus, DateTimeOffset at) =>
        db.AppointmentHistory.Add(new AppointmentHistoryEntry
        {
            Id = Guid.NewGuid(),
            ProviderId = appointment.ProviderId,
            PatientId = appointment.PatientId,
            AppointmentId = appointment.Id,
            SeriesId = appointment.SeriesId,
            ActorType = actorType,
            Action = action,
            FromStartsAt = fromStartsAt?.ToUniversalTime(),
            ToStartsAt = toStartsAt?.ToUniversalTime(),
            FromStatus = fromStatus,
            ToStatus = toStatus,
            At = at.ToUniversalTime(),
        });

    // A status change at the appointment's current start (call after the status was set).
    public static void AddStatus(
        AnamnysDbContext db, Appointment appointment, string actorType, string action, string fromStatus, DateTimeOffset at) =>
        Add(db, appointment, actorType, action, null, appointment.StartsAt, fromStatus, appointment.Status, at);

    // A row about a whole series (created, split, ended), with no appointment.
    public static void Add(
        AnamnysDbContext db, AppointmentSeries series, string actorType, string action,
        DateTimeOffset? fromStartsAt, DateTimeOffset? toStartsAt, DateTimeOffset at) =>
        db.AppointmentHistory.Add(new AppointmentHistoryEntry
        {
            Id = Guid.NewGuid(),
            ProviderId = series.ProviderId,
            PatientId = series.PatientId,
            AppointmentId = null,
            SeriesId = series.Id,
            ActorType = actorType,
            Action = action,
            FromStartsAt = fromStartsAt?.ToUniversalTime(),
            ToStartsAt = toStartsAt?.ToUniversalTime(),
            At = at.ToUniversalTime(),
        });
}
