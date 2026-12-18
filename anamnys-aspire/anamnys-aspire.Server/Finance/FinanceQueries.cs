using System.Globalization;
using System.Text.RegularExpressions;
using Anamnys.Server.Appointments;
using Anamnys.Server.Availability;
using Anamnys.Server.Data;
using Anamnys.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Server.Finance;

public sealed record FinanceExport(IReadOnlyList<FinanceCsvRow> Rows, IReadOnlyList<Guid> PatientIds);

// The finance month of design/specs/2026-12-15-session-finance-design.md §3, always for one provider. A session belongs to the
// month of its local date in the practice zone; "received" counts by the payment date instead. Sessions attended before F-72
// and never edited (BillingType still null) are left out. Discarded records never appear.
public static partial class FinanceQueries
{
    private static readonly StringComparer NameOrder = StringComparer.Create(new CultureInfo("pt-BR"), ignoreCase: true);

    [GeneratedRegex("^[0-9]{4}-(0[1-9]|1[0-2])$")]
    private static partial Regex MonthPattern();

    // "2026-12" -> 2026-12-01; null for anything else (a year outside 2000-2100 included).
    public static DateOnly? ParseMonth(string? month)
    {
        if (month is null || !MonthPattern().IsMatch(month))
        {
            return null;
        }
        var year = int.Parse(month[..4], CultureInfo.InvariantCulture);
        return year is >= 2000 and <= 2100 ? new DateOnly(year, int.Parse(month[5..], CultureInfo.InvariantCulture), 1) : null;
    }

    public static string FormatMonth(DateOnly monthStart) => monthStart.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    public static async Task<FinanceMonth> GetAsync(
        AnamnysDbContext db, Guid providerId, DateOnly monthStart, Guid? patientId, CancellationToken ct)
    {
        // Open sessions of any date; the month only drives the totals.
        var sessions = await SessionsAsync(db, providerId, null, patientId, ct, openOnly: true);
        var zone = AvailabilityTime.Provider;
        var start = AvailabilityTime.DayStart(monthStart, zone);
        var end = AvailabilityTime.DayStart(monthStart.AddMonths(1), zone);
        bool InMonth(DateTimeOffset startsAt) => startsAt >= start && startsAt < end;

        var pending = sessions
            .Where(s => s.Appointment is { BillingType: SessionFinance.Particular, PaymentStatus: SessionFinance.Pending })
            .GroupBy(s => s.Appointment.PatientId)
            .Select(g => new PendingPatient(
                g.Key,
                g.First().PatientName,
                g.Sum(s => (long)(s.Appointment.PriceCentsSnapshot ?? 0)),
                [.. g.OrderBy(s => s.Appointment.StartsAt).ThenBy(s => s.Appointment.Id).Select(s => new PendingSession(
                    s.Appointment.Id, s.Appointment.StartsAt, s.Appointment.PriceCentsSnapshot, s.Appointment.Status == AppointmentStatus.NoShow))],
                g.First().Archived))
            .OrderBy(p => p.PatientName, NameOrder).ThenBy(p => p.PatientId)
            .ToList();

        var convenio = sessions.Where(s => s.Appointment.BillingType == SessionFinance.Convenio).Select(s => s.Appointment).ToList();
        var guides = await FinanceService.MatchGuidesAsync(db, providerId, convenio, ct);
        var names = sessions.ToDictionary(s => s.Appointment.Id, s => s.PatientName);
        var convenioOpen = convenio
            .Where(a => guides[a.Id] is not { Status: TissGuide.Paid })
            .OrderBy(a => a.StartsAt).ThenBy(a => a.Id)
            .Select(a => new ConvenioOpenSession(
                a.Id, a.PatientId, names[a.Id], a.StartsAt, guides[a.Id]?.Id, guides[a.Id]?.Status,
                guides[a.Id] is { } guide ? SessionFinance.GuideCents(guide) : null))
            .ToList();

        var totals = new FinanceTotals(
            await ReceivedCentsAsync(db, providerId, monthStart, patientId, ct),
            pending.SelectMany(p => p.Sessions).Where(s => InMonth(s.StartsAt)).Sum(s => (long)(s.PriceCents ?? 0)),
            pending.Sum(p => p.TotalCents),
            convenioOpen.Count(c => InMonth(c.StartsAt)),
            convenioOpen.Where(c => InMonth(c.StartsAt)).Sum(c => c.ValueCents ?? 0));
        return new FinanceMonth(FormatMonth(monthStart), totals, pending, convenioOpen);
    }

