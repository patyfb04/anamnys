namespace Anamnys.Server.Finance;

// design/specs/2026-12-15-session-finance-design.md §3. Each request validates itself; the rules that need the appointment
// live in FinanceService.

public static class FinanceRules
{
    // R$ 100.000,00 a session: far above any real fee, low enough that sums of cents never overflow.
    public const int MaxPriceCents = 10_000_000;

    public static readonly DateOnly EarliestPaidOn = new(2000, 1, 1);

    // A payment date: not before 2000-01-01, not after tomorrow (a day of slack for the clock); null when fine.
    internal static string? PaidOnError(DateOnly paidOn, DateOnly today) =>
        paidOn < EarliestPaidOn || paidOn > today.AddDays(1) ? "Informe uma data de pagamento entre 01/01/2000 e amanhã." : null;

    // A receipt date: not before the payment (or 2000-01-01 when it is not known), not after tomorrow; null when fine.
    internal static string? ReceiptDateError(DateOnly issuedOn, DateOnly? paidOn, DateOnly today) =>
        issuedOn < (paidOn ?? EarliestPaidOn) || issuedOn > today.AddDays(1) ? "Informe uma data entre a do pagamento e amanhã." : null;

    internal static void ValidatePrice(Dictionary<string, string[]> errors, string key, int? priceCents)
    {
        if (priceCents is < 0 or > MaxPriceCents)
        {
            errors[key] = ["Informe um valor entre R$ 0,00 e R$ 100.000,00."];
        }
    }
}

public sealed record SessionPriceRequest(int? PriceCents)
{
    public Dictionary<string, string[]> Validate()
    {
        var errors = new Dictionary<string, string[]>();
        FinanceRules.ValidatePrice(errors, "priceCents", PriceCents);
        return errors;
    }
}

public sealed record SessionPriceResponse(int? PriceCents);

public sealed record ChargeNoShowRequest(bool? Charge)
{
    public Dictionary<string, string[]> Validate()
    {
        var errors = new Dictionary<string, string[]>();
        if (Charge is null)
        {
            errors["charge"] = ["Informe se a falta será cobrada."];
        }
        return errors;
    }
}

// One session's finance change; a null field is left as it is.
public sealed record FinanceUpdate(string? BillingType, int? PriceCents, string? PaymentStatus, DateOnly? PaidOn, string? PaymentMethod);

// The finance columns of one appointment as the API shows them; GuideStatus only for a convenio session with a guide.
public sealed record AppointmentFinance(
    Guid AppointmentId,
    string? BillingType,
    int? PriceCents,
    string? PaymentStatus,
    DateOnly? PaidOn,
    string? PaymentMethod,
    bool ChargeNoShow,
    string? GuideStatus,
    Guid? GuideId = null,
    DateOnly? ReceiptIssuedOn = null);

public enum FinanceOutcome { Ok, NotFound, NotBillable, Archived, Invalid }

public sealed record FinanceResult(
    FinanceOutcome Outcome, AppointmentFinance? Finance = null, IReadOnlyDictionary<string, string[]>? Errors = null)
{
    public static FinanceResult Ok(AppointmentFinance finance) => new(FinanceOutcome.Ok, finance);

    public static FinanceResult NotFound() => new(FinanceOutcome.NotFound);

    public static FinanceResult NotBillable() => new(FinanceOutcome.NotBillable);

    public static FinanceResult Archived() => new(FinanceOutcome.Archived);

    public static FinanceResult Invalid(IReadOnlyDictionary<string, string[]> errors) => new(FinanceOutcome.Invalid, Errors: errors);
}

// Bulk "Marcar como pagas": one date and method for every session.
public sealed record MarkPaidRequest(Guid[]? AppointmentIds, DateOnly? PaidOn, string? PaymentMethod)
{
    public const int MaxIds = 500;

    // today: the practice zone's current date.
    public Dictionary<string, string[]> Validate(DateOnly today)
    {
        var errors = new Dictionary<string, string[]>();
        if (AppointmentIds is null or { Length: 0 })
        {
            errors["appointmentIds"] = ["Escolha ao menos uma sessão."];
        }
        else if (AppointmentIds.Length > MaxIds)
        {
            errors["appointmentIds"] = [$"Escolha no máximo {MaxIds} sessões por vez."];
        }
        if (PaidOn is null)
        {
            errors["paidOn"] = ["Informe a data do pagamento."];
        }
        else if (FinanceRules.PaidOnError(PaidOn.Value, today) is { } paidOnError)
        {
            errors["paidOn"] = [paidOnError];
        }
        if (PaymentMethod is null)
        {
            errors["paymentMethod"] = ["Informe a forma de pagamento."];
        }
        else if (!SessionFinance.PaymentMethods.Contains(PaymentMethod))
        {
            errors["paymentMethod"] = ["Escolha Pix, dinheiro, cartão ou transferência."];
        }
        return errors;
    }
}

public sealed record MarkPaidResponse(int Updated);

