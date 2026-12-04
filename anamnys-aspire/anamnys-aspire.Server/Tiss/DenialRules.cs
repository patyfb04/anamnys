using Anamnys.Server.Data.Entities;

namespace Anamnys.Server.Tiss;

// The pure rules of the denial history (design/specs/2026-12-03-denial-history-design.md §1): the status that follows from the denied
// amounts, the paid amount, percentages and the appeal transitions.
public static class DenialRules
{
    public const int MaxLines = 50;
    public const int MaxNoteLength = 200;

    // Everything denied: denied ("glosada"); less: paid with denials ("paga parcialmente"); nothing: paid.
    public static string StatusFor(decimal guideValue, decimal deniedSum) => deniedSum >= guideValue ? TissGuide.Denied : TissGuide.Paid;

    public static decimal PaidAmount(decimal guideValue, decimal deniedSum) => guideValue - deniedSum;

    public static decimal Percent(decimal part, decimal whole) =>
        whole <= 0 ? 0m : decimal.Round(part * 100m / whole, 2, MidpointRounding.AwayFromZero);

    // none to sent, sent to recovered or kept, and sent back to none to undo; recovered and kept are final.
    public static bool CanMove(string from, string to) => (from, to) switch
    {
        (Denial.None, Denial.Sent) => true,
        (Denial.Sent, Denial.Recovered) => true,
        (Denial.Sent, Denial.Kept) => true,
        (Denial.Sent, Denial.None) => true,
        _ => false,
    };

    public static bool IsAppealStatus(string? status) => status is Denial.None or Denial.Sent or Denial.Recovered or Denial.Kept;
}
