using System.Text.Json;
using System.Text.Json.Serialization;
using Anamnys.Server.Availability;
using Anamnys.Server.Data;
using Anamnys.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Server.Retention;

// Days: 0 ("apagar ao assinar"), 30, 90, 365, or null ("igual ao prontuário": never deleted by this rule).
// PurgeStartsAt: the transition (nothing is deleted before it). NextPurgeAt: the first daily run at or after
// max(now, PurgeStartsAt), null when Days is null. PendingCount: signed notes whose transcript that run deletes.
public sealed record TranscriptRetentionDto(int? Days, DateTimeOffset PurgeStartsAt, int PendingCount, DateTimeOffset? NextPurgeAt);

// days is required: an explicit null is "igual ao prontuário", a missing property is an error (never a silent switch
// that would keep every transcript).
public sealed record TranscriptRetentionRequest([property: JsonRequired] int? Days)
{
    public const string Message = "Escolha apagar ao assinar, 30 dias, 90 dias, 1 ano ou igual ao prontuário.";

    // Reads the body after the session check (401 first): null when it is not JSON or has no days property.
    public static async Task<TranscriptRetentionRequest?> ReadAsync(Stream body, CancellationToken ct)
    {
        try
        {
            return await JsonSerializer.DeserializeAsync<TranscriptRetentionRequest>(body, JsonSerializerOptions.Web, ct);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public Dictionary<string, string[]> Validate()
    {
        var errors = new Dictionary<string, string[]>();
        if (Days is { } days && !TranscriptRetention.AllowedDays.Contains(days))
        {
            errors["days"] = [Message];
        }
        return errors;
    }
}

// F-28 (design/specs/2026-11-19-transcript-source-design.md §3): the transcript (Notes.RawTranscript) of a signed note
// is the source of the note, not the record; it is deleted after the provider's period after signing. Only
// RawTranscript and TranscriptPurgedAt of signed notes are ever written here: sections, seals and unsigned notes are
// never touched, so the integrity chain keeps verifying (the sealed hash never covers the transcript). The settings
// live on Providers (TranscriptRetentionDays, TranscriptPurgeStartsAt) and are read and written with SQL, so loading a
// Provider entity does not depend on them.
public static class TranscriptRetention
{
    public const int DefaultDays = 90;
    public static readonly IReadOnlyList<int> AllowedDays = [0, 30, 90, 365];
    public const string PurgedAction = "transcript_purged";
    public const string ChangedAction = "transcript_retention_changed";
    public const string Field = "transcript_retention";
    // "Igual ao prontuário" in the audit trail (old/new codes only).
    public const string RecordCode = "record";
    public const int BatchSize = 500;

    // The daily run's local time in the practice zone.
    public static readonly TimeOnly RunAt = new(3, 0);

    public sealed class ProviderSetting
    {
        public Guid Id { get; set; }
        public int? Days { get; set; }
        public DateTimeOffset PurgeStartsAt { get; set; }
    }

    public static async Task<ProviderSetting?> SettingAsync(AnamnysDbContext db, Guid providerId, CancellationToken ct) =>
        (await db.Database.SqlQuery<ProviderSetting>($"""
            SELECT "Id", "TranscriptRetentionDays" AS "Days", "TranscriptPurgeStartsAt" AS "PurgeStartsAt"
              FROM "Providers" WHERE "Id" = {providerId}
            """).ToListAsync(ct)).SingleOrDefault();

    // The first daily run at or after the instant.
    public static DateTimeOffset NextRunAt(DateTimeOffset after)
    {
        var zone = AvailabilityTime.Provider;
        var date = AvailabilityTime.LocalDate(after, zone);
        var run = AvailabilityTime.ToInstant(date, RunAt, zone);
        return run >= after ? run : AvailabilityTime.ToInstant(date.AddDays(1), RunAt, zone);
    }

    // Until when a signed note's transcript is kept: the daily run that deletes it, i.e. the first run at or after
    // SignedAt + days (or the transition, if later) — the same rule as NextPurgeAt. Null for an unsigned note, a note
    // without a transcript, or "igual ao prontuário". Never earlier than the next run: a transcript still present after
    // a shortened period or a failed run is deleted by the next run at the earliest.
    public static DateTimeOffset? KeptUntil(DateTimeOffset? signedAt, bool hasTranscript, ProviderSetting? setting, DateTimeOffset now)
    {
        if (signedAt is not { } signed || !hasTranscript || setting?.Days is not { } days)
        {
            return null;
        }
        var due = signed.AddDays(days);
        var from = due > setting.PurgeStartsAt ? due : setting.PurgeStartsAt;
        return NextRunAt(from > now ? from : now);
    }

    // A transcript, everywhere in this rule (purge, count, note view): non-empty text.
    public static bool HasTranscript(string? rawTranscript) => !string.IsNullOrEmpty(rawTranscript);

    public static async Task<TranscriptRetentionDto?> GetAsync(AnamnysDbContext db, Guid providerId, DateTimeOffset now, CancellationToken ct)
    {
        if (await SettingAsync(db, providerId, ct) is not { } setting)
        {
            return null;
        }
        if (setting.Days is not { } days)
        {
            return new TranscriptRetentionDto(null, setting.PurgeStartsAt, 0, null);
        }
        var next = NextRunAt(setting.PurgeStartsAt > now ? setting.PurgeStartsAt : now);
        var cutoff = next.AddDays(-days).ToUniversalTime();
        var pending = await db.Notes.AsNoTracking()
            .CountAsync(n => n.ProviderId == providerId && n.SignedAt != null && n.SignedAt <= cutoff && n.RawTranscript != null && n.RawTranscript != "", ct);
        return new TranscriptRetentionDto(days, setting.PurgeStartsAt, pending, next);
    }

    // Applies from the next run; a longer period never restores a deleted transcript. Audited with the old and new codes.
    public static Task SaveAsync(AnamnysDbContext db, Guid providerId, int? days, DateTimeOffset now, CancellationToken ct) =>
        db.InTransactionAsync(async ct =>
        {
            var previous = (await db.Database.SqlQuery<int?>($"""
                SELECT "TranscriptRetentionDays" AS "Value" FROM "Providers" WHERE "Id" = {providerId} FOR UPDATE
                """).ToListAsync(ct)).SingleOrDefault();
            if (previous == days)
            {
                return 0;
            }
            await db.Database.ExecuteSqlAsync($"""
                UPDATE "Providers" SET "TranscriptRetentionDays" = {days}, "UpdatedAt" = {now.ToUniversalTime()} WHERE "Id" = {providerId}
                """, ct);
            db.AuditEntries.Add(new AuditEntry
            {
                Id = Guid.NewGuid(),
                ActorId = providerId,
                Action = ChangedAction,
                FieldChanged = Field,
                PreviousValue = Code(previous),
                NewValue = Code(days),
                At = now.ToUniversalTime(),
            });
            await db.SaveChangesAsync(ct);
            return 1;
        }, ct);

    private static string Code(int? days) => days?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? RecordCode;

    // Deletes every due transcript: for each provider past its transition and not "igual ao prontuário", the signed
    // notes with SignedAt + days <= now that still hold one. In batches; each batch is one statement that clears
    // RawTranscript, sets TranscriptPurgedAt and audits each note (ids and the period only). Rows locked by a running
    // transaction (a signature, an export) are skipped and taken by the next run. Idempotent. providerId narrows the
    // run (tests, the signing path). Returns the number of transcripts deleted.
    public static async Task<int> PurgeDueAsync(
        AnamnysDbContext db, DateTimeOffset now, CancellationToken ct, Guid? providerId = null, int batchSize = BatchSize)
    {
        var nowUtc = now.ToUniversalTime();
        var providers = await db.Database.SqlQuery<ProviderSetting>($"""
            SELECT "Id", "TranscriptRetentionDays" AS "Days", "TranscriptPurgeStartsAt" AS "PurgeStartsAt"
              FROM "Providers"
             WHERE "TranscriptPurgeStartsAt" <= {nowUtc} AND "TranscriptRetentionDays" IS NOT NULL
               AND (CAST({providerId} AS uuid) IS NULL OR "Id" = CAST({providerId} AS uuid))
            """).ToListAsync(ct);
        var purged = 0;
        foreach (var provider in providers)
        {
            int batch;
            do
            {
                batch = await PurgeBatchAsync(db, provider.Id, provider.Days!.Value, nowUtc, null, null, batchSize, ct);
                purged += batch;
            }
            while (batch == batchSize);
        }
        return purged;
    }

    // The signing path (setting 0, transition passed): deletes the transcript of the note just signed, inside the
    // signing transaction, after the transition to Signed. Returns true when it deleted one.
    public static async Task<bool> PurgeOnSigningAsync(AnamnysDbContext db, Guid providerId, Guid noteId, DateTimeOffset now, CancellationToken ct)
    {
        if (await SettingAsync(db, providerId, ct) is not { Days: 0 } setting || setting.PurgeStartsAt > now)
        {
            return false;
        }
        return await PurgeBatchAsync(db, providerId, 0, now.ToUniversalTime(), noteId, providerId, 1, ct) > 0;
    }

    private static Task<int> PurgeBatchAsync(
        AnamnysDbContext db, Guid providerId, int days, DateTimeOffset nowUtc, Guid? noteId, Guid? actorId, int batchSize, CancellationToken ct)
    {
        var period = days.ToString(System.Globalization.CultureInfo.InvariantCulture);
        // Compared as SignedAt <= cutoff, so the (ProviderId, SignedAt) partial index serves it as a range.
        var cutoff = nowUtc.AddDays(-days);
        return db.Database.ExecuteSqlAsync($"""
            WITH due AS (
                SELECT n."Id" FROM "Notes" n
                 WHERE n."ProviderId" = {providerId} AND n."SignedAt" IS NOT NULL AND n."RawTranscript" IS NOT NULL
                   AND n."RawTranscript" <> '' AND n."SignedAt" <= {cutoff}
                   AND (CAST({noteId} AS uuid) IS NULL OR n."Id" = CAST({noteId} AS uuid))
                 ORDER BY n."SignedAt", n."Id"
                 LIMIT {batchSize}
                 FOR UPDATE SKIP LOCKED
            ), purged AS (
                UPDATE "Notes" n SET "RawTranscript" = NULL, "TranscriptPurgedAt" = {nowUtc}
                  FROM due WHERE n."Id" = due."Id"
                RETURNING n."Id"
            )
            INSERT INTO "AuditEntries" ("Id","NoteId","ActorId","Action","FieldChanged","NewValue","At")
            SELECT gen_random_uuid(), purged."Id", CAST({actorId} AS uuid), {PurgedAction}, {Field}, {period}, {nowUtc} FROM purged
            """, ct);
    }
}