    // Every billable session of the month, by date then patient, as the CSV lists them, and the patients it names.
    public static async Task<FinanceExport> ExportAsync(
        AnamnysDbContext db, Guid providerId, DateOnly monthStart, CancellationToken ct)
    {
        var sessions = await SessionsAsync(db, providerId, monthStart, null, ct);
        var guides = await FinanceService.MatchGuidesAsync(
            db, providerId, [.. sessions.Where(s => s.Appointment.BillingType == SessionFinance.Convenio).Select(s => s.Appointment)], ct);
        var zone = AvailabilityTime.Provider;
        var rows = sessions
            .OrderBy(s => s.Appointment.StartsAt).ThenBy(s => s.PatientName, NameOrder).ThenBy(s => s.Appointment.Id)
            .Select(s =>
            {
                var a = s.Appointment;
                var guide = a.BillingType == SessionFinance.Convenio ? guides[a.Id] : null;
                return new FinanceCsvRow(
                    AvailabilityTime.LocalDate(a.StartsAt, zone), s.PatientName, a.BillingType!,
                    guide is not null ? SessionFinance.GuideCents(guide) : a.PriceCentsSnapshot,
                    a.PaymentStatus, a.PaidOn, a.PaymentMethod, guide?.Status);
            })
            .ToList();
        return new FinanceExport(rows, [.. sessions.Select(s => s.Appointment.PatientId).Distinct()]);
    }

    // The month's settled particular sessions: "paid" by payment date (the rows of the received total, newest payment first) or
    // "exempt" by session date. Archived patients are listed, flagged.
    public static async Task<FinanceSettled> SettledAsync(
        AnamnysDbContext db, Guid providerId, DateOnly monthStart, string status, Guid? patientId, CancellationToken ct)
    {
        var zone = AvailabilityTime.Provider;
        var paid = status == SessionFinance.Paid;
        var last = monthStart.AddMonths(1).AddDays(-1);
        var start = AvailabilityTime.DayStart(monthStart, zone);
        var end = AvailabilityTime.DayStart(monthStart.AddMonths(1), zone);
        var rows = await (
            from a in db.Appointments.AsNoTracking()
            join p in db.Patients.AsNoTracking() on new { a.PatientId, a.ProviderId } equals new { PatientId = p.Id, p.ProviderId }
            where a.ProviderId == providerId && p.DiscardedAt == null && (patientId == null || a.PatientId == patientId)
                && a.BillingType == SessionFinance.Particular && a.PaymentStatus == status
                && (paid ? a.PaidOn >= monthStart && a.PaidOn <= last : a.StartsAt >= start && a.StartsAt < end)
                && (a.Status == AppointmentStatus.Attended || (a.Status == AppointmentStatus.NoShow && a.ChargeNoShow))
            orderby a.PaidOn descending, a.StartsAt descending, a.Id
            select new
            {
                a.Id, a.PatientId, p.FirstName, p.LastName, a.StartsAt, a.PriceCentsSnapshot, a.PaidOn, a.PaymentMethod,
                Archived = p.ArchivedAt != null,
            })
            .ToListAsync(ct);
        var sessions = rows.Select(r => new SettledSession(
            r.Id, r.PatientId, $"{r.FirstName} {r.LastName}".Trim(), r.StartsAt, r.PriceCentsSnapshot,
            paid ? r.PaidOn : null, paid ? r.PaymentMethod : null, r.Archived)).ToList();
        return new FinanceSettled(FormatMonth(monthStart), status, sessions.Sum(s => (long)(s.PriceCents ?? 0)), sessions);
    }

    // "Recibos a emitir" (F-69, design/specs/2026-12-17-session-receipts-design.md §2): paid particular sessions without a receipt
    // date, of any month, by payment date then start. Discarded patients never appear; archived ones are flagged.
    public static async Task<ReceiptList> ReceiptsAsync(AnamnysDbContext db, Guid providerId, Guid? patientId, CancellationToken ct)
    {
        var rows = await (
            from a in db.Appointments.AsNoTracking()
            join p in db.Patients.AsNoTracking() on new { a.PatientId, a.ProviderId } equals new { PatientId = p.Id, p.ProviderId }
            where a.ProviderId == providerId && p.DiscardedAt == null && (patientId == null || a.PatientId == patientId)
                && a.BillingType == SessionFinance.Particular && a.PaymentStatus == SessionFinance.Paid && a.PaidOn != null
                && a.ReceiptIssuedOn == null
            orderby a.PaidOn, a.StartsAt, a.Id
            select new
            {
                a.Id, a.PatientId, p.FirstName, p.LastName, a.StartsAt, a.PriceCentsSnapshot, PaidOn = a.PaidOn!.Value, a.PaymentMethod,
                p.Cpf, p.PayerName, p.PayerCpf, Archived = p.ArchivedAt != null,
            })
            .ToListAsync(ct);
        var sessions = rows.Select(r => new ReceiptSession(
            r.Id, r.PatientId, $"{r.FirstName} {r.LastName}".Trim(), r.StartsAt, r.PriceCentsSnapshot, r.PaidOn, r.PaymentMethod,
            r.Cpf, r.PayerName, r.PayerCpf, r.Archived)).ToList();
        return new ReceiptList(sessions.Count, sessions);
    }

