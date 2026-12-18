using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Anamnys.Server.Finance;

// design/specs/2026-12-17-session-receipts-design.md §2: the payment comprovante, without fiscal value. Council is the display
// form ("CRP 06/12345") or null; the CPFs are bare digits. Payer* is set only when the patient has a payer; the patient's own CPF
// is shown when there is none.
public sealed record ComprovanteModel(
    string ProviderName, string? Council, string PatientName, string? PatientCpf, string? PayerName, string? PayerCpf,
    IReadOnlyList<ComprovanteLine> Lines, string PracticeCity, DateOnly Today)
{
    public long TotalCents => Lines.Sum(l => (long)(l.PriceCents ?? 0));

    public string FileName => $"comprovante-{Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.pdf";
}

public sealed record ComprovanteLine(DateOnly Date, int? PriceCents, string? PaymentMethod, DateOnly PaidOn);

public static class ComprovantePdf
{
    public const string ContentType = "application/pdf";

    public const string Footer =
        "Comprovante de pagamento sem valor fiscal. Para dedução no Imposto de Renda, utilize o recibo emitido pelo Receita Saúde.";

    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public static string Money(long cents) => (cents / 100m).ToString("C", PtBr);

    public static string Day(DateOnly date) => date.ToString("dd/MM/yyyy", PtBr);

    public static string MethodLabel(string? method) => method switch
    {
        "pix" => "Pix",
        "cash" => "Dinheiro",
        "card" => "Cartão",
        "transfer" => "Transferência",
        _ => "",
    };

    public static string PlaceAndDate(string city, DateOnly today)
    {
        var date = today.ToString("dd 'de' MMMM 'de' yyyy", PtBr);
        return city.Length > 0 ? $"{city}, {date}" : date;
    }

    public static byte[] Render(ComprovanteModel m) =>
        Document.Create(container => container.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(2, Unit.Centimetre);
            page.DefaultTextStyle(t => t.FontSize(11));

            page.Content().Column(col =>
            {
                col.Spacing(6);
                col.Item().AlignCenter().PaddingBottom(10).Text("COMPROVANTE DE PAGAMENTO").FontSize(16).Bold();
                Line(col, "Profissional", m.Council is null ? m.ProviderName : $"{m.ProviderName}, {m.Council}");
                Line(col, "Paciente", m.PatientName);
                if (m.PayerName is not null && m.PayerCpf is not null)
                {
                    Line(col, "Pago por", $"{m.PayerName}, CPF {Cpf.Format(m.PayerCpf)}");
                }
                else if (m.PatientCpf is not null)
                {
                    Line(col, "CPF do paciente", Cpf.Format(m.PatientCpf));
                }

                col.Item().PaddingTop(10).Table(table =>
                {
                    table.ColumnsDefinition(c =>
                    {
                        c.RelativeColumn(2);
                        c.RelativeColumn(2);
                        c.RelativeColumn(2.5f);
                        c.RelativeColumn(2);
                    });
                    Header(table, "Data da sessão");
                    Header(table, "Valor");
                    Header(table, "Forma de pagamento");
                    Header(table, "Pago em");
                    foreach (var line in m.Lines)
                    {
                        Cell(table, Day(line.Date));
                        Cell(table, line.PriceCents is { } cents ? Money(cents) : "");
                        Cell(table, MethodLabel(line.PaymentMethod));
                        Cell(table, Day(line.PaidOn));
                    }
                });
                col.Item().PaddingTop(4).AlignRight().Text(t =>
                {
                    t.Span("Total: ").SemiBold();
                    t.Span(Money(m.TotalCents)).SemiBold();
                });
                col.Item().PaddingTop(24).Text(PlaceAndDate(m.PracticeCity, m.Today));
            });

            page.Footer().Text(Footer).FontSize(9);
        })).GeneratePdf();

    private static void Header(TableDescriptor table, string text) =>
        table.Cell().BorderBottom(1).BorderColor(Colors.Grey.Medium).PaddingVertical(3).Text(text).FontSize(10).SemiBold();

    private static void Cell(TableDescriptor table, string text) =>
        table.Cell().BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2).PaddingVertical(3).PaddingRight(4).Text(text).FontSize(10);

    private static void Line(ColumnDescriptor col, string label, string value) =>
        col.Item().Text(t =>
        {
            t.Span($"{label}: ").SemiBold();
            t.Span(value);
        });
}
