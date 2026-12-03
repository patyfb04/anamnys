using Anamnys.Server.Data;
using Anamnys.Server.Data.Entities;
using Anamnys.Server.Retention;
using Anamnys.Server.Storage;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using static Anamnys.Server.Tiss.TissResults;

namespace Anamnys.Server.Tiss;

// TISS batches (design/specs/2026-11-28-tiss-guides-design.md §3 "Batches"). PHI group, provider-scoped (another provider's
// batch is 404), no-store.
//
// Generating takes, in one transaction: the provider's retention lock (RetentionClock, the lock a patient discard holds, so a
// discard either finished before — its guides are gone — or waits until the batch row exists and then removes its files), then
// the ready guides of the insurer and period FOR UPDATE (the guide endpoints lock the same rows, so a concurrent edit, "ready"
// or back-to-draft either lands before and is seen, or waits and then answers 409 in_batch). It refuses before any XML when a
// required value is missing, refuses when the official schema rejects the XML, and stores the XML and a ZIP of the guide PDFs
// in the private bucket before the batch row commits (objects of a failed attempt are deleted). Guides stay "ready" with the
// batch id until the batch is marked sent (then "submitted"); deleting an unsent batch frees them.
// Audit: tiss_batch_generated, tiss_batch_downloaded, tiss_batch_sent (ids, numbers and counts only). Logs carry ids and
// counts only.
public static class BatchService
{
    public const string GeneratedAction = "tiss_batch_generated";
    public const string DownloadedAction = "tiss_batch_downloaded";
    public const string SentAction = "tiss_batch_sent";

    public static readonly TimeSpan LinkLifetime = TimeSpan.FromHours(1);

    public static string XmlKey(Guid providerId, Guid batchId) => $"tiss/{providerId}/{batchId}.xml";

    public static string PdfsKey(Guid providerId, Guid batchId) => $"tiss/{providerId}/{batchId}.zip";

