using System.Linq.Expressions;
using Anamnys.Server.Appointments;
using Anamnys.Server.Availability;
using Anamnys.Server.Billing;
using Anamnys.Server.Data;
using Anamnys.Server.Data.Entities;
using Anamnys.Server.Finance;
using Anamnys.Server.Notes;
using Anamnys.Server.OwnRoom;
using Anamnys.Server.Tiss;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Server.Dashboard;

// design/specs/2026-12-16-provider-dashboard-design.md §1 and §5, always for one provider. Discarded patients never appear;
// archived ones do. "Today" and "overdue" are in the practice zone. Each pending list holds at most Cap items plus its true
// total; the recent activity holds the ActivityCap newest events of the last ActivityWindow.
public static class DashboardQueries
{
    public const int Cap = 5;
    public const int ActivityCap = 5;
    public static readonly TimeSpan ActivityWindow = TimeSpan.FromDays(7);
    private const string Processing = "Processing";

    public static async Task<DashboardView> GetAsync(
        AnamnysDbContext db, BillingOptions billing, Guid providerId, DateTimeOffset now, CancellationToken ct)
    {
        var today = AvailabilityTime.LocalDate(now, AvailabilityTime.Provider);
        var keys = (await Entitlements.ResolveAsync(db, billing, providerId, now, ct)).Keys;

        var offersRoom = keys.Contains(FeatureKeys.OwnRoom) && (await RoomService.GetSettingsAsync(db, providerId, ct))?.OfferOwnRoom == true;
        var pending = new DashboardPending(
            await FailedNotesAsync(db, providerId, ct),
            await SafetyPlansAsync(db, providerId, today, ct),
            keys.Contains(FeatureKeys.Tiss) ? await AuthorizationsAsync(db, providerId, today, ct) : null,
            keys.Contains(FeatureKeys.Tiss) ? await DenialsAsync(db, providerId, ct) : null,
            await ReceiptsAsync(db, providerId, ct));
        var counts = new DashboardCounts(
            await PendingNoteCountAsync(db, providerId, n => n.Status != Processing, ct),
            await PendingNoteCountAsync(db, providerId, n => n.Status == Processing, ct),
            pending.FailedNotes.Total + pending.SafetyPlans.Total + (pending.Authorizations?.Total ?? 0) + (pending.Denials?.Total ?? 0)
                + pending.Receipts.Total,
            await FinanceQueries.PendingAllCentsAsync(db, providerId, ct));
        return new DashboardView(
            counts, await TodayAsync(db, providerId, today, offersRoom, ct), pending, await RecentActivityAsync(db, providerId, now, ct));
    }

    // The patients named anywhere in the answer, what the read log records.
    public static IReadOnlyCollection<Guid> PatientsOf(DashboardView view) =>
        [.. view.Today.Select(a => a.PatientId)
            .Concat(view.Pending.FailedNotes.Items.Select(i => i.PatientId))
            .Concat(view.Pending.SafetyPlans.Items.Select(i => i.PatientId))
            .Concat(view.Pending.Authorizations?.Items.Select(i => i.PatientId) ?? [])
            .Concat(view.Pending.Denials?.Items.Select(i => i.PatientId) ?? [])
            .Concat(view.Pending.Receipts.Items.Select(i => i.PatientId))
            .Concat(view.RecentActivity.Select(a => a.PatientId))
            .Distinct()];

    // The notes of the list's "pending" filter (NoteList.IsPending) narrowed by status: Processing on one card ("Processando"),
    // Draft and ReadyForReview on the other ("A revisar e assinar").
    private static async Task<int> PendingNoteCountAsync(
        AnamnysDbContext db, Guid providerId, Expression<Func<Note, bool>> byStatus, CancellationToken ct) =>
        await (
            from n in db.Notes.AsNoTracking().Where(n => n.ProviderId == providerId).Where(NoteList.IsPending).Where(byStatus)
            join p in db.Patients.AsNoTracking() on n.PatientId equals p.Id
            where p.ProviderId == providerId && p.DiscardedAt == null
            select n.Id)
            .CountAsync(ct);

    // The note list's "failed" filter (NoteList.IsFailed), newest first.
    private static async Task<DashboardList<DashboardFailedNote>> FailedNotesAsync(AnamnysDbContext db, Guid providerId, CancellationToken ct)
    {
        var rows =
            from n in db.Notes.AsNoTracking().Where(n => n.ProviderId == providerId).Where(NoteList.IsFailed)
            join p in db.Patients.AsNoTracking() on n.PatientId equals p.Id
            where p.ProviderId == providerId && p.DiscardedAt == null
            select new { n.Id, n.PatientId, p.FirstName, p.LastName, n.CreatedAt };
        var total = await rows.CountAsync(ct);
        var items = await rows.OrderByDescending(r => r.CreatedAt).ThenBy(r => r.Id).Take(Cap).ToListAsync(ct);
        return new(total, [.. items.Select(r => new DashboardFailedNote(r.Id, r.PatientId, Name(r.FirstName, r.LastName), r.CreatedAt))]);
    }

