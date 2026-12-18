namespace Anamnys.Server.Data.Entities;

// One change to an appointment (design/specs/2026-12-06-phi-read-logging-design.md §3, §5), written in the same SaveChanges
// as the change. ActorType: provider | patient | system. Action: created | rescheduled | cancelled | attended | no_show |
// confirmed | series_created | series_split | series_ended | block_cancelled | status_changed | price_changed | payment_changed | billing_type_changed | receipt_issued | receipt_cleared | comprovante_emailed. No free text. AppointmentId has no foreign key:
// the history outlives a deleted occurrence.
public class AppointmentHistoryEntry
{
    public Guid Id { get; set; }
    public Guid ProviderId { get; set; }
    public Guid PatientId { get; set; }
    public Guid? AppointmentId { get; set; }
    public Guid? SeriesId { get; set; }
    public string ActorType { get; set; } = "";
    public string Action { get; set; } = "";
    public DateTimeOffset? FromStartsAt { get; set; }
    public DateTimeOffset? ToStartsAt { get; set; }
    public string? FromStatus { get; set; }
    public string? ToStatus { get; set; }
    // price_changed, payment_changed, billing_type_changed (F-72): the price in cents and the payment status before and after,
    // and a short detail such as "pix 2026-12-15" or "particular→convenio". Never free text.
    public int? FromPriceCents { get; set; }
    public int? ToPriceCents { get; set; }
    public string? FromPayment { get; set; }
    public string? ToPayment { get; set; }
    public string? Detail { get; set; }
    public DateTimeOffset At { get; set; }
}
