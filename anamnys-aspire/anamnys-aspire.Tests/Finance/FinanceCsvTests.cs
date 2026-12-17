using System.Text;
using Anamnys.Server.Finance;
using FluentAssertions;

namespace Anamnys.Tests.Finance;

// design/specs/2026-12-15-session-finance-design.md §3: the CSV is pure text, so every rule is checked here without a database.
public class FinanceCsvTests
{
    private static FinanceCsvRow Row(
        string patient = "Ana Silva", string type = "particular", int? cents = 15000, string? status = "pending", DateOnly? paidOn = null,
        string? method = null, string? guide = null, DateOnly? date = null) =>
        new(date ?? new DateOnly(2026, 11, 3), patient, type, cents, status, paidOn, method, guide);

    private static string[] Lines(params FinanceCsvRow[] rows) => FinanceCsv.Render(rows).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public void Build_StartsWithTheUtf8Bom()
    {
        // Arrange
        // Act
        var bytes = FinanceCsv.Build([Row()]);

        // Assert
        bytes.Take(3).Should().Equal(0xEF, 0xBB, 0xBF);
        Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3).Should().StartWith("Data;Paciente;Tipo;Valor;Situação;Pago em;Forma;Guia\r\n");
    }

    [Fact]
    public void Render_Header_IsExact_AndAnEmptyMonthIsOnlyTheHeader()
    {
        // Arrange
        // Act
        var lines = Lines();

        // Assert
        lines.Should().Equal("Data;Paciente;Tipo;Valor;Situação;Pago em;Forma;Guia");
    }

    [Theory]
    [InlineData(123456, "1234,56")]
    [InlineData(15000, "150,00")]
    [InlineData(5, "0,05")]
    [InlineData(0, "0,00")]
    [InlineData(100, "1,00")]
    [InlineData(10_000_000, "100000,00")]
    [InlineData(989_999_999_901L, "9899999999,01")]
    public void Money_UsesTheDecimalCommaWithoutThousandsSeparator(long cents, string expected) =>
        FinanceCsv.Money(cents).Should().Be(expected);

    [Fact]
    public void Render_ParticularPaid_UsesPortugueseLabelsAndDdMmYyyyDates()
    {
        // Arrange
        var row = Row(cents: 123456, status: "paid", paidOn: new DateOnly(2026, 12, 5), method: "transfer");

        // Act
        var lines = Lines(row);

        // Assert
        lines[1].Should().Be("03/11/2026;Ana Silva;Particular;1234,56;Pago;05/12/2026;Transferência;");
    }

    [Theory]
    [InlineData("pending", "A receber")]
    [InlineData("paid", "Pago")]
    [InlineData("exempt", "Isento")]
    public void Render_PaymentStatusLabels(string status, string label) =>
        Lines(Row(status: status, paidOn: status == "paid" ? new DateOnly(2026, 11, 4) : null, method: status == "paid" ? "pix" : null))[1]
            .Split(';')[4].Should().Be(label);

    [Theory]
    [InlineData("pix", "Pix")]
    [InlineData("cash", "Dinheiro")]
    [InlineData("card", "Cartão")]
    [InlineData("transfer", "Transferência")]
    public void Render_PaymentMethodLabels(string method, string label) =>
        Lines(Row(status: "paid", paidOn: new DateOnly(2026, 11, 4), method: method))[1].Split(';')[6].Should().Be(label);

    [Theory]
    [InlineData("draft", "Rascunho")]
    [InlineData("ready", "Pronta")]
    [InlineData("submitted", "Enviada")]
    [InlineData("paid", "Paga")]
    [InlineData("denied", "Glosada")]
    public void Render_ConvenioGuideStatusLabels(string status, string label)
    {
        // Arrange
        var row = Row(type: "convenio", cents: 15000, status: null, guide: status);

        // Act
        var cells = Lines(row)[1].Split(';');

        // Assert
        cells[2].Should().Be("Convênio");
        cells[3].Should().Be("150,00");
        cells[4].Should().BeEmpty();
        cells[7].Should().Be(label);
    }

    [Fact]
    public void Render_ConvenioWithoutAGuide_SaysSemGuia_AndWithoutValueLeavesItEmpty()
    {
        // Arrange
        var row = Row(type: "convenio", cents: null, status: null, guide: null);

        // Act
        var cells = Lines(row)[1].Split(';');

        // Assert
        cells[3].Should().BeEmpty();
        cells[7].Should().Be("Sem guia");
    }

    [Fact]
    public void Render_ParticularWithoutPrice_HasAnEmptyValue() =>
        Lines(Row(cents: null))[1].Should().Be("03/11/2026;Ana Silva;Particular;;A receber;;;");

    [Fact]
    public void Render_NameWithTheSeparatorOrAQuote_IsQuoted()
    {
        // Arrange
        var rows = new[] { Row(patient: "Silva; Ana"), Row(patient: "Ana \"Nina\" Souza") };

        // Act
        var lines = Lines(rows);

        // Assert
        lines[1].Should().StartWith("03/11/2026;\"Silva; Ana\";Particular;");
        lines[2].Should().StartWith("03/11/2026;\"Ana \"\"Nina\"\" Souza\";Particular;");
    }

    [Fact]
    public void Render_NameStartingLikeAFormula_IsDefused() =>
        Lines(Row(patient: "=SOMA(A1)"))[1].Should().StartWith("03/11/2026;'=SOMA(A1);");
}
