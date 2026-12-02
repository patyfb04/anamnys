using Anamnys.Server.Availability;
using Anamnys.Server.Data;
using Anamnys.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Server.Tiss;

// The daily authorization alert (design/specs/2026-12-02-insurer-authorizations-design.md §2, §3): at start and then once a day,
// an authorization that is "alerta" gets one in-app bell notice (authorization_low) and one that is "encerrada" gets one
// (authorization_closed), never repeated (DedupeKey per authorization and kind). Discarded patients are skipped. Logs counts only.
public sealed class AuthorizationAlertJob(IServiceScopeFactory scopes, TimeProvider clock, ILogger<AuthorizationAlertJob> logger) : BackgroundService
{
    public const string Subject = "insurer_authorization";
    public const string LowKind = "authorization_low";
    public const string ClosedKind = "authorization_closed";

    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    public static string DedupeKey(string kind, Guid authorizationId) => $"{kind}:{authorizationId}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AnamnysDbContext>();
                var (low, closed) = await RunOnceAsync(db, clock.GetUtcNow(), stoppingToken);
                logger.LogInformation("Authorization alerts: {Low} low-balance and {Closed} closed notices created.", low, closed);
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                // Type only: the exception message could carry row data.
                logger.LogError("Authorization alerts failed: {ExceptionType}", e.GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    // One pass; providerId narrows it to one provider (tests), production passes null. Returns the notices inserted.
    public static async Task<(int Low, int Closed)> RunOnceAsync(
        AnamnysDbContext db, DateTimeOffset now, CancellationToken ct, Guid? providerId = null)
    {
        var nowUtc = now.ToUniversalTime();
        var today = AvailabilityTime.LocalDate(nowUtc, AvailabilityTime.Provider);
        db.ChangeTracker.Clear();
        var rows = await (
                from a in db.InsurerAuthorizations.AsNoTracking()
                join p in db.Patients.AsNoTracking() on new { Id = a.PatientId, a.ProviderId } equals new { p.Id, p.ProviderId }
                where p.DiscardedAt == null && (providerId == null || a.ProviderId == providerId)
                select new
                {
                    a.Id, a.ProviderId, a.SessionsAuthorized, a.ValidUntil,
                    Performed = db.TissGuides.Count(g => g.AuthorizationId == a.Id && g.ProviderId == a.ProviderId),
                })
            .ToListAsync(ct);
        var due = rows
            .Select(r => (r.Id, r.ProviderId, Status: AuthorizationRules.Status(AuthorizationRules.Balance(r.SessionsAuthorized, r.Performed), r.ValidUntil, today)))
            .Where(r => r.Status != AuthorizationRules.Active)
            .Select(r => (r.Id, r.ProviderId, Kind: r.Status == AuthorizationRules.Closed ? ClosedKind : LowKind))
            .ToList();
        if (due.Count == 0)
        {
            return (0, 0);
        }
        var ids = due.Select(d => d.Id).ToList();
        var existing = (await db.Notifications.AsNoTracking()
                .Where(n => n.SubjectType == Subject && n.SubjectId != null && ids.Contains(n.SubjectId.Value) && n.DedupeKey != null)
                .Select(n => new { n.ProviderId, n.DedupeKey })
                .ToListAsync(ct))
            .Select(n => (n.ProviderId, n.DedupeKey))
            .ToHashSet();
        var low = 0;
        var closed = 0;
        foreach (var d in due)
        {
            var key = DedupeKey(d.Kind, d.Id);
            if (existing.Contains((d.ProviderId, key)))
            {
                continue;
            }
            var inserted = await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "Notifications" ("ProviderId","Kind","SubjectType","SubjectId","Channel","ScheduledFor","SentAt","DeliveryStatus","DedupeKey")
                VALUES ({d.ProviderId}, {d.Kind}, {Subject}, {d.Id}, 'in_app', {nowUtc}, {nowUtc}, 'sent', {key})
                ON CONFLICT ("ProviderId","DedupeKey") WHERE "DedupeKey" IS NOT NULL DO NOTHING
                """, ct);
            if (inserted == 0)
            {
                continue;
            }
            if (d.Kind == ClosedKind)
            {
                closed++;
            }
            else
            {
                low++;
            }
        }
        db.ChangeTracker.Clear();
        return (low, closed);
    }
}