    public static async Task<IResult> GenerateAsync(
        HttpContext http, AnamnysDbContext db, INoteFileStore store, Guid providerId, BatchRequest? body, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        if (body is not { InsurerId: { } insurerId, From: { } from, To: { } to } || from > to)
        {
            return BadRequest("invalid_request", "Informe o convênio e o período (início antes do fim).");
        }

        var logger = Logger(http);
        var batchId = Guid.NewGuid();
        string[] keys = [XmlKey(providerId, batchId), PdfsKey(providerId, batchId)];
        var uploaded = false;
        var committed = false;
        IResult? result = null;
        try
        {
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                await RetentionClock.LockAsync(db, providerId, ct);
                result = await BuildAndStoreAsync(tx);
            });
        }
        catch
        {
            // Objects of an attempt whose batch row never committed hold PHI nothing points at: delete them. A commit that
            // succeeded but was reported as failed (connection lost) left a row that points at them: keep them.
            if (uploaded && !committed && !await BatchExistsAsync())
            {
                await DeleteObjectsAsync(store, logger, keys);
            }
            throw;
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
        // A retried attempt can end in a refusal (no guides left, missing values, schema) after an earlier attempt uploaded; the
        // row check covers a first commit that went through but was reported as failed and retried.
        if (uploaded && !committed && !await BatchExistsAsync())
        {
            await DeleteObjectsAsync(store, logger, keys);
        }
        return result!;

        async Task<bool> BatchExistsAsync()
        {
            try
            {
                db.ChangeTracker.Clear();
                return await db.TissBatches.AsNoTracking().AnyAsync(b => b.Id == batchId && b.ProviderId == providerId, CancellationToken.None);
            }
            catch (Exception e)
            {
                // Unknown: keeping orphan objects is better than deleting the files of a committed batch.
                logger.LogWarning("TISS batch {BatchId}: commit state unknown after a failure ({ExceptionType}); objects kept", batchId, e.GetType().Name);
                return true;
            }
        }

        async Task<IResult> BuildAndStoreAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx)
        {
            var insurer = await db.Insurers.AsNoTracking().SingleOrDefaultAsync(i => i.Id == insurerId && i.ProviderId == providerId, ct);
            if (insurer is null)
            {
                return Results.NotFound();
            }
            var guides = await db.TissGuides
                .FromSql($"""
                    SELECT * FROM "TissGuides"
                    WHERE "ProviderId" = {providerId} AND "InsurerId" = {insurerId} AND "Status" = 'ready' AND "BatchId" IS NULL
                      AND "ServiceDate" BETWEEN {from} AND {to}
                    ORDER BY "ServiceDate", "CreatedAt", "Id"
                    FOR UPDATE
                    """)
                .ToListAsync(ct);
            if (guides.Count == 0)
            {
                return Unprocessable("no_ready_guides", "Nenhuma guia pronta deste convênio no período.", []);
            }
            if (guides.Count > TissStandard.MaxGuidesPerBatch)
            {
                return Unprocessable("too_many_guides", "Um lote tem no máximo 100 guias; escolha um período menor.",
                    [new TissError("mensagemTISS/prestadorParaOperadora/loteGuias/guiasTISS", "Mais de 100 guias no período.")]);
            }

            var planIds = guides.Select(g => g.PatientPlanId).Distinct().ToList();
            var plans = await db.PatientPlans.AsNoTracking()
                .Where(p => planIds.Contains(p.Id) && p.ProviderId == providerId).ToDictionaryAsync(p => p.Id, ct);
            var patientIds = guides.Select(g => g.PatientId).Distinct().ToList();
            var patients = await db.Patients.AsNoTracking()
                .Where(p => patientIds.Contains(p.Id) && p.ProviderId == providerId && p.DiscardedAt == null)
                .ToDictionaryAsync(p => p.Id, p => p.FirstName + " " + p.LastName, ct);
            var codes = guides.Select(g => g.ProcedureCode).OfType<string>().Distinct().ToList();
            var procedures = await db.TussProcedures.AsNoTracking().Where(c => codes.Contains(c.Code)).ToDictionaryAsync(c => c.Code, ct);
            var sessionIds = guides.Select(g => g.SessionId).OfType<Guid>().Distinct().ToList();
            var sessions = await db.Sessions.AsNoTracking()
                .Where(s => sessionIds.Contains(s.Id) && s.ProviderId == providerId)
                .Select(s => new { s.Id, s.PatientId, s.Modality }).ToDictionaryAsync(s => s.Id, ct);
            var provider = await db.Providers.AsNoTracking().SingleAsync(p => p.Id == providerId, ct);
            // Every guide of these patients at this insurer (any status, any batch): a consultation is "seguimento" when the
            // patient has one before it (earlier service date, or the same date created earlier), else "primeira".
            var history = await db.TissGuides.AsNoTracking()
                .Where(h => h.ProviderId == providerId && h.InsurerId == insurerId && patientIds.Contains(h.PatientId))
                .Select(h => new { h.Id, h.PatientId, h.ServiceDate, h.CreatedAt })
                .ToListAsync(ct);
            bool HasEarlier(TissGuide g) => history.Any(h => h.PatientId == g.PatientId && h.Id != g.Id
                && (h.ServiceDate < g.ServiceDate || (h.ServiceDate == g.ServiceDate && h.CreatedAt < g.CreatedAt)));

            var sources = guides.Select(g => new GuideSource(
                g,
                plans.GetValueOrDefault(g.PatientPlanId),
                g.ProcedureCode is { } code ? procedures.GetValueOrDefault(code) : null,
                patients.GetValueOrDefault(g.PatientId) ?? "",
                g.SessionId is { } sid && sessions.TryGetValue(sid, out var s) && s.PatientId == g.PatientId ? s.Modality : null,
                HasEarlier(g))).ToList();
            var number = (await db.TissBatches.Where(b => b.ProviderId == providerId).MaxAsync(b => (int?)b.BatchNumber, ct) ?? 0) + 1;

            var (data, errors) = TissXmlBuilder.Prepare(number, now, provider, insurer, sources);
            if (data is null)
            {
                return Unprocessable("missing_values", "Faltam dados obrigatórios do padrão TISS.", errors);
            }
            var xml = TissXmlBuilder.Build(data);
            var schemaErrors = TissSchemaValidator.Validate(xml.Bytes);
            if (schemaErrors.Count > 0)
            {
                logger.LogWarning("TISS batch for provider {ProviderId} refused by the schema: {ErrorCount} errors", providerId, schemaErrors.Count);
                return Unprocessable("invalid_xml", "O XML gerado não passou na validação do schema TISS.", schemaErrors);
            }
            var pdfs = GuidePdf.Zip(data);

            uploaded = true;
            await store.PutAsync(keys[0], xml.Bytes, "application/xml", ct);
            await store.PutAsync(keys[1], pdfs, "application/zip", ct);

            db.TissBatches.Add(new TissBatch
            {
                Id = batchId,
                ProviderId = providerId,
                InsurerId = insurerId,
                BatchNumber = number,
                PeriodFrom = from,
                PeriodTo = to,
                TissVersion = TissStandard.Version,
                XmlObjectKey = keys[0],
                PdfObjectKey = keys[1],
                Hash = xml.Hash,
                CreatedAt = now,
            });
            await db.SaveChangesAsync(ct);
            foreach (var guide in guides)
            {
                guide.BatchId = batchId;
            }
            var dismissedWarnings = await GuideWarnings.GuidesWithDismissedAsync(db, providerId, guides, ct);
            TissAudit.Add(db, providerId, GeneratedAction, "generated", $"{batchId} {number} {guides.Count}", now);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            committed = true;
            logger.LogInformation("TISS batch {BatchId} generated with {GuideCount} guides", batchId, guides.Count);
            return Results.Json(new BatchCreated(batchId, number, guides.Count, dismissedWarnings), statusCode: StatusCodes.Status201Created);
        }
    }

    public static async Task<IResult> ListAsync(HttpContext http, AnamnysDbContext db, Guid providerId, CancellationToken ct)
    {
        NoStore(http);
        var rows = await (from b in db.TissBatches.AsNoTracking()
                          join i in db.Insurers.AsNoTracking() on b.InsurerId equals i.Id
                          where b.ProviderId == providerId && i.ProviderId == providerId
                          orderby b.BatchNumber descending
                          select new BatchView(
                              b.Id, b.BatchNumber, b.InsurerId, i.Name, b.PeriodFrom, b.PeriodTo, b.TissVersion, b.Hash,
                              db.TissGuides.Count(g => g.BatchId == b.Id && g.ProviderId == providerId),
                              b.CreatedAt, b.SentAt, b.FilesRemovedAt, 0))
            .ToListAsync(ct);
        return Results.Ok(await WithDismissedWarningsAsync(db, providerId, rows, ct));
    }

    // GET …/{id}/xml and …/{id}/pdfs: a one-hour presigned link to the private object, audited.
    public static async Task<IResult> LinkAsync(
        HttpContext http, AnamnysDbContext db, INoteFileStore store, Guid providerId, Guid id, bool xml, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        var batch = await db.TissBatches.AsNoTracking().SingleOrDefaultAsync(b => b.Id == id && b.ProviderId == providerId, ct);
        if (batch is null)
        {
            return Results.NotFound();
        }
        var key = xml ? batch.XmlObjectKey : batch.PdfObjectKey;
        if (batch.FilesRemovedAt is not null || key is null)
        {
            return Conflict("files_removed", "Arquivos removidos pelo descarte de um paciente.");
        }
        var url = xml
            ? store.PresignGet(key, $"{batch.BatchNumber}_{batch.Hash}.xml", LinkLifetime, "application/xml")
            : store.PresignGet(key, $"lote-{batch.BatchNumber}-guias.zip", LinkLifetime, "application/zip");
        TissAudit.Add(db, providerId, DownloadedAction, xml ? "xml" : "pdfs", id.ToString(), now);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new BatchLink(url));
    }

    // POST …/{id}/sent: the provider uploaded the batch to the insurer's portal; its guides become "submitted".
    public static async Task<IResult> SentAsync(HttpContext http, AnamnysDbContext db, Guid providerId, Guid id, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        var refused = await LockedBatchAsync(db, providerId, id, async (batch, guides) =>
        {
            batch.SentAt = now;
            foreach (var guide in guides)
            {
                guide.Status = TissGuide.Submitted;
                guide.SubmittedAt = now;
            }
            TissAudit.Add(db, providerId, SentAction, "sent", $"{id} {guides.Count}", now);
            await db.SaveChangesAsync(ct);
        }, ct);
        if (refused is not null)
        {
            return refused;
        }
        var view = await ViewAsync(db, providerId, id, ct);
        return Results.Ok((await WithDismissedWarningsAsync(db, providerId, [view], ct))[0]);
    }

    // DELETE …/{id}: only before "sent"; the guides go back to "ready" without a batch and the stored files are deleted.
    public static async Task<IResult> DeleteAsync(
        HttpContext http, AnamnysDbContext db, INoteFileStore store, Guid providerId, Guid id, DateTimeOffset now, CancellationToken ct)
    {
        NoStore(http);
        string[] keys = [];
        var refused = await LockedBatchAsync(db, providerId, id, async (batch, guides) =>
        {
            keys = new[] { batch.XmlObjectKey, batch.PdfObjectKey }.OfType<string>().ToArray();
            foreach (var guide in guides)
            {
                guide.BatchId = null;
                TissAudit.Add(db, providerId, TissAudit.GuideChanged, "batch_deleted", $"{guide.Id} {id}", now, guide.NoteId);
            }
            await db.SaveChangesAsync(ct);
            db.TissBatches.Remove(batch);
            await db.SaveChangesAsync(ct);
        }, ct);
        if (refused is not null)
        {
            return refused;
        }
        await DeleteObjectsAsync(store, Logger(http), keys);
        return Results.NoContent();
    }

    // The batch row and its guides locked FOR UPDATE in one transaction; refuses a missing batch (404) or one already sent (409).
    private static async Task<IResult?> LockedBatchAsync(
        AnamnysDbContext db, Guid providerId, Guid id, Func<TissBatch, List<TissGuide>, Task> work, CancellationToken ct)
    {
        IResult? refused = null;
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            refused = null;
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var batch = (await db.TissBatches
                .FromSql($"""SELECT * FROM "TissBatches" WHERE "Id" = {id} AND "ProviderId" = {providerId} FOR UPDATE""")
                .ToListAsync(ct)).SingleOrDefault();
            if (batch is null)
            {
                refused = Results.NotFound();
                return;
            }
            if (batch.SentAt is not null)
            {
                refused = Conflict("already_sent", "O lote já foi marcado como enviado.");
                return;
            }
            var guides = await db.TissGuides
                .FromSql($"""SELECT * FROM "TissGuides" WHERE "BatchId" = {id} AND "ProviderId" = {providerId} ORDER BY "Id" FOR UPDATE""")
                .ToListAsync(ct);
            await work(batch, guides);
            await tx.CommitAsync(ct);
        });
        db.ChangeTracker.Clear();
        return refused;
    }

    // Per batch: how many of its guides (any status) have a warning the provider dismissed for the guide's current checked inputs.
    private static async Task<List<BatchView>> WithDismissedWarningsAsync(
        AnamnysDbContext db, Guid providerId, IReadOnlyList<BatchView> views, CancellationToken ct)
    {
        if (views.Count == 0)
        {
            return [];
        }
        var batchIds = views.Select(v => v.Id).ToList();
        var guides = await db.TissGuides.AsNoTracking().Where(g => g.ProviderId == providerId && g.BatchId != null && batchIds.Contains(g.BatchId.Value)).ToListAsync(ct);
        var computed = await GuideWarnings.ComputeAsync(db, providerId, guides, ct);
        var counts = guides.Where(g => computed[g.Id].Dismissed > 0).GroupBy(g => g.BatchId!.Value).ToDictionary(g => g.Key, g => g.Count());
        return views.Select(v => v with { GuidesWithDismissedWarnings = counts.GetValueOrDefault(v.Id) }).ToList();
    }

    private static Task<BatchView> ViewAsync(AnamnysDbContext db, Guid providerId, Guid id, CancellationToken ct) =>
        (from b in db.TissBatches.AsNoTracking()
         join i in db.Insurers.AsNoTracking() on b.InsurerId equals i.Id
         where b.Id == id && b.ProviderId == providerId
         select new BatchView(
             b.Id, b.BatchNumber, b.InsurerId, i.Name, b.PeriodFrom, b.PeriodTo, b.TissVersion, b.Hash,
             db.TissGuides.Count(g => g.BatchId == b.Id && g.ProviderId == providerId),
             b.CreatedAt, b.SentAt, b.FilesRemovedAt, 0))
        .SingleAsync(ct);

    private static IResult Unprocessable(string code, string message, IReadOnlyList<TissError> errors) =>
        Results.Json(
            new { message, code, errors = errors.Select(e => new { path = e.Path, message = e.Message }) },
            statusCode: StatusCodes.Status422UnprocessableEntity);

    private static async Task DeleteObjectsAsync(INoteFileStore store, ILogger logger, IReadOnlyList<string> keys)
    {
        foreach (var key in keys)
        {
            try
            {
                await store.DeleteAsync(key, CancellationToken.None);
            }
            catch (Exception e)
            {
                logger.LogWarning("TISS batch object delete failed: {ExceptionType}", e.GetType().Name);
            }
        }
    }

    private static ILogger Logger(HttpContext http) =>
        http.RequestServices.GetService<ILoggerFactory>()?.CreateLogger(typeof(BatchService)) ?? NullLogger.Instance;
}
