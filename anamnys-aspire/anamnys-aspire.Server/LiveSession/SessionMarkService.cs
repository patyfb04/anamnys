using Anamnys.Server.Data;
using Anamnys.Server.Data.Entities;
using Anamnys.Server.Notes;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Server.LiveSession;

public sealed record SessionMarkExcerptView(Guid Id, string? Quote);

public sealed record SessionMarkView(Guid Id, int AtMs, string? Label, SessionMarkExcerptView? Excerpt);

public enum MarkEditOutcome { Ok, NotFound, NoteSigned, InvalidLabel }

// Marked moments (design/specs/2026-11-27-instrumented-room-design.md §3). A mark taken during the recording lives in
// the recording's buffer; it is written with its note at finalize, and from then on listed and edited through the
// provider endpoints. Audit rows carry the note and the mark ids only, never the label.
public static class SessionMarkService
{
    public const string CreatedAction = "session_mark_created";
    public const string RemovedAction = "session_mark_removed";
    public const string RelabelledAction = "session_mark_relabelled";
    public const string AuditField = "session_mark";

    public static MarkAck Take(RecordingBuffers buffers, Guid providerId, Guid recordingId, string? label, DateTimeOffset now)
    {
        var result = buffers.AddMark(recordingId, providerId, label, now);
        return new MarkAck(result.Status switch
        {
            MarkStatus.Ok => "ok",
            MarkStatus.NotFound => "not_found",
            MarkStatus.InvalidLabel => "invalid_label",
            MarkStatus.TooManyMarks => "too_many_marks",
            _ => "not_recording",
        }, result.MarkId, result.AtMs);
    }

    public static MarkAck Relabel(
        RecordingBuffers buffers, Guid providerId, Guid recordingId, Guid markId, string? label, DateTimeOffset now)
    {
        var result = buffers.RelabelMark(recordingId, providerId, markId, label, now);
        return new MarkAck(result.Status switch
        {
            MarkStatus.Ok => "ok",
            MarkStatus.NotFound => "not_found",
            MarkStatus.InvalidLabel => "invalid_label",
            _ => "not_recording",
        }, result.MarkId, result.AtMs);
    }

    // Adds the marks of a finalized recording and their audit rows to the context; the caller saves, inside the
    // transaction that created the note.
    public static void Persist(
        AnamnysDbContext db, Guid noteId, Guid providerId, Guid recordingId, IReadOnlyList<PendingMark> marks, DateTimeOffset now)
    {
        foreach (var mark in marks)
        {
            db.SessionMarks.Add(new SessionMark
            {
                Id = mark.Id, ProviderId = providerId, NoteId = noteId, RecordingId = recordingId, AtMs = mark.AtMs,
                Label = mark.Label, CreatedAt = mark.CreatedAt,
            });
            NoteAudit.Add(db, noteId, providerId, CreatedAction, AuditField, null, mark.Id.ToString(), now);
        }
    }

    // Null when the note is not the provider's.
    public static async Task<IReadOnlyList<SessionMarkView>?> ListAsync(
        AnamnysDbContext db, Guid providerId, Guid noteId, CancellationToken ct)
    {
        if (!await db.Notes.AsNoTracking().AnyAsync(n => n.Id == noteId && n.ProviderId == providerId, ct))
        {
            return null;
        }
        var rows = await (
            from m in db.SessionMarks.AsNoTracking()
            join r in db.ExcerptRefs.AsNoTracking().Where(x => x.ProviderId == providerId) on m.ExcerptRefId equals r.Id into refs
            from r in refs.DefaultIfEmpty()
            where m.NoteId == noteId && m.ProviderId == providerId
            orderby m.AtMs, m.CreatedAt
            select new { m.Id, m.AtMs, m.Label, RefId = (Guid?)r.Id, r.Quote })
            .ToListAsync(ct);
        return rows.Select(x => new SessionMarkView(
            x.Id, x.AtMs, x.Label, x.RefId is { } refId ? new SessionMarkExcerptView(refId, x.Quote) : null)).ToList();
    }

    public static Task<MarkEditOutcome> RelabelAsync(
        AnamnysDbContext db, Guid providerId, Guid noteId, Guid markId, string? label, DateTimeOffset now, CancellationToken ct) =>
        EditAsync(db, providerId, noteId, markId, async mark =>
        {
            if (!SessionMarkRules.TryNormalizeLabel(label, out var normalized))
            {
                return MarkEditOutcome.InvalidLabel;
            }
            mark.Label = normalized;
            NoteAudit.Add(db, noteId, providerId, RelabelledAction, AuditField, null, markId.ToString(), now);
            await db.SaveChangesAsync(ct);
            return MarkEditOutcome.Ok;
        }, ct);

    // The mark goes; its transcript reference (if any) goes with it, as nothing else points at it.
    public static Task<MarkEditOutcome> RemoveAsync(
        AnamnysDbContext db, Guid providerId, Guid noteId, Guid markId, DateTimeOffset now, CancellationToken ct) =>
        EditAsync(db, providerId, noteId, markId, async mark =>
        {
            db.SessionMarks.Remove(mark);
            NoteAudit.Add(db, noteId, providerId, RemovedAction, AuditField, markId.ToString(), null, now);
            await db.SaveChangesAsync(ct);
            if (mark.ExcerptRefId is { } refId)
            {
                await db.ExcerptRefs
                    .Where(r => r.Id == refId && r.ProviderId == providerId && r.SourceType == "transcript" && r.SourceId == noteId)
                    .ExecuteDeleteAsync(ct);
            }
            return MarkEditOutcome.Ok;
        }, ct);

    // One transaction under the note's lock (patient first, then note, as every note mutation): the note and the mark are
    // read after the wait, so a signature or a delete that committed meanwhile is seen (409 / not found).
    private static async Task<MarkEditOutcome> EditAsync(
        AnamnysDbContext db, Guid providerId, Guid noteId, Guid markId, Func<SessionMark, Task<MarkEditOutcome>> edit,
        CancellationToken ct)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await NoteLocks.LockPatientAsync(db, providerId, noteId, ct);
            await NoteLocks.LockAsync(db, noteId, ct);
            var note = await db.Notes.AsNoTracking()
                .Where(n => n.Id == noteId && n.ProviderId == providerId)
                .Select(n => new { n.SignedAt })
                .SingleOrDefaultAsync(ct);
            var mark = note is null
                ? null
                : await db.SessionMarks.FirstOrDefaultAsync(m => m.Id == markId && m.NoteId == noteId && m.ProviderId == providerId, ct);
            if (mark is null)
            {
                return MarkEditOutcome.NotFound;
            }
            if (note!.SignedAt is not null)
            {
                return MarkEditOutcome.NoteSigned;
            }
            var outcome = await edit(mark);
            if (outcome == MarkEditOutcome.Ok)
            {
                await tx.CommitAsync(ct);
            }
            return outcome;
        });
    }
}
