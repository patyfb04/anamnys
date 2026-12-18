using System.Globalization;
using Anamnys.Server.Appointments;
using Anamnys.Server.Availability;
using Anamnys.Server.Data;
using Anamnys.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Server.Finance;

// Provider-scoped finance operations on one appointment (design/specs/2026-12-15-session-finance-design.md §2, §3). Every call
// resolves the appointment with ProviderId == providerId, so a foreign id is indistinguishable from a missing one. Each change
// writes its AppointmentHistory row in the same SaveChanges. Changes are refused for an archived patient and for an appointment
// that is not a billable session.
public static class FinanceService
{
    private const string NoShowCharged = "no_show_charged";
    private const string NoShowWaived = "no_show_waived";

    // "Cobrar falta" (charge) or "Não cobrar" on a no-show. Charging is only ever particular: the price is filled as for a
    // particular session, the payment starts pending, and a convenio left over from an earlier attendance becomes particular.
    // "Não cobrar" keeps the other columns, and is refused once the no-show was paid (undo the payment first).
    public static async Task<FinanceResult> ChargeNoShowAsync(
        AnamnysDbContext db, Guid providerId, Guid appointmentId, bool charge, DateTimeOffset now, CancellationToken ct)
    {
        var appointment = await db.Appointments.SingleOrDefaultAsync(a => a.Id == appointmentId && a.ProviderId == providerId, ct);
        if (appointment is null)
        {
            return FinanceResult.NotFound();
        }
        var patient = await PatientFinanceAsync(db, providerId, appointment.PatientId, ct);
        if (patient.ArchivedAt is not null)
        {
            return FinanceResult.Archived();
        }
        if (appointment.Status != AppointmentStatus.NoShow)
        {
            return FinanceResult.NotBillable();
        }

        if (charge && !(appointment.ChargeNoShow && appointment.BillingType == SessionFinance.Particular))
        {
            var fromType = appointment.BillingType;
            var fromPrice = appointment.PriceCentsSnapshot;
            var fromPayment = appointment.PaymentStatus;
            appointment.ChargeNoShow = true;
            if (appointment.BillingType != SessionFinance.Particular)
            {
                var providerDefault = await ProviderDefaultAsync(db, providerId, ct);
                SessionFinance.FillParticular(appointment, patient.SessionPriceCents, providerDefault);
            }
            if (fromType == SessionFinance.Convenio)
            {
                AppointmentHistoryLog.AddFinance(db, appointment, AppointmentHistoryLog.BillingTypeChanged,
                    fromPrice, appointment.PriceCentsSnapshot, fromPayment, appointment.PaymentStatus,
                    $"{SessionFinance.Convenio}→{SessionFinance.Particular}", now);
            }
            AppointmentHistoryLog.AddFinance(db, appointment, AppointmentHistoryLog.PaymentChanged,
                appointment.PriceCentsSnapshot, appointment.PriceCentsSnapshot, fromPayment, appointment.PaymentStatus, NoShowCharged, now);
            await db.SaveChangesAsync(ct);
        }
        else if (!charge && appointment.ChargeNoShow)
        {
            if (appointment.PaymentStatus == SessionFinance.Paid)
            {
                return FinanceResult.Invalid(new Dictionary<string, string[]>
                {
                    ["charge"] = ["A falta já foi paga. Volte o pagamento para pendente antes de não cobrar."],
                });
            }
            appointment.ChargeNoShow = false;
            AppointmentHistoryLog.AddFinance(db, appointment, AppointmentHistoryLog.PaymentChanged,
                appointment.PriceCentsSnapshot, appointment.PriceCentsSnapshot, appointment.PaymentStatus, null, NoShowWaived, now);
            await db.SaveChangesAsync(ct);
        }
        return FinanceResult.Ok(await ViewAsync(db, appointment, ct));
    }

