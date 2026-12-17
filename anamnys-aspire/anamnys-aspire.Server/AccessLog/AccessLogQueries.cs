using Anamnys.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Server.AccessLogs;

// design/specs/2026-12-06-phi-read-logging-design.md §6. Provider-scoped reads of the access log: the patient's read windows
// and appointment changes merged newest first (by lastAt for reads, at for changes), 50 per page; and one appointment's
// history, oldest first. Ids, kinds, counts and times only: the actor's id is never returned, only its type.
public static class AccessLogQueries
{
    public const int PageSize = 50;
    public const int DefaultPeriodDays = 90;
    // A larger page would overflow the offset; 10 000 pages of 50 is far beyond any real period.
    public const int MaxPage = 10_000;

    private static readonly TimeZoneInfo PracticeTimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    // The instants [start of from, start of the day after to) on the practice calendar.
    public static (DateTimeOffset From, DateTimeOffset To) Period(DateOnly from, DateOnly to) =>
        (StartOfDay(from), StartOfDay(to.AddDays(1)));

    private static DateTimeOffset StartOfDay(DateOnly day)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, PracticeTimeZone.GetUtcOffset(local)).ToUniversalTime();
    }

    // Null when the patient is not one of the provider's live records.
    public static async Task<AccessLogPage?> ForPatientAsync(
        AnamnysDbContext db, Guid providerId, Guid patientId, DateTimeOffset from, DateTimeOffset to, int page, CancellationToken ct)
    {
        if (!await db.Patients.AsNoTracking().AnyAsync(p => p.Id == patientId && p.ProviderId == providerId && p.DiscardedAt == null, ct))
        {
            return null;
        }
        page = Math.Clamp(page, 1, MaxPage);
        var (fromUtc, toUtc) = (from.ToUniversalTime(), to.ToUniversalTime());
        var offset = (page - 1) * PageSize;
        var take = PageSize + 1;
        var rows = await db.Database.SqlQuery<Row>(
            $"""
            SELECT 'read' AS "Kind", l."Resource", l."ResourceId", l."ActorType", l."Count", l."At" AS "FirstAt", l."LastAt",
                   NULL::text AS "Action", NULL::timestamptz AS "FromStartsAt", NULL::timestamptz AS "ToStartsAt",
                   NULL::text AS "FromStatus", NULL::text AS "ToStatus", NULL::uuid AS "AppointmentId", l."Id"
              FROM "AccessLogs" l
             WHERE l."ProviderId" = {providerId} AND l."PatientId" = {patientId} AND l."LastAt" >= {fromUtc} AND l."LastAt" < {toUtc}
            UNION ALL
            SELECT 'appointment', NULL::text, NULL::uuid, h."ActorType", NULL::integer, h."At", h."At",
                   h."Action", h."FromStartsAt", h."ToStartsAt", h."FromStatus", h."ToStatus", h."AppointmentId", h."Id"
              FROM "AppointmentHistory" h
             WHERE h."ProviderId" = {providerId} AND h."PatientId" = {patientId} AND h."At" >= {fromUtc} AND h."At" < {toUtc}
             ORDER BY "LastAt" DESC, "Id" DESC
             LIMIT {take} OFFSET {offset}
            """).ToListAsync(ct);
        var items = rows.Take(PageSize)
            .Select(r => new AccessLogItem(r.Kind, r.Resource, r.ResourceId, r.ActorType, r.Count, r.FirstAt, r.LastAt, r.Action,
                r.FromStartsAt, r.ToStartsAt, r.FromStatus, r.ToStatus, r.AppointmentId))
            .ToList();
        return new AccessLogPage(items, page, rows.Count > PageSize);
    }

    // Null when the provider has neither the appointment nor any history of it (an occurrence deleted later keeps its history).
    public static async Task<AppointmentHistoryList?> ForAppointmentAsync(
        AnamnysDbContext db, Guid providerId, Guid appointmentId, CancellationToken ct)
    {
        var items = await db.AppointmentHistory.AsNoTracking()
            .Where(h => h.ProviderId == providerId && h.AppointmentId == appointmentId)
            .OrderBy(h => h.At).ThenBy(h => h.Id)
            .Select(h => new AppointmentHistoryItem(h.ActorType, h.Action, h.FromStartsAt, h.ToStartsAt, h.FromStatus, h.ToStatus, h.At,
                h.FromPriceCents, h.ToPriceCents, h.FromPayment, h.ToPayment, h.Detail))
            .ToListAsync(ct);
        if (items.Count == 0
            && !await db.Appointments.AsNoTracking().AnyAsync(a => a.Id == appointmentId && a.ProviderId == providerId, ct))
        {
            return null;
        }
        return new AppointmentHistoryList(items);
    }

    private sealed class Row
    {
        public string Kind { get; set; } = "";
        public string? Resource { get; set; }
        public Guid? ResourceId { get; set; }
        public string ActorType { get; set; } = "";
        public int? Count { get; set; }
        public DateTimeOffset FirstAt { get; set; }
        public DateTimeOffset LastAt { get; set; }
        public string? Action { get; set; }
        public DateTimeOffset? FromStartsAt { get; set; }
        public DateTimeOffset? ToStartsAt { get; set; }
        public string? FromStatus { get; set; }
        public string? ToStatus { get; set; }
        public Guid? AppointmentId { get; set; }
        public Guid Id { get; set; }
    }
}
