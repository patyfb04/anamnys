using Anamnys.Server.Data;
using Anamnys.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Anamnys.Server.Tiss;

// The draft guide of a signed note (design/specs/2026-11-28-tiss-guides-design.md §3 "Draft guides"). Runs right after the
// signing transaction committed, in a transaction of its own: if the patient has a primary plan at an active insurer, a
// draft guide gets the service date and duration of the session, the suggested procedure and the price valid on that date.
// One guide per note (also enforced by TissGuides_NoteId_key), so running it again creates nothing. It never throws: a
// failure is logged with ids and the error type only (an exception message can carry row values) and the note stays signed.
public static class GuideDrafts
{
    // The signing hook: never throws, a failure is logged and the note stays signed.
    public static async Task<Guid?> CreateForNoteAsync(
        AnamnysDbContext db, Guid providerId, Guid noteId, DateTimeOffset now, ILogger logger, CancellationToken ct)
    {
        try
        {
            return await TryCreateForNoteAsync(db, providerId, noteId, now, logger, ct);
        }
        catch (Exception e)
        {
            db.ChangeTracker.Clear();
            logger.LogWarning("TISS draft guide not created for note {NoteId}: {ErrorType} {SqlState}",
                noteId, e.GetType().Name, (e.InnerException as PostgresException ?? e as PostgresException)?.SqlState);
            return null;
        }
    }

