using System.Globalization;
using System.IO.Compression;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Anamnys.Server.Tiss;

// The filled SP/SADT guide (design/specs/2026-11-28-tiss-guides-design.md §3 "Batches"), laid out like the paper guide of the
// TISS contingency plan (Componente de Conteúdo e Estrutura, "Guia de Serviço Profissional / Serviço Auxiliar de Diagnóstico e
// Terapia - SP/SADT"): the same numbered fields, filled from the same data as the XML. Fields the guide does not use stay blank;
// signatures are lines to sign on paper. One PDF per guide; a batch's PDFs go into one ZIP.
public static class GuidePdf
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public static byte[] Render(TissBatchData batch, TissGuideData guide) =>
        Document.Create(container => container.Page(page =>
        {
            var p = batch.Provider;
            page.Size(PageSizes.A4.Landscape());
            page.Margin(1, Unit.Centimetre);
            page.DefaultTextStyle(t => t.FontSize(8));

            page.Header().Row(row =>
            {
                row.RelativeItem().Column(col =>
                {
                    col.Item().Text(batch.Insurer.Name).FontSize(10).SemiBold();
                    col.Item().Text("GUIA DE SERVIÇO PROFISSIONAL / SERVIÇO AUXILIAR DE DIAGNÓSTICO E TERAPIA - SP/SADT").FontSize(11).SemiBold();
                });
                row.ConstantItem(200).Element(c => Field(c, "2 - Nº Guia no Prestador", guide.GuideNumber));
            });

            page.Content().PaddingVertical(6).Column(col =>
            {
                col.Spacing(4);
                col.Item().Row(r =>
                {
                    r.RelativeItem().Element(c => Field(c, "1 - Registro ANS", batch.Insurer.AnsRegistry));
                    r.RelativeItem().Element(c => Field(c, "3 - Número da Guia Principal", ""));
                    r.RelativeItem().Element(c => Field(c, "4 - Data da Autorização", guide.AuthorizationDate is { } granted ? Date(granted) : ""));
                    r.RelativeItem().Element(c => Field(c, "5 - Senha", guide.AuthorizationNumber ?? ""));
                    r.RelativeItem().Element(c => Field(c, "7 - Número da Guia Atribuído pela Operadora", ""));
                });

                col.Item().Text("Dados do Beneficiário").SemiBold();
                col.Item().Row(r =>
                {
                    r.RelativeItem(2).Element(c => Field(c, "8 - Número da Carteira", guide.CardNumber));
                    r.RelativeItem(3).Element(c => Field(c, "10 - Nome", guide.PatientName));
                    r.RelativeItem().Element(c => Field(c, "12 - Atendimento a RN", TissXmlBuilder.NotNewborn));
                });

                col.Item().Text("Dados do Solicitante").SemiBold();
                col.Item().Row(r =>
                {
                    r.RelativeItem(2).Element(c => Field(c, "13 - Código na Operadora", p.ProviderCode));
                    r.RelativeItem(3).Element(c => Field(c, "14 - Nome do Contratado", p.Name));
                });
                col.Item().Row(r =>
                {
                    r.RelativeItem(3).Element(c => Field(c, "15 - Nome do Profissional Solicitante", p.Name));
                    r.RelativeItem().Element(c => Field(c, "16 - Conselho Profissional", $"{p.CouncilCode} ({p.CouncilLabel})"));
                    r.RelativeItem().Element(c => Field(c, "17 - Número no Conselho", p.CouncilNumber));
                    r.RelativeItem().Element(c => Field(c, "18 - UF", p.UfAcronym));
                    r.RelativeItem().Element(c => Field(c, "19 - Código CBO", p.Cbo));
                });

                col.Item().Text("Dados da Solicitação").SemiBold();
                col.Item().Row(r =>
                {
                    r.RelativeItem().Element(c => Field(c, "21 - Caráter do Atendimento", TissXmlBuilder.ElectiveCare + " (eletiva)"));
                    r.RelativeItem().Element(c => Field(c, "22 - Data da Solicitação", ""));
                    r.RelativeItem(2).Element(c => Field(c, "23 - Indicação Clínica", ""));
                });

                col.Item().Text("Dados do Contratado Executante").SemiBold();
                col.Item().Row(r =>
                {
                    r.RelativeItem(2).Element(c => Field(c, "29 - Código na Operadora", p.ProviderCode));
                    r.RelativeItem(3).Element(c => Field(c, "30 - Nome do Contratado", p.Name));
                    r.RelativeItem().Element(c => Field(c, "31 - Código CNES", TissXmlBuilder.NoCnes));
                });

                col.Item().Text("Dados do Atendimento").SemiBold();
                col.Item().Row(r =>
                {
                    r.RelativeItem().Element(c => Field(c, "32 - Tipo de Atendimento",
                        guide.CareType == TissXmlBuilder.Consultation ? guide.CareType + " (consulta)" : guide.CareType + " (outras terapias)"));
                    r.RelativeItem().Element(c => Field(c, "33 - Indicação de Acidente", TissXmlBuilder.NotAnAccident + " (não acidente)"));
                    r.RelativeItem().Element(c => Field(c, "34 - Tipo de Consulta", guide.ConsultationType switch
                    {
                        TissXmlBuilder.FirstConsultation => guide.ConsultationType + " (primeira)",
                        TissXmlBuilder.FollowUpConsultation => guide.ConsultationType + " (seguimento)",
                        _ => "",
                    }));
                    r.RelativeItem().Element(c => Field(c, "91 - Regime de Atendimento", RegimeLabel(guide.Regime)));
                });

                col.Item().Text("Dados da Execução / Procedimentos e Exames Realizados").SemiBold();
                col.Item().Table(table =>
                {
                    table.ColumnsDefinition(c =>
                    {
                        c.ConstantColumn(60);
                        c.ConstantColumn(40);
                        c.ConstantColumn(60);
                        c.RelativeColumn();
                        c.ConstantColumn(40);
                        c.ConstantColumn(55);
                        c.ConstantColumn(70);
                        c.ConstantColumn(70);
                    });
                    table.Header(header =>
                    {
                        foreach (var h in new[] { "36 - Data", "39 - Tabela", "40 - Código", "41 - Descrição", "42 - Qtde.", "45 - Fator", "46 - Valor Unitário (R$)", "47 - Valor Total (R$)" })
                        {
                            header.Cell().BorderBottom(0.5f).Text(h).FontSize(7).SemiBold();
                        }
                    });
                    table.Cell().Text(Date(guide.ServiceDate));
                    table.Cell().Text(guide.TussTable);
                    table.Cell().Text(guide.ProcedureCode);
                    table.Cell().Text(guide.ProcedureDescription);
                    table.Cell().Text(guide.Quantity.ToString(PtBr));
                    table.Cell().Text(Money(TissXmlBuilder.NoReduction));
                    table.Cell().Text(Money(guide.UnitValue));
                    table.Cell().Text(Money(guide.Total));
                });

                col.Item().Text("Identificação do(s) Profissional(is) Executante(s)").SemiBold();
                col.Item().Row(r =>
                {
                    r.RelativeItem(2).Element(c => Field(c, "50 - Código na Operadora/CPF", p.ProviderCode));
                    r.RelativeItem(3).Element(c => Field(c, "51 - Nome do Profissional", p.Name));
                    r.RelativeItem().Element(c => Field(c, "52 - Conselho", p.CouncilCode));
                    r.RelativeItem().Element(c => Field(c, "53 - Número no Conselho", p.CouncilNumber));
                    r.RelativeItem().Element(c => Field(c, "54 - UF", p.UfAcronym));
                    r.RelativeItem().Element(c => Field(c, "55 - Código CBO", p.Cbo));
                });

                col.Item().Row(r =>
                {
                    r.RelativeItem().Element(c => Field(c, "59 - Total de Procedimentos (R$)", Money(guide.Total)));
                    r.RelativeItem().Element(c => Field(c, "65 - Total Geral (R$)", Money(guide.Total)));
                });

                col.Item().PaddingTop(16).Row(r =>
                {
                    r.Spacing(12);
                    foreach (var label in new[] { "66 - Assinatura do Responsável pela Autorização", "67 - Assinatura do Beneficiário ou Responsável", "68 - Assinatura do Contratado" })
                    {
                        r.RelativeItem().BorderTop(0.5f).PaddingTop(2).Text(label).FontSize(7);
                    }
                });
            });

            page.Footer().Text($"Lote {batch.BatchNumber} · Padrão TISS {TissStandard.Version}").FontSize(7);
        })).GeneratePdf();

    public static byte[] Zip(TissBatchData batch)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var guide in batch.Guides)
            {
                var entry = archive.CreateEntry($"guia-{SafeName(guide.GuideNumber)}.pdf", CompressionLevel.Optimal);
                using var stream = entry.Open();
                stream.Write(Render(batch, guide));
            }
        }
        return buffer.ToArray();
    }

    private static void Field(IContainer container, string label, string value) =>
        container.Border(0.5f).Padding(3).Column(c =>
        {
            c.Item().Text(label).FontSize(6).FontColor(Colors.Grey.Darken2);
            c.Item().Text(value.Length == 0 ? " " : value).FontSize(9);
        });

    private static string RegimeLabel(string regime) => regime switch
    {
        TissXmlBuilder.Home => regime + " (domiciliar)",
        TissXmlBuilder.Telehealth => regime + " (telessaúde)",
        _ => regime + " (ambulatorial)",
    };

    private static string Date(DateOnly date) => date.ToString("dd/MM/yyyy", PtBr);

    private static string Money(decimal value) => value.ToString("#,##0.00", PtBr);

    private static string SafeName(string value) =>
        new(value.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
}
