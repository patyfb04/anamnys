using Anamnys.Server.Data.Entities;

namespace Anamnys.Server.Tiss;

// Pure rules of the insurer authorizations (design/specs/2026-12-02-insurer-authorizations-design.md §1, §3): the balance, the
// status ("ativa", "alerta", "encerrada") and whether an authorization covers a code on a date. Dates are practice-calendar dates.
public static class AuthorizationRules
{
    // "alerta" when the balance is at most this many sessions, or the validity ends in at most this many days (whichever first).
    public const int AlertBalanceSessions = 2;
    public const int AlertDaysToEnd = 15;

    public const string Active = "ativa";
    public const string Alert = "alerta";
    public const string Closed = "encerrada";

    public static readonly IReadOnlyList<string> Statuses = [Active, Alert, Closed];

    public static int Balance(int authorized, int performed) => authorized - performed;

    // "encerrada": nothing left or the validity ended (the last day still counts); "alerta": a balance of 2 or fewer, or 15 or
    // fewer days to the last valid day; else "ativa".
    public static string Status(int balance, DateOnly validUntil, DateOnly today)
    {
        if (balance <= 0 || validUntil < today)
        {
            return Closed;
        }
        return balance <= AlertBalanceSessions || validUntil.DayNumber - today.DayNumber <= AlertDaysToEnd ? Alert : Active;
    }

    public static bool Covers(InsurerAuthorization authorization, string? procedureCode, DateOnly date) =>
        procedureCode is not null
        && authorization.ProcedureCode == procedureCode
        && authorization.ValidFrom <= date
        && date <= authorization.ValidUntil;
}
