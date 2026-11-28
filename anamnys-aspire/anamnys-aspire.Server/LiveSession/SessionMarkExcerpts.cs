using Anamnys.Server.Data;
using Anamnys.Server.Data.Entities;
using Anamnys.Server.Pseudonymization;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Server.LiveSession;

// After the stored transcript is written and before structuring (design/specs/2026-11-27-instrumented-room-design.md
// §3): each mark of the note gets a `transcript` reference to the passage around it, or none (silence). A run again for
// the note replaces the marks' earlier references. Best effort: a failure leaves the transcript as it is and is logged
// with ids, counts and the exception type only.
public static class SessionMarkExcerpts
{
    public static async Task ResolveAsync(
        AnamnysDbContext db, Guid noteId, Guid providerId, IReadOnlyList<TranscriptSegment> segments,
        IReadOnlyList<TextReplacement> replacements, string storedText, ILogger logger, CancellationToken ct)
    {
        try
        {
            // Dictation and sessions nobody marked: no transaction at all.
            if (!await db.SessionMarks.AnyAsync(m => m.NoteId == noteId && m.ProviderId == providerId, ct))
            {
                return;
            }
            var resolved = 0;
            var total = 0;
            var strategy = db.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                var marks = await db.SessionMarks
                    .Where(m => m.NoteId == noteId && m.ProviderId == providerId)
                    .ToListAsync(ct);
                total = marks.Count;
                resolved = 0;
                if (marks.Count == 0)
                {
                    return;
                }
                var note = await db.Notes.AsNoTracking()
                    .Where(n => n.Id == noteId && n.ProviderId == providerId)
                    .Select(n => new { n.SessionId, n.CreatedAt })
                    .SingleAsync(ct);
                var session = note.SessionId is { } sessionId
                    ? await db.Sessions.AsNoTracking().Where(s => s.Id == sessionId && s.ProviderId == providerId)
                        .Select(s => new { s.ActualStart, s.ScheduledStart }).SingleOrDefaultAsync(ct)
                    : null;
                // Chapter 25 §2: the session's start, else the note's creation.
                var datedAt = session?.ActualStart ?? session?.ScheduledStart ?? note.CreatedAt;

                var earlier = marks.Select(m => m.ExcerptRefId).OfType<Guid>().ToList();
                foreach (var mark in marks)
                {
                    mark.ExcerptRefId = null;
                    if (MarkResolver.Resolve(mark.AtMs, segments, replacements, storedText) is not { } passage)
                    {
                        continue;
                    }
                    var reference = new ExcerptRef
                    {
                        Id = Guid.NewGuid(),
                        // The foreign key does not enforce the provider: the reference is the mark's provider's.
                        ProviderId = mark.ProviderId,
                        SourceType = "transcript",
                        SourceId = noteId,
                        Kind = "exact",
                        OffsetStart = passage.Start,
                        OffsetEnd = passage.End,
                        Quote = passage.Quote,
                        DatedAt = datedAt,
                    };
                    db.ExcerptRefs.Add(reference);
                    mark.ExcerptRefId = reference.Id;
                    resolved++;
                }
                // The marks first: their earlier references go only once nothing points at them.
                await db.SaveChangesAsync(ct);
                if (earlier.Count > 0)
                {
                    await db.ExcerptRefs
                        .Where(r => earlier.Contains(r.Id) && r.ProviderId == providerId && r.SourceType == "transcript" && r.SourceId == noteId)
                        .ExecuteDeleteAsync(ct);
                }
                await tx.CommitAsync(ct);
            });
            if (total > 0)
            {
                logger.LogInformation("Resolved {Resolved} of {Total} session marks for note {NoteId}", resolved, total, noteId);
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            logger.LogError("Session mark resolution failed for note {NoteId}: {ExceptionType}", noteId, e.GetType().Name);
        }
    }
}