    // The same without swallowing: null only when there is nothing to create (exists, no plan, ...); a failure throws.
    public static async Task<Guid?> TryCreateForNoteAsync(
        AnamnysDbContext db, Guid providerId, Guid noteId, DateTimeOffset now, ILogger logger, CancellationToken ct)
    {
        Guid? created = null;
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            created = null;
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Serialises this provider's guide numbering (and a concurrent second run for the same note).
            await db.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({"tiss_guide_number:" + providerId}, 0))", ct);
            var guide = await BuildAsync(db, providerId, noteId, now, ct);
            if (guide is null)
            {
                return;
            }
            db.TissGuides.Add(guide);
            TissAudit.Add(db, providerId, TissAudit.GuideChanged, "created", guide.Id.ToString(), now, noteId);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            created = guide.Id;
        });
        if (created is { } id)
        {
            logger.LogInformation("TISS draft guide {GuideId} created for note {NoteId}", id, noteId);
            await TryAutoLinkAsync(db, providerId, id, now, logger, ct);
        }
        return created;
    }

    // Links the new draft to the plan's authorization with the same code whose validity holds the service date and that still has
    // balance (design/specs/2026-12-02-insurer-authorizations-design.md §1), filling the guide's senha and its date from it. A step
    // of its own after the guide committed: whatever fails here is logged (ids and the error type only) and leaves the guide
    // unlinked for the provider to link by hand, so the draft step still never fails the signing nor loses the guide.
    private static async Task TryAutoLinkAsync(
        AnamnysDbContext db, Guid providerId, Guid guideId, DateTimeOffset now, ILogger logger, CancellationToken ct)
    {
        try
        {
            Guid? linkedTo = null;
            var strategy = db.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                linkedTo = null;
                db.ChangeTracker.Clear();
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                var guide = (await db.TissGuides
                    .FromSql($"""SELECT * FROM "TissGuides" WHERE "Id" = {guideId} AND "ProviderId" = {providerId} FOR UPDATE""")
                    .ToListAsync(ct)).SingleOrDefault();
                if (guide is null || guide.Status != TissGuide.Draft || guide.BatchId is not null || guide.AuthorizationId is not null)
                {
                    return;
                }
                var authorization = await AuthorizationEndpoints.FindAutoLinkAsync(
                    db, providerId, guide.PatientPlanId, guide.ProcedureCode, guide.ServiceDate, ct);
                if (authorization is null)
                {
                    return;
                }
                guide.AuthorizationId = authorization.Id;
                guide.AuthorizationNumber = authorization.Number;
                guide.AuthorizationDate = authorization.AuthorizationDate;
                TissAudit.Add(db, providerId, TissAudit.GuideChanged, "edited",
                    $"{guide.Id} authorizationId,authorizationNumber,authorizationDate", now, guide.NoteId);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                linkedTo = authorization.Id;
            });
            if (linkedTo is { } authorizationId)
            {
                logger.LogInformation("TISS draft guide {GuideId} linked to authorization {AuthorizationId}", guideId, authorizationId);
            }
        }
        catch (Exception e)
        {
            db.ChangeTracker.Clear();
            logger.LogWarning("TISS draft guide {GuideId} not linked to an authorization: {ErrorType} {SqlState}",
                guideId, e.GetType().Name, (e.InnerException as PostgresException ?? e as PostgresException)?.SqlState);
        }
    }

    private static async Task<TissGuide?> BuildAsync(AnamnysDbContext db, Guid providerId, Guid noteId, DateTimeOffset now, CancellationToken ct)
    {
        if (await db.TissGuides.AnyAsync(g => g.NoteId == noteId, ct))
        {
            return null;
        }
        var note = await db.Notes.AsNoTracking()
            .Where(n => n.Id == noteId && n.ProviderId == providerId && n.SignedAt != null)
            .Select(n => new { n.PatientId, n.SessionId, n.CreatedAt })
            .SingleOrDefaultAsync(ct);
        if (note is null
            || !await db.Patients.AnyAsync(p => p.Id == note.PatientId && p.ProviderId == providerId && p.DiscardedAt == null, ct))
        {
            return null;
        }
        var plan = await db.PatientPlans.AsNoTracking()
            .SingleOrDefaultAsync(p => p.ProviderId == providerId && p.PatientId == note.PatientId && p.IsPrimary, ct);
        if (plan is null
            || !await db.Insurers.AnyAsync(i => i.Id == plan.InsurerId && i.ProviderId == providerId && i.ArchivedAt == null, ct))
        {
            return null;
        }
        var provider = await db.Providers.AsNoTracking().SingleAsync(p => p.Id == providerId, ct);
        // The session's FK is single-column: only this provider's session of this patient is linked.
        var session = note.SessionId is { } sessionId
            ? await db.Sessions.AsNoTracking()
                .SingleOrDefaultAsync(s => s.Id == sessionId && s.ProviderId == providerId && s.PatientId == note.PatientId, ct)
            : null;
        var serviceDate = GuideRules.ServiceDate(session, note.CreatedAt);
        var duration = GuideRules.DurationMinutes(session);
        var profession = GuideRules.ProfessionOf(provider);
        var catalog = await db.TussProcedures.AsNoTracking().Where(c => c.Active && c.Profession == profession).ToListAsync(ct);
        var procedure = GuideRules.SuggestProcedure(catalog, profession, duration);
        var prices = procedure is null ? [] : await db.InsurerPrices.AsNoTracking()
            .Where(p => p.InsurerId == plan.InsurerId && p.ProviderId == providerId && p.ProcedureCode == procedure)
            .ToListAsync(ct);

        return new TissGuide
        {
            Id = Guid.NewGuid(),
            ProviderId = providerId,
            NoteId = noteId,
            SessionId = session?.Id,
            PatientId = note.PatientId,
            PatientPlanId = plan.Id,
            InsurerId = plan.InsurerId,
            GuideNumber = (await NextNumberAsync(db, providerId, ct)).ToString(),
            ProcedureCode = procedure,
            ServiceDate = serviceDate,
            DurationMinutes = duration,
            Quantity = 1,
            UnitValue = GuideRules.PriceOn(prices, procedure, serviceDate),
            Status = TissGuide.Draft,
            CreatedAt = now,
        };
    }

    // The provider's next sequential guide number ("número da guia no prestador"); numbers not made of digits are ignored.
    private static async Task<long> NextNumberAsync(AnamnysDbContext db, Guid providerId, CancellationToken ct) =>
        await db.Database.SqlQuery<long>(
            $$"""
            SELECT COALESCE(MAX(CASE WHEN "GuideNumber" ~ '^[0-9]{1,18}$' THEN "GuideNumber"::bigint END), 0) + 1 AS "Value"
            FROM "TissGuides" WHERE "ProviderId" = {{providerId}}
            """).SingleAsync(ct);
}
