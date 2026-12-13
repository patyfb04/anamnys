using Anamnys.Server.Data.Entities;
using Anamnys.Server.DocumentReading;
using Anamnys.Server.SafetyPlans;
using FluentAssertions;
using QuestPDF.Infrastructure;

namespace Anamnys.Tests.SafetyPlans;

// design/specs/2026-12-12-safety-plan-design.md §3 PDF: the patient's copy of a signed version. Pure: rendered in memory and
// read back with PdfPig.
public class SafetyPlanPdfTests
{
    private static readonly DateTimeOffset Signed = new(2026, 12, 12, 15, 30, 0, TimeSpan.Zero);

    static SafetyPlanPdfTests() => QuestPDF.Settings.License = LicenseType.Community;

    private static SafetyPlanPdfModel Model(IReadOnlyList<SafetyPlanContact>? contacts = null, string warningSigns = "Isolamento e insônia.") =>
        new("Ana Silva", "Dra. Teste", "123456/06", 2, Signed, warningSigns, "Caminhar pelo bairro.",
            contacts ?? [new("CVV", "188", "Centro de Valorização da Vida, 24 horas"), new("CAPS de referência", null, null)],
            "Medicamentos guardados pela família.", new DateOnly(2027, 1, 15));

    [Fact]
    public void Render_SignedVersion_WritesTitlePatientProfessionalSectionsAndReviewDate()
    {
        // Arrange
        var model = Model();

        // Act
        var pdf = SafetyPlanPdf.Render(model);

        // Assert
        System.Text.Encoding.ASCII.GetString(pdf[..5]).Should().Be("%PDF-");
        var text = string.Join("\n", PdfTextReader.Read(pdf, 5, TestContext.Current.CancellationToken).Pages.Select(p => p.Text));
        text.Should().Contain("PLANO DE SEGURANÇA");
        text.Should().Contain("Ana Silva");
        text.Should().Contain("Dra. Teste").And.Contain("CRP 123456/06");
        text.Should().Contain("Versão: 2");
        text.Should().Contain("12/12/2026");
        text.Should().Contain("Sinais de alerta").And.Contain("Isolamento e insônia.");
        text.Should().Contain("Estratégias de enfrentamento").And.Contain("Caminhar pelo bairro.");
        text.Should().Contain("Pessoas e serviços para contato").And.Contain("CVV — 188 — Centro de Valorização da Vida, 24 horas");
        text.Should().Contain("Restrição de meios").And.Contain("Medicamentos guardados pela família.");
        text.Should().Contain("15/01/2027");
    }

    [Fact]
    public void Render_EmptySectionAndNoContacts_SaysNotFilled()
    {
        // Arrange
        var model = Model(contacts: [], warningSigns: "");

        // Act
        var pdf = SafetyPlanPdf.Render(model);

        // Assert
        var text = string.Join("\n", PdfTextReader.Read(pdf, 5, TestContext.Current.CancellationToken).Pages.Select(p => p.Text));
        text.Should().Contain("Não preenchido.");
    }

    [Theory]
    [InlineData("CVV", "188", "24 horas", "CVV — 188 — 24 horas")]
    [InlineData("SAMU", "192", null, "SAMU — 192")]
    [InlineData("CAPS de referência", null, null, "CAPS de referência")]
    [InlineData("Irmã", null, "à noite", "Irmã — à noite")]
    public void ContactLine_LeavesOutEmptyParts(string name, string? phone, string? note, string expected)
    {
        // Arrange
        var contact = new SafetyPlanContact(name, phone, note);

        // Act
        var line = SafetyPlanPdf.ContactLine(contact);

        // Assert
        line.Should().Be(expected);
    }
}
