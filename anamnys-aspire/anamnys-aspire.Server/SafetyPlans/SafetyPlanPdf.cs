using System.Globalization;
using Anamnys.Server.Data.Entities;
using Anamnys.Server.Profile;
using QuestPDF.Fluent;
using QuestPDF.Helpers;

namespace Anamnys.Server.SafetyPlans;

public sealed record SafetyPlanPdfModel(
    string PatientName, string ProviderName, string Crp, int Version, DateTimeOffset SignedAt, string WarningSigns,
    string CopingStrategies, IReadOnlyList<SafetyPlanContact> Contacts, string MeansRestriction, DateOnly? ReviewOn);

// The patient's copy of a signed version (design/specs/2026-12-12-safety-plan-design.md §3 PDF). Same page as DocumentPdf
// (A4, 2 cm margins, 11 pt); generated on request and never stored.
public static class SafetyPlanPdf
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly TimeZoneInfo Practice = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
    private const string Empty = "Não preenchido.";

    public static byte[] Render(SafetyPlanPdfModel m) =>
        Document.Create(container => container.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(2, QuestPDF.Infrastructure.Unit.Centimetre);
            page.DefaultTextStyle(t => t.FontSize(11));

            var signedLocal = TimeZoneInfo.ConvertTime(m.SignedAt, Practice).DateTime;
            var council = ProfessionalCouncil.Display(m.Crp);

            page.Content().PaddingVertical(12).Column(col =>
            {
                col.Spacing(10);
                col.Item().AlignCenter().PaddingBottom(8).Text("PLANO DE SEGURANÇA").FontSize(16).Bold();
                Line(col, "Paciente", m.PatientName);
                Line(col, "Profissional", $"{m.ProviderName}, {council}");
                Line(col, "Versão", m.Version.ToString(CultureInfo.InvariantCulture));
                Line(col, "Assinado em", signedLocal.ToString("dd/MM/yyyy", PtBr));

                Section(col, "Sinais de alerta", m.WarningSigns);
                Section(col, "Estratégias de enfrentamento", m.CopingStrategies);
                col.Item().PaddingTop(6).Text("Pessoas e serviços para contato").SemiBold();
                if (m.Contacts.Count == 0)
                {
                    col.Item().Text(Empty);
                }
                foreach (var contact in m.Contacts)
                {
                    col.Item().Text($"• {ContactLine(contact)}");
                }
                Section(col, "Restrição de meios", m.MeansRestriction);
                Line(col, "Revisão prevista para", m.ReviewOn?.ToString("dd/MM/yyyy", PtBr) ?? "Não definida");

                col.Item().PaddingTop(16).Text(
                    $"Assinado eletronicamente no Anamnys por {m.ProviderName}, {council}, em {signedLocal.ToString("dd/MM/yyyy HH:mm", PtBr)}.");
            });

            page.Footer().Row(row =>
            {
                row.RelativeItem().Text($"{m.ProviderName} · {council}").FontSize(9);
                row.RelativeItem().AlignRight().Text(t =>
                {
                    t.DefaultTextStyle(s => s.FontSize(9));
                    t.Span("Página ");
                    t.CurrentPageNumber();
                    t.Span(" de ");
                    t.TotalPages();
                });
            });
        })).GeneratePdf();

    // "Nome — telefone — observação", leaving out the parts that are empty.
    public static string ContactLine(SafetyPlanContact contact) =>
        string.Join(" — ", new[] { contact.Name, contact.Phone, contact.Note }.Where(part => !string.IsNullOrWhiteSpace(part)));

    private static void Line(ColumnDescriptor col, string label, string value) =>
        col.Item().Text(t =>
        {
            t.Span($"{label}: ").SemiBold();
            t.Span(value);
        });

    private static void Section(ColumnDescriptor col, string heading, string text)
    {
        col.Item().PaddingTop(6).Text(heading).SemiBold();
        col.Item().Text(string.IsNullOrWhiteSpace(text) ? Empty : text);
    }
}
