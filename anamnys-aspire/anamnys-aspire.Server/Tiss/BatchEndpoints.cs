using Anamnys.Server.AccessLogs;
using Anamnys.Server.Billing;
using Anamnys.Server.Data;
using Anamnys.Server.Patients;
using Anamnys.Server.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Anamnys.Server.Tiss;

// Routes of the TISS batches (design/specs/2026-11-28-tiss-guides-design.md §3 "Batches"); the behaviour is in BatchService.
public static class BatchEndpoints
{
    public static void MapBatchEndpoints(this RouteGroupBuilder phi)
    {
        var batches = phi.MapGroup("tiss-batches");

        batches.MapPost("", async (
            BatchRequest? body, HttpContext http, AnamnysDbContext db, INoteFileStore store, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await BatchService.GenerateAsync(http, db, store, providerId, body, clock.GetUtcNow(), ct)
                : Results.Unauthorized()).RequiresFeature(FeatureKeys.Tiss);

        batches.MapGet("", async (HttpContext http, AnamnysDbContext db, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await BatchService.ListAsync(http, db, providerId, ct)
                : Results.Unauthorized())
            .NoReadLog("list").NoFeatureGate("read_existing");

        batches.MapGet("{id:guid}/xml", async (
            Guid id, HttpContext http, AnamnysDbContext db, INoteFileStore store, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await BatchService.LinkAsync(http, db, store, providerId, id, xml: true, clock.GetUtcNow(), ct)
                : Results.Unauthorized())
            .NoReadLog("list").NoFeatureGate("read_existing");

        batches.MapGet("{id:guid}/pdfs", async (
            Guid id, HttpContext http, AnamnysDbContext db, INoteFileStore store, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await BatchService.LinkAsync(http, db, store, providerId, id, xml: false, clock.GetUtcNow(), ct)
                : Results.Unauthorized())
            .NoReadLog("list").NoFeatureGate("read_existing");

        batches.MapPost("{id:guid}/sent", async (Guid id, HttpContext http, AnamnysDbContext db, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await BatchService.SentAsync(http, db, providerId, id, clock.GetUtcNow(), ct)
                : Results.Unauthorized()).RequiresFeature(FeatureKeys.Tiss);

        batches.MapDelete("{id:guid}", async (
            Guid id, HttpContext http, AnamnysDbContext db, INoteFileStore store, TimeProvider clock, CancellationToken ct) =>
            await PatientRecordEndpoints.ProviderIdAsync(http) is { } providerId
                ? await BatchService.DeleteAsync(http, db, store, providerId, id, clock.GetUtcNow(), ct)
                : Results.Unauthorized()).NoFeatureGate("delete");
    }
}