    // The patient's paid particular sessions paid since `months` months before today (practice zone), newest payment first; null
    // for a patient that is not the provider's or is discarded.
    public static async Task<PatientPaid?> PaidAsync(
        AnamnysDbContext db, Guid providerId, Guid patientId, int months, DateTimeOffset now, CancellationToken ct)
    {
        var patient = await db.Patients.AsNoTracking()
            .Where(p => p.Id == patientId && p.ProviderId == providerId && p.DiscardedAt == null)
            .Select(p => new { Archived = p.ArchivedAt != null }).SingleOrDefaultAsync(ct);
        if (patient is null)
        {
            return null;
        }
        var since = AvailabilityTime.LocalDate(now, AvailabilityTime.Provider).AddMonths(-months);
        var rows = await db.Appointments.AsNoTracking()
            .Where(a => a.ProviderId == providerId && a.PatientId == patientId
                && a.BillingType == SessionFinance.Particular && a.PaymentStatus == SessionFinance.Paid && a.PaidOn != null && a.PaidOn >= since)
            .OrderByDescending(a => a.PaidOn).ThenByDescending(a => a.StartsAt).ThenBy(a => a.Id)
            .Select(a => new PatientPaidSession(a.Id, a.StartsAt, a.PriceCentsSnapshot, a.PaidOn!.Value, a.PaymentMethod, a.ReceiptIssuedOn))
            .ToListAsync(ct);
        return new PatientPaid(patient.Archived, rows);
    }

    // The patients a finance read lists (what the read log records): the patients of the pending and open convenio sessions.
    public static IReadOnlyList<Guid> PatientsOf(FinanceMonth month) =>
        [.. month.Pending.Select(p => p.PatientId).Concat(month.ConvenioOpen.Select(c => c.PatientId)).Distinct()];

    private sealed record SessionRow(Appointment Appointment, string PatientName, bool Archived);

    private static async Task<List<SessionRow>> SessionsAsync(
        AnamnysDbContext db, Guid providerId, DateOnly? monthStart, Guid? patientId, CancellationToken ct, bool openOnly = false)
    {
        var zone = AvailabilityTime.Provider;
        DateTimeOffset? start = monthStart is { } m ? AvailabilityTime.DayStart(m, zone) : null;
        DateTimeOffset? end = monthStart is { } m2 ? AvailabilityTime.DayStart(m2.AddMonths(1), zone) : null;
        var rows = await (
            from a in db.Appointments.AsNoTracking()
            join p in db.Patients.AsNoTracking() on new { a.PatientId, a.ProviderId } equals new { PatientId = p.Id, p.ProviderId }
            where a.ProviderId == providerId && (start == null || a.StartsAt >= start) && (end == null || a.StartsAt < end) && p.DiscardedAt == null
                && (patientId == null || a.PatientId == patientId)
                && (!openOnly || a.BillingType == SessionFinance.Convenio
                    || (a.BillingType == SessionFinance.Particular && a.PaymentStatus == SessionFinance.Pending))
                && a.BillingType != null
                && (a.Status == AppointmentStatus.Attended
                    || (a.Status == AppointmentStatus.NoShow && a.ChargeNoShow && a.BillingType == SessionFinance.Particular))
            select new { Appointment = a, p.FirstName, p.LastName, Archived = p.ArchivedAt != null })
            .ToListAsync(ct);
        return [.. rows.Select(r => new SessionRow(r.Appointment, $"{r.FirstName} {r.LastName}".Trim(), r.Archived))];
    }

    // Equality with the finance read is proven by DashboardQueriesTests.GetAsync_Receivable_EqualsTheFinancePendingAllCents.
    // What GetAsync reports as totals.pendingAllCents without the patient filter: every pending billable particular session of any
    // month (null price counts as zero), as the dashboard shows it.
    public static async Task<long> PendingAllCentsAsync(AnamnysDbContext db, Guid providerId, CancellationToken ct) =>
        await (
            from a in db.Appointments.AsNoTracking()
            join p in db.Patients.AsNoTracking() on new { a.PatientId, a.ProviderId } equals new { PatientId = p.Id, p.ProviderId }
            where a.ProviderId == providerId && p.DiscardedAt == null
                && a.BillingType == SessionFinance.Particular && a.PaymentStatus == SessionFinance.Pending
                && (a.Status == AppointmentStatus.Attended || (a.Status == AppointmentStatus.NoShow && a.ChargeNoShow))
            select (long)(a.PriceCentsSnapshot ?? 0))
            .SumAsync(ct);

    // Particular sessions paid with a payment date inside the month, whatever the session's own date.
    private static async Task<long> ReceivedCentsAsync(
        AnamnysDbContext db, Guid providerId, DateOnly monthStart, Guid? patientId, CancellationToken ct)
    {
        var last = monthStart.AddMonths(1).AddDays(-1);
        return await (
            from a in db.Appointments.AsNoTracking()
            join p in db.Patients.AsNoTracking() on new { a.PatientId, a.ProviderId } equals new { PatientId = p.Id, p.ProviderId }
            where a.ProviderId == providerId && p.DiscardedAt == null && (patientId == null || a.PatientId == patientId)
                && a.BillingType == SessionFinance.Particular && a.PaymentStatus == SessionFinance.Paid
                && a.PaidOn >= monthStart && a.PaidOn <= last
                && (a.Status == AppointmentStatus.Attended || (a.Status == AppointmentStatus.NoShow && a.ChargeNoShow))
            select (long)(a.PriceCentsSnapshot ?? 0))
            .SumAsync(ct);
    }
}
