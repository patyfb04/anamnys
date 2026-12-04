using Anamnys.Server.Data;
using Anamnys.Server.Data.Entities;
using Microsoft.AspNetCore.Http;
using Npgsql;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Server.Tiss;

// Audit entries of the billing data (AuditEntries_subject_ck allows these actions without a note). Ids, codes and event names
// only: never a card number, a CID-10, an authorization number or a value. Added to the caller's unit of work.
public static class TissAudit
{
    public const string InsurerChanged = "insurer_changed";
    public const string PatientPlanChanged = "patient_plan_changed";
    public const string GuideChanged = "tiss_guide_changed";
    public const string AuthorizationChanged = "authorization_changed";
    public const string InsurerRulesChanged = "insurer_rules_changed";
    public const string GuideWarningDismissed = "guide_warning_dismissed";
    public const string GuideReturnRegistered = "guide_return_registered";
    public const string DenialAppealChanged = "denial_appeal_changed";

    public static void Add(AnamnysDbContext db, Guid providerId, string action, string change, string subject, DateTimeOffset at, Guid? noteId = null) =>
        db.AuditEntries.Add(new AuditEntry
        {
            Id = Guid.NewGuid(),
            NoteId = noteId,
            ActorId = providerId,
            Action = action,
            FieldChanged = change,
            NewValue = subject,
            At = at,
        });
}

internal static class TissResults
{
    public static void NoStore(HttpContext http) => http.Response.Headers.CacheControl = "no-store";

    public static IResult BadRequest(string code, string message) =>
        Results.BadRequest(new { message, code });

    public static IResult Conflict(string code, string message) =>
        Results.Conflict(new { message, code });

    public static bool IsUniqueViolation(DbUpdateException e) =>
        e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    // A deadlock the database broke (40P01), raw or wrapped by EF (also once the retrying execution strategy gave up): answered as a
    // retryable 409, never a 500.
    public static bool IsDeadlock(Exception e)
    {
        for (var inner = e; inner is not null; inner = inner.InnerException)
        {
            if (inner is PostgresException { SqlState: PostgresErrorCodes.DeadlockDetected })
            {
                return true;
            }
        }
        return false;
    }

    public static IResult ConcurrentChange() => Conflict("conflict", "Outra alteração aconteceu ao mesmo tempo; tente novamente.");

    public static bool IsForeignKeyViolation(DbUpdateException e) =>
        e.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation };

    // Money as the guide and the price table keep it: positive, numeric(10,2).
    public static bool IsMoney(decimal value) => value > 0 && value <= 99_999_999.99m && decimal.Round(value, 2) == value;
}
