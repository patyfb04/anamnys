using Anamnys.Server.Data;
using Anamnys.Server.Data.Entities;
using Anamnys.Server.LiveSession;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Server.SpeechMarkers;

// Reads of the speech markers (design/specs/2026-12-04-speech-markers-design.md §6), always scoped to the provider. The baseline
// is computed on read, so it corrects itself when an earlier note goes: the mean of the 5 most recent earlier rows of the same
// patient, place and kind (and threshold for the pause kinds; for the rate kinds, a whole-session rate only against whole-session
// rates and a patient rate only against patient rates), MeasuredAt before the row's; null with fewer than 3.
public static class SpeechMarkerQueries
{
    public const int BaselineSessions = 5;
    public const int MinBaselineSessions = 3;
    // Within ±10 % of the baseline the direction is "same".
    public const decimal SameBand = 0.10m;

    public const string ReasonDictation = "dictation";
    public const string ReasonTooShort = SpeechMarkerService.TooShortCode;
    public const string ReasonNone = "none";

    // Null when the note is not the provider's.
    public static async Task<NoteSpeechMarkers?> ForNoteAsync(AnamnysDbContext db, Guid providerId, Guid noteId, CancellationToken ct)
    {
        var note = await db.Notes.AsNoTracking()
            .Where(n => n.Id == noteId && n.ProviderId == providerId)
            .Select(n => new { n.PatientId })
            .SingleOrDefaultAsync(ct);
        if (note is null)
        {
            return null;
        }
        var rows = await db.SpeechMarkers.AsNoTracking()
            .Where(m => m.NoteId == noteId && m.ProviderId == providerId)
            .ToListAsync(ct);
        if (rows.Count == 0)
        {
            return new NoteSpeechMarkers([], await ReasonAsync(db, providerId, noteId, ct));
        }
        var history = await HistoryAsync(db, providerId, note.PatientId, rows.Select(r => r.Place).Distinct().ToList(), ct);
        var items = SpeechMarkerKinds.All
            .Select(kind => rows.SingleOrDefault(r => r.Kind == kind))
            .OfType<SpeechMarker>()
            .Select(r => new NoteSpeechMarker(r.Kind, r.Value, r.Attribution, r.PauseThresholdSeconds, Baseline(r, history)))
            .ToList();
        return new NoteSpeechMarkers(items, null);
    }

    // The series of one kind for the patient's chart, oldest first; null when the patient is not the provider's (or discarded).
    public static async Task<SpeechSeries?> ForPatientAsync(
        AnamnysDbContext db, Guid providerId, Guid patientId, string kind, CancellationToken ct)
    {
        if (!await db.Patients.AsNoTracking().AnyAsync(p => p.Id == patientId && p.ProviderId == providerId && p.DiscardedAt == null, ct))
        {
            return null;
        }
        var points = await db.SpeechMarkers.AsNoTracking()
            .Where(m => m.ProviderId == providerId && m.PatientId == patientId && m.Kind == kind)
            .OrderBy(m => m.MeasuredAt).ThenBy(m => m.Id)
            .Select(m => new SpeechSeriesPoint(m.NoteId, m.MeasuredAt, m.Value, m.Place, m.Attribution))
            .ToListAsync(ct);
        return new SpeechSeries(points);
    }

    // The case analysis section: per kind, the patient's last row with its baseline and direction. The caller checked the patient.
    public static async Task<IReadOnlyList<CaseSpeechMarker>> CaseSectionAsync(
        AnamnysDbContext db, Guid providerId, Guid patientId, CancellationToken ct)
    {
        var history = await HistoryAsync(db, providerId, patientId, null, ct);
        return SpeechMarkerKinds.All
            .Select(kind => history.Where(r => r.Kind == kind).OrderByDescending(r => r.MeasuredAt).ThenByDescending(r => r.Id).FirstOrDefault())
            .OfType<SpeechMarker>()
            .Select(r =>
            {
                var baseline = Baseline(r, history);
                return new CaseSpeechMarker(r.Kind, r.NoteId, r.MeasuredAt, r.Value, r.Place, r.Attribution, r.PauseThresholdSeconds,
                    baseline, baseline is null ? null : Direction(r.Value, baseline.Mean));
            })
            .ToList();
    }

    // up | down | same (within ±10 % of the mean; a zero mean is "same" only for a zero value).
    public static string Direction(decimal value, decimal mean)
    {
        var band = Math.Abs(mean) * SameBand;
        return value > mean + band ? "up" : value < mean - band ? "down" : "same";
    }

    internal static SpeechBaseline? Baseline(SpeechMarker row, IReadOnlyList<SpeechMarker> history)
    {
        var earlier = history
            .Where(h => h.Kind == row.Kind && h.Place == row.Place && h.NoteId != row.NoteId && h.MeasuredAt < row.MeasuredAt)
            .Where(h => !SpeechMarkerKinds.IsPause(row.Kind) || h.PauseThresholdSeconds == row.PauseThresholdSeconds)
            .Where(h => !SpeechMarkerKinds.IsRate(row.Kind)
                || (h.Attribution == SpeechAttribution.None) == (row.Attribution == SpeechAttribution.None))
            .OrderByDescending(h => h.MeasuredAt).ThenByDescending(h => h.Id)
            .Take(BaselineSessions)
            .ToList();
        return earlier.Count < MinBaselineSessions
            ? null
            : new SpeechBaseline(Math.Round(earlier.Average(h => h.Value), 3), earlier.Count);
    }

    private static Task<List<SpeechMarker>> HistoryAsync(
        AnamnysDbContext db, Guid providerId, Guid patientId, IReadOnlyList<string>? places, CancellationToken ct)
    {
        var rows = db.SpeechMarkers.AsNoTracking().Where(m => m.ProviderId == providerId && m.PatientId == patientId);
        if (places is not null)
        {
            rows = rows.Where(m => places.Contains(m.Place));
        }
        return rows.ToListAsync(ct);
    }

    // Why a note has no markers: a dictation recording, a session recording measured as too short, otherwise none.
    private static async Task<string> ReasonAsync(AnamnysDbContext db, Guid providerId, Guid noteId, CancellationToken ct)
    {
        if (await db.AudioDestructionLogs.AsNoTracking()
                .AnyAsync(l => l.NoteId == noteId && l.ProviderId == providerId && l.RecordingMode == LiveRecordings.DictationMode, ct))
        {
            return ReasonDictation;
        }
        var measured = await db.AuditEntries.AsNoTracking()
            .Where(a => a.NoteId == noteId && a.Action == SpeechMarkerService.MeasuredAction)
            .OrderByDescending(a => a.At)
            .Select(a => a.NewValue)
            .FirstOrDefaultAsync(ct);
        return measured == SpeechMarkerService.TooShortCode ? ReasonTooShort : ReasonNone;
    }
}
