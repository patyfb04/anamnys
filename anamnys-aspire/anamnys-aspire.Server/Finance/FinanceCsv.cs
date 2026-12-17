using System.Globalization;
using System.Text;

namespace Anamnys.Server.Finance;

// One session of the month as the CSV shows it. PriceCents is the particular price or, for a convenio session, the guide's value.
public sealed record FinanceCsvRow(
    DateOnly Date,
    string PatientName,
    string BillingType,
    long? PriceCents,
    string? PaymentStatus,
    DateOnly? PaidOn,
    string? PaymentMethod,
    string? GuideStatus);

// The export of design/specs/2026-12-15-session-finance-design.md §3: UTF-8 with BOM, ";" separator, Brazilian decimal comma,
// dd/MM/yyyy dates, Portuguese labels. Pure: no database, no clock.
public static class FinanceCsv
{
    public const string Header = "Data;Paciente;Tipo;Valor;Situação;Pago em;Forma;Guia";
    public const string ContentType = "text/csv; charset=utf-8";

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private static readonly IReadOnlyDictionary<string, string> Types = new Dictionary<string, string>
    {
        [SessionFinance.Particular] = "Particular",
        [SessionFinance.Convenio] = "Convênio",
    };

    private static readonly IReadOnlyDictionary<string, string> Statuses = new Dictionary<string, string>
    {
        [SessionFinance.Pending] = "A receber",
        [SessionFinance.Paid] = "Pago",
        [SessionFinance.Exempt] = "Isento",
    };

    private static readonly IReadOnlyDictionary<string, string> Methods = new Dictionary<string, string>
    {
        ["pix"] = "Pix",
        ["cash"] = "Dinheiro",
        ["card"] = "Cartão",
        ["transfer"] = "Transferência",
    };

    private static readonly IReadOnlyDictionary<string, string> GuideStatuses = new Dictionary<string, string>
    {
        ["draft"] = "Rascunho",
        ["ready"] = "Pronta",
        ["submitted"] = "Enviada",
        ["paid"] = "Paga",
        ["denied"] = "Glosada",
    };

    public const string NoGuide = "Sem guia";

    public static string Render(IEnumerable<FinanceCsvRow> rows)
    {
        var text = new StringBuilder(Header).Append("\r\n");
        foreach (var row in rows)
        {
            text.Append(string.Join(';',
                Date(row.Date),
                Cell(row.PatientName),
                Label(Types, row.BillingType),
                row.PriceCents is { } cents ? Money(cents) : "",
                row.PaymentStatus is null ? "" : Label(Statuses, row.PaymentStatus),
                row.PaidOn is { } paid ? Date(paid) : "",
                row.PaymentMethod is null ? "" : Label(Methods, row.PaymentMethod),
                GuideLabel(row))).Append("\r\n");
        }
        return text.ToString();
    }

    // The file's bytes: the BOM first, so Excel opens the accents right.
    public static byte[] Build(IEnumerable<FinanceCsvRow> rows) =>
        [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(Render(rows))];

    // 123456 cents -> "1234,56" (no thousands separator: the spreadsheet reads it as a number).
    public static string Money(long cents) =>
        $"{(cents < 0 ? "-" : "")}{Math.Abs(cents) / 100}," + (Math.Abs(cents) % 100).ToString("00", Invariant);

    public static string Date(DateOnly date) => date.ToString("dd/MM/yyyy", Invariant);

    // Only a convenio session has a guide column: its status, or "Sem guia".
    private static string GuideLabel(FinanceCsvRow row) =>
        row.BillingType != SessionFinance.Convenio ? "" : row.GuideStatus is null ? NoGuide : Label(GuideStatuses, row.GuideStatus);

    private static string Label(IReadOnlyDictionary<string, string> labels, string key) => labels.TryGetValue(key, out var label) ? label : key;

    // Quoted when it holds the separator, a quote or a line break; a leading =, +, - or @ is defused so a spreadsheet never
    // reads a name as a formula.
    private static string Cell(string value)
    {
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@')
        {
            value = "'" + value;
        }
        return value.IndexOfAny([';', '"', '\r', '\n']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }
}