    // One session: billing type, price and payment (a null field is left as it is). The first change on a session attended
    // before F-72 fills its columns as entering finance would.
    public static async Task<FinanceResult> UpdateAsync(
        AnamnysDbContext db, Guid providerId, Guid appointmentId, FinanceUpdate update, DateTimeOffset now, CancellationToken ct)
    {
        var appointment = await db.Appointments.SingleOrDefaultAsync(a => a.Id == appointmentId && a.ProviderId == providerId, ct);
        if (appointment is null)
        {
            return FinanceResult.NotFound();
        }
        var patient = await PatientFinanceAsync(db, providerId, appointment.PatientId, ct);
        if (patient.ArchivedAt is not null)
        {
            return FinanceResult.Archived();
        }
        if (!SessionFinance.IsBillable(appointment))
        {
            return FinanceResult.NotBillable();
        }

        var providerDefault = await ProviderDefaultAsync(db, providerId, ct);
        if (appointment.BillingType is null)
        {
            var hasPlan = await HasActivePlanAsync(db, appointment, ct);
            SessionFinance.FillOnEntry(appointment, patient.SessionPriceCents, providerDefault, hasPlan);
        }
        var today = AvailabilityTime.LocalDate(now, AvailabilityTime.Provider);
        var errors = Validate(update, appointment, today, patient.SessionPriceCents ?? providerDefault);
        if (errors.Count > 0)
        {
            return FinanceResult.Invalid(errors);
        }

        var receiptFromPayment = appointment.PaymentStatus;
        var type = update.BillingType ?? appointment.BillingType!;
        if (type != appointment.BillingType)
        {
            var (fromType, fromPrice, fromPayment) = (appointment.BillingType, appointment.PriceCentsSnapshot, appointment.PaymentStatus);
            if (type == SessionFinance.Convenio)
            {
                appointment.BillingType = SessionFinance.Convenio;
                appointment.PriceCentsSnapshot = null;
                appointment.PaymentStatus = null;
                appointment.PaidOn = null;
                appointment.PaymentMethod = null;
            }
            else
            {
                SessionFinance.FillParticular(appointment, patient.SessionPriceCents, providerDefault);
            }
            AppointmentHistoryLog.AddFinance(db, appointment, AppointmentHistoryLog.BillingTypeChanged,
                fromPrice, appointment.PriceCentsSnapshot, fromPayment, appointment.PaymentStatus, $"{fromType}→{type}", now);
        }

        if (type == SessionFinance.Particular)
        {
            if (update.PriceCents is { } price && price != appointment.PriceCentsSnapshot)
            {
                AppointmentHistoryLog.AddFinance(db, appointment, AppointmentHistoryLog.PriceChanged,
                    appointment.PriceCentsSnapshot, price, appointment.PaymentStatus, appointment.PaymentStatus, null, now);
                appointment.PriceCentsSnapshot = price;
            }
            if (update.PaymentStatus is not null || update.PaidOn is not null || update.PaymentMethod is not null)
            {
                ApplyPayment(db, appointment, update, now);
            }
        }

        ClearReceiptWhenNoLongerPaid(db, appointment, receiptFromPayment, now);
        await db.SaveChangesAsync(ct);
        return FinanceResult.Ok(await ViewAsync(db, appointment, ct));
    }

