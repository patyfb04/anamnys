using Anamnys.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Server.AccessLogs;

// The row a route is keyed by, when the handler's own query does not hand the patient back (it is loaded inside a service
// whose signature other callers share). The handler states it with http.ReadOf(subject, id); ReadLogFilter resolves the
// patient after a 2xx only, with one provider-scoped primary-key read.
public enum ReadSubject
{
    Note,
    Document,
    ExternalDocument,
    Intake,
    RecordingConsent,
    Dossier,
    Guide,
    Disclosure,
}

public static class ReadLogTargets
{
    public static Task<Guid?> PatientOfAsync(AnamnysDbContext db, Guid providerId, ReadSubject subject, Guid id, CancellationToken ct) =>
        subject switch
        {
            ReadSubject.Note => db.Notes.AsNoTracking().Where(x => x.Id == id && x.ProviderId == providerId)
                .Select(x => (Guid?)x.PatientId).SingleOrDefaultAsync(ct),
            ReadSubject.Document => db.ClinicalDocuments.AsNoTracking().Where(x => x.Id == id && x.ProviderId == providerId)
                .Select(x => (Guid?)x.PatientId).SingleOrDefaultAsync(ct),
            ReadSubject.ExternalDocument => db.ExternalDocuments.AsNoTracking().Where(x => x.Id == id && x.ProviderId == providerId)
                .Select(x => (Guid?)x.PatientId).SingleOrDefaultAsync(ct),
            ReadSubject.Intake => db.Intakes.AsNoTracking().Where(x => x.Id == id && x.ProviderId == providerId)
                .Select(x => (Guid?)x.PatientId).SingleOrDefaultAsync(ct),
            ReadSubject.RecordingConsent => db.RecordingConsents.AsNoTracking().Where(x => x.Id == id && x.ProviderId == providerId)
                .Select(x => (Guid?)x.PatientId).SingleOrDefaultAsync(ct),
            ReadSubject.Dossier => db.Dossiers.AsNoTracking().Where(x => x.Id == id && x.ProviderId == providerId)
                .Select(x => (Guid?)x.PatientId).SingleOrDefaultAsync(ct),
            ReadSubject.Guide => db.TissGuides.AsNoTracking().Where(x => x.Id == id && x.ProviderId == providerId)
                .Select(x => (Guid?)x.PatientId).SingleOrDefaultAsync(ct),
            ReadSubject.Disclosure => db.DisclosureAuthorizations.AsNoTracking().Where(x => x.Id == id && x.ProviderId == providerId)
                .Select(x => (Guid?)x.PatientId).SingleOrDefaultAsync(ct),
            _ => throw new ArgumentOutOfRangeException(nameof(subject), subject, null),
        };
}