    private static async Task<List<DashboardAppointment>> TodayAsync(
        AnamnysDbContext db, Guid providerId, DateOnly today, bool offersRoom, CancellationToken ct)
    {
        var zone = AvailabilityTime.Provider;
        var start = AvailabilityTime.DayStart(today, zone);
        var end = AvailabilityTime.DayStart(today.AddDays(1), zone);
        var rows = await (
            from a in db.Appointments.AsNoTracking()
            join p in db.Patients.AsNoTracking() on new { a.PatientId, a.ProviderId } equals new { PatientId = p.Id, p.ProviderId }
            where a.ProviderId == providerId && p.DiscardedAt == null && a.StartsAt >= start && a.StartsAt < end
                && a.Status != AppointmentStatus.Cancelled
            orderby a.StartsAt, a.Id
            select new { a.Id, a.PatientId, p.FirstName, p.LastName, a.StartsAt, a.EndsAt, a.Status, a.Modality })
            .ToListAsync(ct);
        return [.. rows.Select(r => new DashboardAppointment(
            r.Id, r.PatientId, Name(r.FirstName, r.LastName), r.StartsAt, r.EndsAt, r.Status, r.Modality, offersRoom && r.Modality == RoomRules.Online))];
    }

    private static async Task<DashboardList<DashboardSafetyPlan>> SafetyPlansAsync(
        AnamnysDbContext db, Guid providerId, DateOnly today, CancellationToken ct)
    {
        var rows = await (
            from s in db.SafetyPlans.AsNoTracking()
            join p in db.Patients.AsNoTracking() on new { s.PatientId, s.ProviderId } equals new { PatientId = p.Id, p.ProviderId }
            where s.ProviderId == providerId && p.DiscardedAt == null && s.SignedAt != null && s.SupersededAt == null
                && s.ReviewOn != null && s.ReviewOn < today
            orderby s.ReviewOn, s.PatientId
            select new { s.PatientId, p.FirstName, p.LastName, ReviewOn = s.ReviewOn!.Value })
            .ToListAsync(ct);
        return new(rows.Count, [.. rows.Take(Cap).Select(r => new DashboardSafetyPlan(r.PatientId, Name(r.FirstName, r.LastName), r.ReviewOn))]);
    }

    private static async Task<DashboardList<DashboardAuthorization>> AuthorizationsAsync(
        AnamnysDbContext db, Guid providerId, DateOnly today, CancellationToken ct)
    {
        var rows = await (
            from a in db.InsurerAuthorizations.AsNoTracking()
            join p in db.Patients.AsNoTracking() on new { Id = a.PatientId, a.ProviderId } equals new { p.Id, p.ProviderId }
            where a.ProviderId == providerId && p.DiscardedAt == null
            select new
            {
                a.Id, a.PatientId, p.FirstName, p.LastName, a.SessionsAuthorized, a.ValidUntil,
                Performed = db.TissGuides.Count(g => g.AuthorizationId == a.Id && g.ProviderId == a.ProviderId),
            })
            .ToListAsync(ct);
        var due = rows
            .Select(r =>
            {
                var balance = AuthorizationRules.Balance(r.SessionsAuthorized, r.Performed);
                return new DashboardAuthorization(
                    r.Id, r.PatientId, Name(r.FirstName, r.LastName), AuthorizationRules.Status(balance, r.ValidUntil, today), balance, r.ValidUntil);
            })
            .Where(a => a.Status != AuthorizationRules.Active)
            .OrderBy(a => a.Status == AuthorizationRules.Closed ? 0 : 1).ThenBy(a => a.ValidUntil).ThenBy(a => a.AuthorizationId)
            .ToList();
        return new(due.Count, [.. due.Take(Cap)]);
    }

    private static async Task<DashboardList<DashboardDenial>> DenialsAsync(AnamnysDbContext db, Guid providerId, CancellationToken ct)
    {
        var rows = await (
            from d in db.Denials.AsNoTracking()
            join g in db.TissGuides.AsNoTracking() on new { Id = d.GuideId, d.ProviderId } equals new { g.Id, g.ProviderId }
            join p in db.Patients.AsNoTracking() on new { Id = g.PatientId, g.ProviderId } equals new { p.Id, p.ProviderId }
            where d.ProviderId == providerId && p.DiscardedAt == null && d.AppealStatus == Denial.None && d.ResolvedAt == null
            select new { d.GuideId, g.PatientId, p.FirstName, p.LastName, g.ServiceDate, d.Amount })
            .ToListAsync(ct);
        var guides = rows
            .GroupBy(r => r.GuideId)
            .Select(g => new DashboardDenial(
                g.Key, g.First().PatientId, Name(g.First().FirstName, g.First().LastName), g.First().ServiceDate, g.Sum(r => r.Amount)))
            .OrderByDescending(d => d.ServiceDate).ThenBy(d => d.GuideId)
            .ToList();
        return new(guides.Count, [.. guides.Take(Cap)]);
    }