    // "Marcar como pagas": every id must be a billable particular session of this provider with a price, of a patient who is not archived;
    // otherwise nothing changes and the bad ids come back. One payment_changed row per session that changes, in the same
    // SaveChanges. A session already paid with the same date and method counts as ok and writes nothing.
    public static async Task<MarkPaidResult> MarkPaidAsync(
        AnamnysDbContext db, Guid providerId, IReadOnlyCollection<Guid> appointmentIds, DateOnly paidOn, string method, DateTimeOffset now,
        CancellationToken ct)
    {
        var ids = appointmentIds.Distinct().ToList();
        var appointments = await db.Appointments.Where(a => a.ProviderId == providerId && ids.Contains(a.Id)).ToListAsync(ct);
        var patientIds = appointments.Select(a => a.PatientId).Distinct().ToList();
        var archived = await db.Patients.AsNoTracking()
            .Where(p => p.ProviderId == providerId && p.ArchivedAt != null && patientIds.Contains(p.Id))
            .Select(p => p.Id).ToListAsync(ct);
        var found = appointments.ToDictionary(a => a.Id);
        var bad = ids
            .Where(id => !found.TryGetValue(id, out var a)
                || !SessionFinance.IsBillable(a) || a.BillingType != SessionFinance.Particular || a.PriceCentsSnapshot is null
                || archived.Contains(a.PatientId))
            .ToList();
        if (bad.Count > 0)
        {
            return new MarkPaidResult(0, bad);
        }

        var update = new FinanceUpdate(null, null, SessionFinance.Paid, paidOn, method);
        var updated = 0;
        foreach (var appointment in appointments)
        {
            if (ApplyPayment(db, appointment, update, now))
            {
                updated++;
            }
        }
        await db.SaveChangesAsync(ct);
        return new MarkPaidResult(updated, []);
    }

    // The Receita Saúde receipt of one session (design/specs/2026-12-17-session-receipts-design.md §2): only a paid particular
    // session of a patient who is not archived; the date lies between the payment date and tomorrow; null clears it. Issuing or
    // changing the date writes receipt_issued (the date in Detail), clearing writes receipt_cleared; a repeat changes nothing.
    public static async Task<FinanceResult> SetReceiptAsync(
        AnamnysDbContext db, Guid providerId, Guid appointmentId, DateOnly? issuedOn, DateTimeOffset now, CancellationToken ct)
    {
        var appointment = await db.Appointments.SingleOrDefaultAsync(a => a.Id == appointmentId && a.ProviderId == providerId, ct);
        if (appointment is null)
        {
            return FinanceResult.NotFound();
        }
        var patient = await PatientFinanceAsync(db, providerId, appointment.PatientId, ct);
        if (patient.ArchivedAt is not null)
        {
            return FinanceResult.Archived();
        }
        if (patient.DiscardedAt is not null)
        {
            return FinanceResult.Invalid(new Dictionary<string, string[]> { ["receipt"] = ["Paciente descartado: não é possível alterar o recibo."] });
        }

        if (issuedOn is null)
        {
            if (appointment.ReceiptIssuedOn is not null)
            {
                ClearReceipt(db, appointment, appointment.PaymentStatus, now);
                await db.SaveChangesAsync(ct);
            }
            return FinanceResult.Ok(await ViewAsync(db, appointment, ct));
        }

        if (!IsReceiptEligible(appointment))
        {
            return FinanceResult.Invalid(new Dictionary<string, string[]> { ["receipt"] = ["Só uma sessão particular paga recebe recibo."] });
        }
        var today = AvailabilityTime.LocalDate(now, AvailabilityTime.Provider);
        if (FinanceRules.ReceiptDateError(issuedOn.Value, appointment.PaidOn, today) is { } dateError)
        {
            return FinanceResult.Invalid(new Dictionary<string, string[]> { ["issuedOn"] = [dateError] });
        }
        if (IssueReceipt(db, appointment, issuedOn.Value, now))
        {
            await db.SaveChangesAsync(ct);
        }
        return FinanceResult.Ok(await ViewAsync(db, appointment, ct));
    }

