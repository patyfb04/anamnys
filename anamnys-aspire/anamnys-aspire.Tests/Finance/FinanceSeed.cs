using Anamnys.Tests.Tiss;

namespace Anamnys.Tests.Finance;

// Sessions written directly with their finance columns, for the month view, the CSV and the bulk change.
internal static class FinanceSeed
{
    // A local wall-clock time in São Paulo (UTC-3 all year since 2019) as an instant.
    public static DateTimeOffset Local(int year, int month, int day, int hour = 10, int minute = 0) =>
        new(year, month, day, hour, minute, 0, TimeSpan.FromHours(-3));

    public static async Task<Guid> AddSessionAsync(
        TissScene s, Guid provider, Guid patient, DateTimeOffset startsAt, string status = "attended", string? billingType = "particular",
        int? priceCents = 15000, string? paymentStatus = "pending", DateOnly? paidOn = null, string? method = null, bool chargeNoShow = false,
        CancellationToken ct = default)
    {
        var id = await s.Db.AddAppointmentAsync(provider, patient, startsAt, status, ct);
        await s.Db.ExecuteAsync(
            """
            UPDATE "Appointments" SET "BillingType" = @type, "PriceCentsSnapshot" = @price, "PaymentStatus" = @pay, "PaidOn" = @paidOn,
                   "PaymentMethod" = @method, "ChargeNoShow" = @charge
             WHERE "Id" = @id
            """, ct,
            ("id", id), ("type", (object?)billingType ?? DBNull.Value), ("price", (object?)priceCents ?? DBNull.Value),
            ("pay", (object?)paymentStatus ?? DBNull.Value), ("paidOn", (object?)paidOn ?? DBNull.Value),
            ("method", (object?)method ?? DBNull.Value), ("charge", chargeNoShow));
        return id;
    }
}
