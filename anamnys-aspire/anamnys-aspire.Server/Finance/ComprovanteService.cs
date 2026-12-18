using Anamnys.Server.Appointments;
using Anamnys.Server.Availability;
using Anamnys.Server.Data;
using Anamnys.Server.Email;
using Anamnys.Server.Profile;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Server.Finance;

public enum ComprovanteOutcome { Ok, Invalid, NoEmail, EmailFailed, Archived }

public sealed record ComprovanteResult(
    ComprovanteOutcome Outcome, byte[]? Pdf = null, string? FileName = null, Guid? PatientId = null,
    IReadOnlyDictionary<string, string[]>? Errors = null);

// design/specs/2026-12-17-session-receipts-design.md §2: builds the comprovante of 1 to 100 paid particular sessions of one patient
// (all of them the provider's; anything else is a 400) and e-mails it to the patient's contact address.
public static class ComprovanteService
{
    public const string EmailSubject = "Comprovante de pagamento";

    private const string EmailText =
        "Olá,\n\nSegue em anexo o comprovante de pagamento.\n\nEsta mensagem foi enviada automaticamente; não é necessário respondê-la.";

    private const string EmailHtml =
        "<p>Olá,</p><p>Segue em anexo o comprovante de pagamento.</p><p>Esta mensagem foi enviada automaticamente; não é necessário respondê-la.</p>";

    public static async Task<ComprovanteResult> BuildAsync(
        AnamnysDbContext db, Guid providerId, IReadOnlyCollection<Guid> appointmentIds, DateTimeOffset now, CancellationToken ct) =>
        (await LoadAsync(db, providerId, appointmentIds, now, ct)).Result;

    // Sends the PDF to the patient's ContactEmail, then writes one comprovante_emailed row per session. A failed send writes nothing.
    public static async Task<ComprovanteResult> EmailAsync(
        AnamnysDbContext db, IEmailSender? sender, Guid providerId, IReadOnlyCollection<Guid> appointmentIds, DateTimeOffset now,
        CancellationToken ct)
    {
        var (result, appointments, email, patientName, archived) = await LoadAsync(db, providerId, appointmentIds, now, ct);
        if (result.Outcome != ComprovanteOutcome.Ok)
        {
            return result;
        }
        if (archived)
        {
            return new ComprovanteResult(ComprovanteOutcome.Archived, PatientId: result.PatientId);
        }
        if (string.IsNullOrWhiteSpace(email))
        {
            return new ComprovanteResult(ComprovanteOutcome.NoEmail, PatientId: result.PatientId);
        }
        if (sender is null)
        {
            return new ComprovanteResult(ComprovanteOutcome.EmailFailed, PatientId: result.PatientId);
        }
        try
        {
            await sender.SendAsync(
                new EmailMessage(email.Trim(), patientName, EmailSubject, EmailText, EmailHtml,
                    [new EmailAttachment(result.FileName!, ComprovantePdf.ContentType, result.Pdf!)]),
                ct);
        }
        catch (EmailSendException)
        {
            return new ComprovanteResult(ComprovanteOutcome.EmailFailed, PatientId: result.PatientId);
        }
        foreach (var appointment in appointments!)
        {
            AppointmentHistoryLog.AddFinance(db, appointment, AppointmentHistoryLog.ComprovanteEmailed,
                appointment.PriceCentsSnapshot, appointment.PriceCentsSnapshot, appointment.PaymentStatus, appointment.PaymentStatus, null, now);
        }
        await db.SaveChangesAsync(ct);
        return new ComprovanteResult(ComprovanteOutcome.Ok, PatientId: result.PatientId);
    }

    private sealed record Loaded(
        ComprovanteResult Result, IReadOnlyList<Data.Entities.Appointment>? Appointments = null, string? Email = null, string PatientName = "", bool Archived = false)
    {
        public void Deconstruct(out ComprovanteResult result, out IReadOnlyList<Data.Entities.Appointment>? appointments, out string? email, out string patientName, out bool archived) =>
            (result, appointments, email, patientName, archived) = (Result, Appointments, Email, PatientName, Archived);
    }

    private static ComprovanteResult Invalid(string key, params string[] messages) =>
        new(ComprovanteOutcome.Invalid, Errors: new Dictionary<string, string[]> { [key] = messages });

    private static async Task<Loaded> LoadAsync(
        AnamnysDbContext db, Guid providerId, IReadOnlyCollection<Guid> appointmentIds, DateTimeOffset now, CancellationToken ct)
    {
        var ids = appointmentIds.Distinct().ToList();
        var appointments = await db.Appointments.Where(a => a.ProviderId == providerId && ids.Contains(a.Id)).ToListAsync(ct);
        var bad = ids.Where(id => appointments.All(a => a.Id != id)
            || !IsEligible(appointments.Single(a => a.Id == id))).ToList();
        var patientIds = appointments.Select(a => a.PatientId).Distinct().ToList();
        var patients = await db.Patients.AsNoTracking()
            .Where(p => p.ProviderId == providerId && p.DiscardedAt == null && patientIds.Contains(p.Id)).ToListAsync(ct);
        bad.AddRange(appointments.Where(a => IsEligible(a) && patients.All(p => p.Id != a.PatientId)).Select(a => a.Id));
        if (bad.Count > 0)
        {
            return new Loaded(Invalid("appointmentIds", [.. bad.Distinct().Select(id => id.ToString())]));
        }
        if (patientIds.Count != 1)
        {
            return new Loaded(Invalid("appointmentIds", "Escolha sessões de um único paciente."));
        }

        var patient = patients.Single();
        var provider = await db.Providers.AsNoTracking().SingleAsync(p => p.Id == providerId, ct);
        var zone = AvailabilityTime.Provider;
        var ordered = appointments.OrderBy(a => a.StartsAt).ThenBy(a => a.Id).ToList();
        var hasPayer = patient.PayerName is not null && patient.PayerCpf is not null;
        var patientName = $"{patient.FirstName} {patient.LastName}".Trim();
        var model = new ComprovanteModel(
            provider.Name,
            ProfessionalCouncil.Registration(provider) is { } registration ? ProfessionalCouncil.Display(registration) : null,
            patientName, patient.Cpf, hasPayer ? patient.PayerName : null, hasPayer ? patient.PayerCpf : null,
            [.. ordered.Select(a => new ComprovanteLine(AvailabilityTime.LocalDate(a.StartsAt, zone), a.PriceCentsSnapshot, a.PaymentMethod, a.PaidOn!.Value))],
            provider.PracticeCity ?? "", AvailabilityTime.LocalDate(now, zone));
        var result = new ComprovanteResult(ComprovanteOutcome.Ok, ComprovantePdf.Render(model), model.FileName, patient.Id);
        return new Loaded(result, ordered, patient.ContactEmail, patientName, patient.ArchivedAt is not null);
    }

    private static bool IsEligible(Data.Entities.Appointment a) =>
        a.BillingType == SessionFinance.Particular && a.PaymentStatus == SessionFinance.Paid && a.PaidOn is not null;
}