    // "Marcar como emitidos": every id must be a paid particular session of this provider, of a patient who is neither archived nor
    // discarded, paid on or before the date; otherwise nothing changes and the bad ids come back. A session already marked with
    // the same date counts as ok and writes nothing.
    public static async Task<MarkPaidResult> MarkReceiptsAsync(
        AnamnysDbContext db, Guid providerId, IReadOnlyCollection<Guid> appointmentIds, DateOnly issuedOn, DateTimeOffset now,
        CancellationToken ct)
    {
        var ids = appointmentIds.Distinct().ToList();
        var appointments = await db.Appointments.Where(a => a.ProviderId == providerId && ids.Contains(a.Id)).ToListAsync(ct);
        var patientIds = appointments.Select(a => a.PatientId).Distinct().ToList();
        var blocked = await db.Patients.AsNoTracking()
            .Where(p => p.ProviderId == providerId && (p.ArchivedAt != null || p.DiscardedAt != null) && patientIds.Contains(p.Id))
            .Select(p => p.Id).ToListAsync(ct);
        var found = appointments.ToDictionary(a => a.Id);
        var bad = ids
            .Where(id => !found.TryGetValue(id, out var a)
                || !IsReceiptEligible(a) || a.PaidOn > issuedOn || blocked.Contains(a.PatientId))
            .ToList();
        if (bad.Count > 0)
        {
            return new MarkPaidResult(0, bad);
        }

        var updated = appointments.Count(a => IssueReceipt(db, a, issuedOn, now));
        await db.SaveChangesAsync(ct);
        return new MarkPaidResult(updated, []);
    }

    private static bool IsReceiptEligible(Appointment a) =>
        a.BillingType == SessionFinance.Particular && a.PaymentStatus == SessionFinance.Paid && a.PaidOn is not null;

