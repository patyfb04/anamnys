using Anamnys.Server.Data;

namespace Anamnys.Server.Retention;

// The daily transcript purge (design/specs/2026-11-19-transcript-source-design.md §3), on the RetentionJob pattern but at
// a fixed hour: every day at TranscriptRetention.RunAt in the practice zone, through the injected TimeProvider. A failed
// run is logged (exception type only) and retried at the next day's run. Logs counts only.
public sealed class TranscriptPurgeJob(IServiceScopeFactory scopes, TimeProvider clock, ILogger<TranscriptPurgeJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var now = clock.GetUtcNow();
            var delay = TranscriptRetention.NextRunAt(now.AddTicks(1)) - now;
            await Task.Delay(delay, clock, stoppingToken);
            await RunOnceAsync(stoppingToken);
        }
    }

    // One run. Public so the tests drive it without waiting for the hour.
    public async Task<int?> RunOnceAsync(CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AnamnysDbContext>();
            var purged = await TranscriptRetention.PurgeDueAsync(db, clock.GetUtcNow(), ct);
            logger.LogInformation("Transcript purge deleted {Count} transcripts.", purged);
            return purged;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // Type only: the exception message could carry row data.
            logger.LogError("Transcript purge failed: {ExceptionType}", e.GetType().Name);
            return null;
        }
    }
}
