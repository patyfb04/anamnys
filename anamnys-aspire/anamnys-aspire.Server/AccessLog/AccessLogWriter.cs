using Anamnys.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Server.AccessLogs;

// One provider read of one patient item (design/specs/2026-12-06-phi-read-logging-design.md §4). Ids, kind and time only.
public sealed record AccessRead(Guid ProviderId, Guid PatientId, string Resource, Guid? ResourceId, DateTimeOffset At);

public interface IAccessLogWriter
{
    Task WriteAsync(AccessRead read, CancellationToken ct);
}

// Upserts the row of the read's 15-minute window: the first read inserts Count 1 (At = LastAt = the read), later reads of
// the same actor, patient, item and window raise Count and LastAt. The patient must belong to the provider and not be
// discarded; otherwise nothing is written (the record is gone for the provider, and the composite key would refuse it).
public sealed class AccessLogWriter(AnamnysDbContext db) : IAccessLogWriter
{
    public const string ProviderActor = "provider";
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    public static DateTimeOffset WindowStart(DateTimeOffset at)
    {
        var ticks = at.UtcTicks;
        return new DateTimeOffset(ticks - ticks % Window.Ticks, TimeSpan.Zero);
    }

    public Task WriteAsync(AccessRead read, CancellationToken ct)
    {
        var at = read.At.ToUniversalTime();
        var window = WindowStart(at);
        var actor = read.ProviderId.ToString();
        return db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "AccessLogs" ("Id","ProviderId","ActorType","Actor","Scope","PatientId","Resource","ResourceId","WindowStart","Count","At","LastAt")
            SELECT gen_random_uuid(), {read.ProviderId}, {ProviderActor}, {actor}, {read.Resource}, {read.PatientId}, {read.Resource},
                   {read.ResourceId}::uuid, {window}, 1, {at}, {at}
              FROM "Patients" p
             WHERE p."Id" = {read.PatientId} AND p."ProviderId" = {read.ProviderId} AND p."DiscardedAt" IS NULL
            ON CONFLICT ("ProviderId","ActorType","Actor","PatientId","Resource","ResourceId","WindowStart")
            DO UPDATE SET "Count" = "AccessLogs"."Count" + 1, "LastAt" = GREATEST("AccessLogs"."LastAt", EXCLUDED."LastAt")
            """, ct);
    }
}