    private static bool IssueReceipt(AnamnysDbContext db, Appointment appointment, DateOnly issuedOn, DateTimeOffset now)
    {
        if (appointment.ReceiptIssuedOn == issuedOn)
        {
            return false;
        }
        AppointmentHistoryLog.AddFinance(db, appointment, AppointmentHistoryLog.ReceiptIssued,
            appointment.PriceCentsSnapshot, appointment.PriceCentsSnapshot, appointment.PaymentStatus, appointment.PaymentStatus,
            issuedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), now);
        appointment.ReceiptIssuedOn = issuedOn;
        return true;
    }

    // receipt_cleared with the date that was cleared in Detail; fromPayment is the payment status before the change that caused it.
    private static void ClearReceipt(AnamnysDbContext db, Appointment appointment, string? fromPayment, DateTimeOffset now)
    {
        AppointmentHistoryLog.AddFinance(db, appointment, AppointmentHistoryLog.ReceiptCleared,
            appointment.PriceCentsSnapshot, appointment.PriceCentsSnapshot, fromPayment, appointment.PaymentStatus,
            appointment.ReceiptIssuedOn!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), now);
        appointment.ReceiptIssuedOn = null;
    }

    // A session that stopped being a paid particular one (back to pending or exempt, or to convenio), or whose payment date moved
    // after the receipt date, loses its receipt date in the same SaveChanges.
    private static void ClearReceiptWhenNoLongerPaid(AnamnysDbContext db, Appointment appointment, string? fromPayment, DateTimeOffset now)
    {
        if (appointment.ReceiptIssuedOn is { } issued && (!IsReceiptEligible(appointment) || appointment.PaidOn > issued))
        {
            ClearReceipt(db, appointment, fromPayment, now);
        }
    }

    // The columns filled the first time an appointment becomes billable (attended, or a charged no-show); nothing happens once
    // BillingType is set. Never saves: the caller's SaveChanges commits it with the status change.
    internal static async Task FillOnEntryAsync(AnamnysDbContext db, Appointment appointment, CancellationToken ct)
    {
        if (appointment.BillingType is not null)
        {
            return;
        }
        var patientPrice = await db.Patients.AsNoTracking()
            .Where(p => p.Id == appointment.PatientId && p.ProviderId == appointment.ProviderId)
            .Select(p => p.SessionPriceCents).SingleAsync(ct);
        var providerDefault = await ProviderDefaultAsync(db, appointment.ProviderId, ct);
        SessionFinance.FillOnEntry(appointment, patientPrice, providerDefault, await HasActivePlanAsync(db, appointment, ct));
    }

    // The TISS guide of each appointment (null: "sem guia"), matched as SessionFinance.MatchGuide does. One query for all the
    // guides of the appointments' patients around their dates, whatever the number of appointments.
    public static async Task<IReadOnlyDictionary<Guid, TissGuide?>> MatchGuidesAsync(
        AnamnysDbContext db, Guid providerId, IReadOnlyCollection<Appointment> appointments, CancellationToken ct)
    {
        var matches = new Dictionary<Guid, TissGuide?>();
        if (appointments.Count == 0)
        {
            return matches;
        }
        var zone = AvailabilityTime.Provider;
        var patientIds = appointments.Select(a => a.PatientId).Distinct().ToList();
        var sessionIds = appointments.Where(a => a.SessionId != null).Select(a => a.SessionId!.Value).Distinct().ToList();
        var dates = appointments.Select(a => AvailabilityTime.LocalDate(a.StartsAt, zone)).ToList();
        var fromDate = dates.Min().AddDays(-1);
        var toDate = dates.Max().AddDays(1);
        var guides = (await db.TissGuides.AsNoTracking()
                .Where(g => g.ProviderId == providerId && patientIds.Contains(g.PatientId)
                    && ((g.ServiceDate >= fromDate && g.ServiceDate <= toDate) || (g.SessionId != null && sessionIds.Contains(g.SessionId.Value))))
                .ToListAsync(ct))
            .ToLookup(g => g.PatientId);
        foreach (var a in appointments)
        {
            matches[a.Id] = SessionFinance.MatchGuide(a, [.. guides[a.PatientId]], zone);
        }
        return matches;
    }

    internal static async Task<AppointmentFinance> ViewAsync(AnamnysDbContext db, Appointment a, CancellationToken ct)
    {
        var guide = a.BillingType == SessionFinance.Convenio ? (await MatchGuidesAsync(db, a.ProviderId, [a], ct))[a.Id] : null;
        return new AppointmentFinance(
            a.Id, a.BillingType, a.PriceCentsSnapshot, a.PaymentStatus, a.PaidOn, a.PaymentMethod, a.ChargeNoShow, guide?.Status, guide?.Id, a.ReceiptIssuedOn);
    }

    // The target state is checked against the current one: a paid session needs its date and method (kept from the current
    // payment when it is already paid), convenio has neither price nor payment, and a no-show is always particular.
    // priceOnSwitch: the price a switch to particular would fill in.
    internal static Dictionary<string, string[]> Validate(FinanceUpdate update, Appointment current, DateOnly today, int? priceOnSwitch)
    {
        var errors = new Dictionary<string, string[]>();
        if (update.BillingType is not null && !SessionFinance.BillingTypes.Contains(update.BillingType))
        {
            errors["billingType"] = ["Escolha particular ou convênio."];
        }
        if (update.PaymentStatus is not null && !SessionFinance.PaymentStatuses.Contains(update.PaymentStatus))
        {
            errors["paymentStatus"] = ["Situação de pagamento inválida."];
        }
        if (update.PaymentMethod is not null && !SessionFinance.PaymentMethods.Contains(update.PaymentMethod))
        {
            errors["paymentMethod"] = ["Escolha Pix, dinheiro, cartão ou transferência."];
        }
        FinanceRules.ValidatePrice(errors, "priceCents", update.PriceCents);
        if (errors.Count > 0)
        {
            return errors;
        }

        var type = update.BillingType ?? current.BillingType;
        if (type == SessionFinance.Convenio)
        {
            if (current.Status == AppointmentStatus.NoShow)
            {
                errors["billingType"] = ["Uma falta cobrada é sempre particular."];
            }
            if (update.PriceCents is not null)
            {
                errors["priceCents"] = ["Sessão de convênio não tem valor próprio: vale o da guia."];
            }
            if (update.PaymentStatus is not null || update.PaidOn is not null || update.PaymentMethod is not null)
            {
                errors["paymentStatus"] = ["Sessão de convênio não tem pagamento: a situação vem da guia."];
            }
            return errors;
        }

        var (status, paidOn, method) = TargetPayment(update, current);
        if (status == SessionFinance.Paid)
        {
            if (paidOn is null)
            {
                errors["paidOn"] = ["Informe a data do pagamento."];
            }
            else if (update.PaidOn is not null && FinanceRules.PaidOnError(paidOn.Value, today) is { } paidOnError)
            {
                errors["paidOn"] = [paidOnError];
            }
            var switching = update.BillingType is not null && update.BillingType != current.BillingType;
            if (update.PaymentStatus == SessionFinance.Paid && (update.PriceCents ?? (switching ? priceOnSwitch : current.PriceCentsSnapshot)) is null)
            {
                errors["priceCents"] = ["Informe o valor da sessão antes de marcar como paga."];
            }
            if (method is null)
            {
                errors["paymentMethod"] = ["Informe a forma de pagamento."];
            }
        }
        else
        {
            if (update.PaidOn is not null)
            {
                errors["paidOn"] = ["A data só se informa quando a sessão está paga."];
            }
            if (update.PaymentMethod is not null)
            {
                errors["paymentMethod"] = ["A forma de pagamento só se informa quando a sessão está paga."];
            }
        }
        return errors;
    }

    // What the payment becomes: the status asked for (else the current one, pending after a switch to particular), and the
    // date and method asked for (else the current ones while the session stays paid).
    private static (string Status, DateOnly? PaidOn, string? Method) TargetPayment(FinanceUpdate update, Appointment current)
    {
        var switching = update.BillingType is not null && update.BillingType != current.BillingType;
        var currentStatus = switching ? SessionFinance.Pending : current.PaymentStatus ?? SessionFinance.Pending;
        var status = update.PaymentStatus ?? currentStatus;
        if (status != SessionFinance.Paid)
        {
            return (status, null, null);
        }
        var wasPaid = currentStatus == SessionFinance.Paid;
        return (status, update.PaidOn ?? (wasPaid ? current.PaidOn : null), update.PaymentMethod ?? (wasPaid ? current.PaymentMethod : null));
    }

    private static bool ApplyPayment(AnamnysDbContext db, Appointment appointment, FinanceUpdate update, DateTimeOffset now)
    {
        var (status, paidOn, method) = TargetPayment(update with { BillingType = null }, appointment);
        if (status == appointment.PaymentStatus && paidOn == appointment.PaidOn && method == appointment.PaymentMethod)
        {
            return false;
        }
        var detail = status == SessionFinance.Paid ? $"{method} {paidOn!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}" : null;
        AppointmentHistoryLog.AddFinance(db, appointment, AppointmentHistoryLog.PaymentChanged,
            appointment.PriceCentsSnapshot, appointment.PriceCentsSnapshot, appointment.PaymentStatus, status, detail, now);
        appointment.PaymentStatus = status;
        appointment.PaidOn = paidOn;
        appointment.PaymentMethod = method;
        return true;
    }

    private static Task<PatientFinanceRow> PatientFinanceAsync(AnamnysDbContext db, Guid providerId, Guid patientId, CancellationToken ct) =>
        db.Patients.AsNoTracking()
            .Where(p => p.Id == patientId && p.ProviderId == providerId)
            .Select(p => new PatientFinanceRow(p.ArchivedAt, p.SessionPriceCents, p.DiscardedAt))
            .SingleAsync(ct);

    private static Task<int?> ProviderDefaultAsync(AnamnysDbContext db, Guid providerId, CancellationToken ct) =>
        db.Providers.AsNoTracking().Where(p => p.Id == providerId).Select(p => p.DefaultSessionPriceCents).SingleAsync(ct);

    // A plan of the patient with no end date, or ending on or after the appointment's local date.
    private static Task<bool> HasActivePlanAsync(AnamnysDbContext db, Appointment appointment, CancellationToken ct)
    {
        var date = AvailabilityTime.LocalDate(appointment.StartsAt, AvailabilityTime.Provider);
        return db.PatientPlans.AsNoTracking().AnyAsync(
            p => p.ProviderId == appointment.ProviderId && p.PatientId == appointment.PatientId && (p.ValidUntil == null || p.ValidUntil >= date), ct);
    }

    private sealed record PatientFinanceRow(DateTimeOffset? ArchivedAt, int? SessionPriceCents, DateTimeOffset? DiscardedAt);
}
