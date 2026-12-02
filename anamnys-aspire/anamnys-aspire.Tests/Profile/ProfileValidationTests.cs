using Anamnys.Server.Profile;
using FluentAssertions;

namespace Anamnys.Tests.Profile;

public class ProfileValidationTests
{
    private static readonly DateOnly Today = new(2026, 9, 26);

    private static UpdateProviderProfileRequest Provider(
        string? name = "Ana Souza", string? type = null, string? number = null, string? state = null, string? cbo = null, string? city = null) =>
        new(name, type, number, state, cbo, city);

    [Theory]
    [InlineData("CRP", "06/12345", "SP", "251510")]
    [InlineData("CREFITO", "123456-F", "3", "223605")]
    public void Validate_WhenProviderRequestIsComplete_ReturnsNoErrors(string type, string number, string state, string cbo)
    {
        // Arrange
        var request = Provider(type: type, number: number, state: state, cbo: cbo);

        // Act
        var errors = request.Validate();

        // Assert
        errors.Should().BeEmpty();
    }

    [Theory]
    [InlineData("SP", true)]
    [InlineData(" rj ", true)]
    [InlineData(null, true)]
    [InlineData("06", false)]
    [InlineData("XX", false)]
    [InlineData("São Paulo", false)]
    public void Validate_CouncilUf_AcceptsOnlyAStateAcronym(string? uf, bool valid)
    {
        // Arrange
        var request = Provider(type: "CRP", number: "12345", state: "06", cbo: "251510") with { CouncilUf = uf };

        // Act
        var errors = request.Validate();

        // Assert
        errors.ContainsKey("councilUf").Should().Be(!valid);
        if (valid && uf is not null)
        {
            request.CleanCouncilUf.Should().Be(uf.Trim().ToUpperInvariant());
        }
    }

    [Theory]
    [InlineData("251520")]
    [InlineData("251505")]
    public void Validate_CrpCboOutsideTheTissDomain_IsRefused(string cbo)
    {
        // Arrange
        var request = Provider(type: "CRP", number: "12345", state: "06", cbo: cbo);

        // Act
        var errors = request.Validate();

        // Assert
        errors.Should().ContainKey("cboCode");
    }

    [Fact]
    public void Validate_WhenProviderHasNoCouncil_ReturnsNoErrors()
    {
        // Arrange
        var request = Provider(type: " ", state: " ");

        // Act
        var errors = request.Validate();

        // Assert
        errors.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void Validate_WhenProviderNameIsBlank_ReportsName(string? name)
    {
        // Arrange
        var request = Provider(name: name);

        // Act
        var errors = request.Validate();

        // Assert
        errors.Should().ContainKey("name");
    }

    [Fact]
    public void Validate_WhenProviderNameIsTooLong_ReportsName()
    {
        // Arrange
        var request = Provider(name: new string('a', 256));

        // Act
        var errors = request.Validate();

        // Assert
        errors.Should().ContainKey("name");
    }

    [Fact]
    public void Validate_WhenOnlyCouncilTypeAndNumberAreSet_ReportsCouncilState()
    {
        // Arrange
        var request = Provider(type: "CRP", number: "06/12345");

        // Act
        var errors = request.Validate();

        // Assert
        errors.Keys.Should().Equal("councilState");
        errors["councilState"].Should().Equal("Informe a região do CRP.");
    }

    [Fact]
    public void Validate_WhenANumberHasNoCouncilType_ReportsCouncilType()
    {
        // Arrange
        var request = Provider(number: "06/12345", state: "SP");

        // Act
        var errors = request.Validate();

        // Assert
        errors.Keys.Should().Equal("councilType");
    }

    [Fact]
    public void Validate_WhenCrefitoHasNoNumber_NamesTheCrefito()
    {
        // Arrange
        var request = Provider(type: "CREFITO", state: "3");

        // Act
        var errors = request.Validate();

        // Assert
        errors["councilNumber"].Should().Equal("Informe o número do CREFITO.");
    }

    [Fact]
    public void Validate_WhenTheCouncilTypeIsUnknown_ReportsCouncilType()
    {
        // Arrange
        var request = Provider(type: "CRM", number: "12345", state: "SP");

        // Act
        var errors = request.Validate();

        // Assert
        errors.Keys.Should().Equal("councilType");
    }

    [Fact]
    public void Validate_WhenCouncilFieldsAreTooLong_ReportsBoth()
    {
        // Arrange
        var request = Provider(type: "CRP", number: new string('1', 21), state: new string('S', 11));

        // Act
        var errors = request.Validate();

        // Assert
        errors.Should().ContainKeys("councilNumber", "councilState");
        errors["councilNumber"].Should().Equal("O número do CRP pode ter no máximo 20 caracteres.");
    }

    [Theory]
    [InlineData("CRP", "223605")]
    [InlineData("CREFITO", "251510")]
    public void Validate_WhenTheCboIsNotOfTheCouncil_ReportsCboCode(string type, string cbo)
    {
        // Arrange
        var request = Provider(type: type, number: "12345", state: "06", cbo: cbo);

        // Act
        var errors = request.Validate();

        // Assert
        errors.Keys.Should().Equal("cboCode");
    }

    [Theory]
    [InlineData("25151")]
    [InlineData("2515-10")]
    [InlineData("abcdef")]
    public void Validate_WhenTheCboIsNotSixDigits_ReportsCboCode(string cbo)
    {
        // Arrange
        var request = Provider(cbo: cbo);

        // Act
        var errors = request.Validate();

        // Assert
        errors.Keys.Should().Equal("cboCode");
    }

    [Fact]
    public void Validate_WhenPracticeCityIsTooLong_ReportsPracticeCity()
    {
        // Arrange
        var request = Provider(city: new string('c', 121));

        // Act
        var errors = request.Validate();

        // Assert
        errors.Should().ContainKey("practiceCity");
    }

    [Fact]
    public void Validate_WhenPatientRequestIsComplete_ReturnsNoErrors()
    {
        // Arrange
        var request = new UpdatePatientProfileRequest("Ana", "Souza", "+55 (11) 91234-5678", new DateOnly(1990, 1, 2));

        // Act
        var errors = request.Validate(Today);

        // Assert
        errors.Should().BeEmpty();
    }

    [Fact]
    public void Validate_WhenPatientNamesAreBlank_ReportsBoth()
    {
        // Arrange
        var request = new UpdatePatientProfileRequest(" ", null, null, null);

        // Act
        var errors = request.Validate(Today);

        // Assert
        errors.Should().ContainKeys("firstName", "lastName");
    }

    [Theory]
    [InlineData("11 9abc-1234")]
    [InlineData("1234567890123456789012345678901")]
    public void Validate_WhenPatientPhoneIsInvalid_ReportsPhone(string phone)
    {
        // Arrange
        var request = new UpdatePatientProfileRequest("Ana", "Souza", phone, null);

        // Act
        var errors = request.Validate(Today);

        // Assert
        errors.Should().ContainKey("phone");
    }

    [Fact]
    public void Validate_WhenPatientBirthDateIsInTheFuture_ReportsDateOfBirth()
    {
        // Arrange
        var request = new UpdatePatientProfileRequest("Ana", "Souza", null, Today.AddDays(1));

        // Act
        var errors = request.Validate(Today);

        // Assert
        errors.Should().ContainKey("dateOfBirth");
    }
}
