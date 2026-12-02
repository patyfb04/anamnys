using Anamnys.Server.Documents;
using Anamnys.Server.Profile;
using Anamnys.Server.RecordingConsents;
using FluentAssertions;

namespace Anamnys.Tests.Profile;

// The provider's professional council (design/specs/2026-11-28-tiss-guides-design.md §2-3): a psychologist's records keep
// saying "CRP 06/12345" exactly as before; a physiotherapist's say "CREFITO …".
public class ProfessionalCouncilTests
{
    [Theory]
    [InlineData("CRP", "CRP")]
    [InlineData("CREFITO", "CREFITO")]
    [InlineData(null, "CRP")]
    public void CouncilLabel_OfAType_IsItsAcronym(string? type, string expected)
    {
        // Act
        var label = ProfessionalCouncil.CouncilLabel(type);

        // Assert
        label.Should().Be(expected);
    }

    [Theory]
    [InlineData("CRP", "12345", "06", "12345/06")]
    [InlineData("CREFITO", "123456-F", "3", "CREFITO 123456-F/3")]
    [InlineData(null, null, null, null)]
    [InlineData("CRP", null, "06", null)]
    [InlineData("CRM", "12345", "SP", null)]
    public void Registration_OfACouncil_KeepsTheCrpFormatAndNamesOtherCouncils(string? type, string? number, string? state, string? expected)
    {
        // Act
        var registration = ProfessionalCouncil.Registration(type, number, state);

        // Assert
        registration.Should().Be(expected);
    }

    [Theory]
    [InlineData("12345/06", "CRP 12345/06")]
    [InlineData("CREFITO 123456-F/3", "CREFITO 123456-F/3")]
    [InlineData("", "CRP não informado")]
    public void Display_OfAStoredRegistration_PrintsTheCouncilAcronym(string stored, string expected)
    {
        // Act
        var text = ProfessionalCouncil.Display(stored);

        // Assert
        text.Should().Be(expected);
    }

    [Theory]
    [InlineData("MentalHealth", "251510")]
    [InlineData("PhysicalTherapy", "223605")]
    [InlineData("Other", null)]
    public void DefaultCbo_OfASpecialty_IsTheOfficialCode(string specialty, string? expected)
    {
        // Act
        var cbo = ProfessionalCouncil.DefaultCbo(specialty);

        // Assert
        cbo.Should().Be(expected);
    }

    [Fact]
    public void ConsentTerm_Psychologist_NamesThePsychologistAndTheCrp()
    {
        // Arrange
        var data = new ConsentTermData("Ana Silva", new DateOnly(1990, 1, 2), false, "Dra. Paula", "CRP", "12345", "06", "São Paulo", null);

        // Act
        var text = ConsentTerm.Render(ConsentTerm.CurrentVersion, data);

        // Assert
        text.Should().Contain("Profissional: Dra. Paula, psicólogo(a), CRP 12345/06.");
    }

    [Fact]
    public void ConsentTerm_Physiotherapist_NamesThePhysiotherapistAndTheCrefito()
    {
        // Arrange
        var data = new ConsentTermData("Ana Silva", new DateOnly(1990, 1, 2), false, "Dr. Rui", "CREFITO", "123456-F", "3", "São Paulo", null);

        // Act
        var text = ConsentTerm.Render(ConsentTerm.CurrentVersion, data);

        // Assert
        text.Should().Contain("Profissional: Dr. Rui, fisioterapeuta, CREFITO 123456-F/3.");
        text.Should().NotContain("CRP");
    }

    [Fact]
    public void ConsentTerm_NoCouncil_SaysTheCrpIsMissing()
    {
        // Act
        var council = ConsentTerm.Council(null, null, null);

        // Assert
        council.Should().Be("CRP não informado");
    }

    [Theory]
    [InlineData("12345/06", "CRP", "12345/06")]
    [InlineData("CREFITO 123456-F/3", "CREFITO", "123456-F/3")]
    public void DocumentIdentification_OfARelatorio_LabelsTheRegistrationWithItsCouncil(string stored, string label, string number)
    {
        // Act
        var (_, lines) = DocumentSections.Identification("relatorio", new Dictionary<string, string>(), [], "Dra. Paula", stored, "Ana Silva");

        // Assert
        lines.Should().ContainEquivalentOf(new DocumentPdfLine(label, number));
    }

    [Theory]
    [InlineData("CRP", "CREFITO", null, "251510", "223605")]
    [InlineData("CREFITO", "CRP", null, "223605", "251510")]
    [InlineData("CRP", "CRP", null, "251520", "251520")]
    [InlineData("CRP", "CRP", "251545", "251520", "251545")]
    [InlineData(null, "CREFITO", null, null, "223605")]
    [InlineData("CRP", "CRP", null, null, "251510")]
    [InlineData("CRP", null, null, "251510", "251510")]
    public void ResolveCbo_FollowsTheCouncil_AndNeverClearsWithoutARequest(
        string? previous, string? next, string? requested, string? current, string? expected)
    {
        // Act
        var cbo = ProfessionalCouncil.ResolveCbo(previous, next, requested, current);

        // Assert
        cbo.Should().Be(expected);
    }

    [Theory]
    [InlineData("CRP")]
    [InlineData("CREFITO")]
    public void CboOptions_AreSixDigitCodesIncludingTheDefault(string type)
    {
        // Act
        var options = ProfessionalCouncil.CboOptions(type);

        // Assert
        options.Should().OnlyContain(o => ProfessionalCouncil.IsCbo(o.Code));
        options.Select(o => o.Code).Should().Contain(ProfessionalCouncil.DefaultCboFor(type));
    }

    [Fact]
    public void ConsentTerm_ClauseSix_Psychologist_KeepsTheOriginalText()
    {
        // Arrange
        var data = new ConsentTermData("Ana Silva", new DateOnly(1990, 1, 2), false, "Dra. Paula", "CRP", "12345", "06", "São Paulo", null);

        // Act
        var text = ConsentTerm.Render(ConsentTerm.CurrentVersion, data);

        // Assert
        text.Should().Contain(
            "6. O que é guardado\n"
            + "A transcrição, usada apenas como material de apoio e nunca exportada nem compartilhada, e o registro clínico assinado, "
            + "que é o documento oficial. Ambos são guardados pelo prazo de guarda do prontuário (no mínimo 5 anos, conforme o "
            + "Conselho Federal de Psicologia).\n");
    }

    [Fact]
    public void ConsentTerm_ClauseSix_Physiotherapist_CitesTheCoffito()
    {
        // Arrange
        var data = new ConsentTermData("Ana Silva", new DateOnly(1990, 1, 2), false, "Dr. Rui", "CREFITO", "123456-F", "3", "São Paulo", null);

        // Act
        var text = ConsentTerm.Render(ConsentTerm.CurrentVersion, data);

        // Assert
        text.Should().Contain("no mínimo 5 anos, conforme as normas do Conselho Federal de Fisioterapia e Terapia Ocupacional (COFFITO)).");
        text.Should().NotContain("Conselho Federal de Psicologia").And.NotContain("CFP");
    }
}
