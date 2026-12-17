using Anamnys.Server.Appointments;
using Anamnys.Server.Availability;
using Anamnys.Server.Data.Entities;

namespace Anamnys.Server.Finance;

// The pure rules of F-72 (design/specs/2026-12-15-session-finance-design.md §2): which appointments are billable sessions,
// how the finance columns are filled the first time one becomes billable, and which TISS guide belongs to a convenio session.
public static class SessionFinance
{
    public const string Particular = "particular";
    public const string Convenio = "convenio";
    public const string Pending = "pending";
    public const string Paid = "paid";
    public const string Exempt = "exempt";

    public static readonly string[] BillingTypes = [Particular, Convenio];
    public static readonly string[] PaymentStatuses = [Pending, Paid, Exempt];
    public static readonly string[] PaymentMethods = ["pix", "cash", "card", "transfer"];

    // Attended, or a no-show the provider chose to charge (only ever a particular session).
    public static bool IsBillable(Appointment a) =>
        a.Status == AppointmentStatus.Attended
        || (a.Status == AppointmentStatus.NoShow && a.ChargeNoShow && a.BillingType == Particular);

    // Sets BillingType, PriceCentsSnapshot and PaymentStatus the first time an appointment becomes billable, and only while
    // BillingType is still null. A no-show is always particular: insurers do not pay it.
    public static void FillOnEntry(Appointment a, int? patientPriceCents, int? providerDefaultCents, bool hasActivePlan)
    {
        if (a.BillingType is not null)
        {
            return;
        }
        if (hasActivePlan && a.Status != AppointmentStatus.NoShow)
        {
            a.BillingType = Convenio;
            a.PriceCentsSnapshot = null;
            a.PaymentStatus = null;
            return;
        }
        FillParticular(a, patientPriceCents, providerDefaultCents);
    }

    // Particular: the patient's price, else the provider's default, else none ("sem valor"); payment pending.
    public static void FillParticular(Appointment a, int? patientPriceCents, int? providerDefaultCents)
    {
        a.BillingType = Particular;
        a.PriceCentsSnapshot = patientPriceCents ?? providerDefaultCents;
        a.PaymentStatus = Pending;
        a.PaidOn = null;
        a.PaymentMethod = null;
    }

    // The guide with the appointment's session id; failing that, the one whose service date is the appointment's local date and
    // that is not tied to a session (a guide of another session is never borrowed).
    // Only guides of the appointment's own provider and patient are considered.
    public static TissGuide? MatchGuide(Appointment a, IReadOnlyList<TissGuide> patientGuides, TimeZoneInfo zone)
    {
        var guides = patientGuides.Where(g => g.ProviderId == a.ProviderId && g.PatientId == a.PatientId).ToList();
        if (a.SessionId is { } sessionId
            && guides.Where(g => g.SessionId == sessionId).OrderBy(g => g.CreatedAt).ThenBy(g => g.Id).FirstOrDefault() is { } bySession)
        {
            return bySession;
        }
        var date = AvailabilityTime.LocalDate(a.StartsAt, zone);
        return guides.Where(g => g.SessionId is null && g.ServiceDate == date).OrderBy(g => g.CreatedAt).ThenBy(g => g.Id).FirstOrDefault();
    }

    // UnitValue × Quantity in cents; null while the guide has no unit value.
    // A long: TISS allows a unit value up to 99.999.999,99 and a quantity up to 99, past what an int of cents holds.
    public static long? GuideCents(TissGuide g) =>
        g.UnitValue is { } unit ? (long)Math.Round(unit * g.Quantity * 100m, MidpointRounding.AwayFromZero) : null;
}