public sealed record MarkPaidResult(int Updated, IReadOnlyList<Guid> BadIds);

// GET /finance: the month's totals, plus ALL the particular sessions still to receive (any date) grouped by patient, and ALL the
// open convenio sessions (any date). PendingCents and the convenio open figures count only the sessions dated in the month;
// PendingAllCents counts every pending session.
public sealed record FinanceMonth(
    string Month, FinanceTotals Totals, IReadOnlyList<PendingPatient> Pending, IReadOnlyList<ConvenioOpenSession> ConvenioOpen);

public sealed record FinanceTotals(long ReceivedCents, long PendingCents, long PendingAllCents, int ConvenioOpenCount, long ConvenioOpenCents);

// Archived: the patient is archived, so the sessions are listed but cannot be changed (the bulk action would be refused).
public sealed record PendingPatient(Guid PatientId, string PatientName, long TotalCents, IReadOnlyList<PendingSession> Sessions, bool Archived);

// PriceCents is null for a session "sem valor": listed, but out of the totals.
public sealed record PendingSession(Guid AppointmentId, DateTimeOffset StartsAt, int? PriceCents, bool IsNoShow);

public sealed record ConvenioOpenSession(
    Guid AppointmentId, Guid PatientId, string PatientName, DateTimeOffset StartsAt, Guid? GuideId, string? GuideStatus, long? ValueCents);

// GET /finance/settled: the particular sessions paid in the month (by payment date; TotalCents equals Totals.ReceivedCents) or
// exempt in the month (by session date; PaidOn and PaymentMethod null, TotalCents the reference value).
public sealed record FinanceSettled(string Month, string Status, long TotalCents, IReadOnlyList<SettledSession> Sessions);

public sealed record SettledSession(
    Guid AppointmentId, Guid PatientId, string PatientName, DateTimeOffset StartsAt, int? PriceCents, DateOnly? PaidOn, string? PaymentMethod,
    bool Archived);

// F-69 (design/specs/2026-12-17-session-receipts-design.md §3): the day the Receita Saúde receipt was issued; null clears it.
public sealed record ReceiptRequest(DateOnly? IssuedOn);

// Bulk "Marcar como emitidos": one date for every session.
public sealed record MarkReceiptsRequest(Guid[]? AppointmentIds, DateOnly? IssuedOn)
{
    public Dictionary<string, string[]> Validate(DateOnly today)
    {
        var errors = new Dictionary<string, string[]>();
        if (AppointmentIds is null or { Length: 0 })
        {
            errors["appointmentIds"] = ["Escolha ao menos uma sessão."];
        }
        else if (AppointmentIds.Length > MarkPaidRequest.MaxIds)
        {
            errors["appointmentIds"] = [$"Escolha no máximo {MarkPaidRequest.MaxIds} sessões por vez."];
        }
        if (IssuedOn is null)
        {
            errors["issuedOn"] = ["Informe a data de emissão do recibo."];
        }
        else if (FinanceRules.ReceiptDateError(IssuedOn.Value, null, today) is { } issuedOnError)
        {
            errors["issuedOn"] = [issuedOnError];
        }
        return errors;
    }
}

public sealed record MarkReceiptsResponse(int Updated);

// GET /finance/receipts (F-69, design/specs/2026-12-17-session-receipts-design.md §3): every paid particular session still without
// a Receita Saúde receipt, oldest payment first. The CPFs are bare digits; archived patients are listed, flagged.
public sealed record ReceiptList(int Total, IReadOnlyList<ReceiptSession> Sessions);

public sealed record ReceiptSession(
    Guid AppointmentId, Guid PatientId, string PatientName, DateTimeOffset StartsAt, int? PriceCents, DateOnly PaidOn, string? PaymentMethod,
    string? PatientCpf, string? PayerName, string? PayerCpf, bool Archived);

// GET /patients/{patientId}/finance/paid: the patient's paid particular sessions of the last N months (by payment date), newest first.
public sealed record PatientPaid(bool Archived, IReadOnlyList<PatientPaidSession> Sessions);

public sealed record PatientPaidSession(
    Guid AppointmentId, DateTimeOffset StartsAt, int? PriceCents, DateOnly PaidOn, string? PaymentMethod, DateOnly? ReceiptIssuedOn);

// POST /finance/comprovante and /finance/comprovante/email: 1 to 100 sessions of one patient, all particular and paid.
public sealed record ComprovanteRequest(Guid[]? AppointmentIds)
{
    public const int MaxIds = 100;

    public Dictionary<string, string[]> Validate()
    {
        var errors = new Dictionary<string, string[]>();
        if (AppointmentIds is null or { Length: 0 })
        {
            errors["appointmentIds"] = ["Escolha ao menos uma sessão."];
        }
        else if (AppointmentIds.Length > MaxIds)
        {
            errors["appointmentIds"] = [$"Escolha no máximo {MaxIds} sessões por vez."];
        }
        return errors;
    }
}