    // F-69: the receipts list of the Financeiro page (FinanceQueries.ReceiptsAsync), the Cap oldest payments.
    private static async Task<DashboardList<DashboardReceipt>> ReceiptsAsync(AnamnysDbContext db, Guid providerId, CancellationToken ct)
    {
        var list = await FinanceQueries.ReceiptsAsync(db, providerId, null, ct);
        return new(list.Total, [.. list.Sessions.Take(Cap).Select(s => new DashboardReceipt(s.AppointmentId, s.PatientId, s.PatientName, s.PaidOn, s.PriceCents))]);
    }

    // §5 "Recent activity": each source gives its ActivityCap newest events in (now - ActivityWindow, now]; the merge keeps the
    // ActivityCap newest overall. Sources:
    // - note_ready: no column records the move to ReadyForReview, so a note still ReadyForReview, unsigned, with its structuring
    //   done (not pending, not failed) counts at its UpdatedAt, which the structuring job sets when it finishes (a later edit
    //   moves it too). Intake notes are left to intake_received.
    // - note_signed: Notes.SignedAt.
    // - intake_received: the intake's answers became its Anamnese note (the note's CreatedAt); there is no patient-side submission yet.
    // - consent_signed: RecordingConsents.SignedAt (still listed if revoked later).
    // - payment_registered: an AppointmentHistory payment_changed row to "paid", with the session's practice-zone date.
    private static async Task<List<DashboardActivity>> RecentActivityAsync(
        AnamnysDbContext db, Guid providerId, DateTimeOffset now, CancellationToken ct)
    {
        var since = now - ActivityWindow;
        var patients = db.Patients.AsNoTracking().Where(p => p.ProviderId == providerId && p.DiscardedAt == null);
        var notes = db.Notes.AsNoTracking().Where(n => n.ProviderId == providerId);

        var ready = await (
            from n in notes
            join p in patients on n.PatientId equals p.Id
            where n.Status == "ReadyForReview" && n.SignedAt == null && n.IntakeId == null
                && n.StructureStatus != "pending" && n.StructureStatus != "failed" && n.UpdatedAt > since && n.UpdatedAt <= now
            orderby n.UpdatedAt descending
            select new Row(n.Id, n.PatientId, p.FirstName, p.LastName, n.UpdatedAt, null))
            .Take(ActivityCap).ToListAsync(ct);
        var signed = await (
            from n in notes
            join p in patients on n.PatientId equals p.Id
            where n.SignedAt > since && n.SignedAt <= now
            orderby n.SignedAt descending
            select new Row(n.Id, n.PatientId, p.FirstName, p.LastName, n.SignedAt!.Value, null))
            .Take(ActivityCap).ToListAsync(ct);
        var intakes = await (
            from i in db.Intakes.AsNoTracking()
            join n in notes on i.NoteId equals n.Id
            join p in patients on i.PatientId equals p.Id
            where i.ProviderId == providerId && n.CreatedAt > since && n.CreatedAt <= now
            orderby n.CreatedAt descending
            select new Row(i.Id, i.PatientId, p.FirstName, p.LastName, n.CreatedAt, null))
            .Take(ActivityCap).ToListAsync(ct);
        var consents = await (
            from c in db.RecordingConsents.AsNoTracking()
            join p in patients on c.PatientId equals p.Id
            where c.ProviderId == providerId && c.SignedAt > since && c.SignedAt <= now
            orderby c.SignedAt descending
            select new Row(c.Id, c.PatientId, p.FirstName, p.LastName, c.SignedAt!.Value, null))
            .Take(ActivityCap).ToListAsync(ct);
        var payments = await (
            from h in db.AppointmentHistory.AsNoTracking()
            join p in patients on h.PatientId equals p.Id
            where h.ProviderId == providerId && h.Action == AppointmentHistoryLog.PaymentChanged && h.ToPayment == SessionFinance.Paid
                && h.AppointmentId != null && h.ToStartsAt != null && h.At > since && h.At <= now
            orderby h.At descending
            select new Row(h.AppointmentId!.Value, h.PatientId, p.FirstName, p.LastName, h.At, h.ToStartsAt))
            .Take(ActivityCap).ToListAsync(ct);

        return [.. Events(DashboardActivityKinds.NoteReady, ready)
            .Concat(Events(DashboardActivityKinds.NoteSigned, signed))
            .Concat(Events(DashboardActivityKinds.IntakeReceived, intakes))
            .Concat(Events(DashboardActivityKinds.ConsentSigned, consents))
            .Concat(Events(DashboardActivityKinds.PaymentRegistered, payments))
            .OrderByDescending(a => a.At).ThenBy(a => a.Kind, StringComparer.Ordinal).ThenBy(a => a.TargetId)
            .Take(ActivityCap)];
    }

    private static IEnumerable<DashboardActivity> Events(string kind, List<Row> rows) =>
        rows.Select(r => new DashboardActivity(
            kind, r.At, r.PatientId, Name(r.FirstName, r.LastName), r.TargetId,
            r.SessionStartsAt is { } startsAt ? AvailabilityTime.LocalDate(startsAt, AvailabilityTime.Provider) : null));

    private sealed record Row(Guid TargetId, Guid PatientId, string FirstName, string LastName, DateTimeOffset At, DateTimeOffset? SessionStartsAt);

    private static string Name(string firstName, string lastName) => $"{firstName} {lastName}".Trim();
}
