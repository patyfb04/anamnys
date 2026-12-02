using Anamnys.Server.Data.Entities;
using Anamnys.Server.Tiss;
using FluentAssertions;

namespace Anamnys.Tests.Tiss;

// GuideRules (design/specs/2026-11-28-tiss-guides-design.md §3): pure procedure suggestion, price by date, service date and
// duration from the session, and the missing-fields check of "Marcar como pronta".
public class GuideRulesTests
{
    private static TussProcedure Code(string code, string profession, int? minutes = null, bool active = true) =>
        new() { Code = code, Profession = profession, MinDurationMinutes = minutes, Active = active, Description = code, TussTable = "22", CheckedAgainst = "202609" };

    private static readonly TussProcedure[] Catalog =
    [
        Code("50000470", "psychology"), Code("50001183", "psychology"), Code("50001221", "psychology"),
        Code("50000144", "physiotherapy"), Code("50000160", "physiotherapy"),
    ];

    [Theory]
    [InlineData("CRP", "MentalHealth", "psychology")]
    [InlineData("CREFITO", "MentalHealth", "physiotherapy")]
    [InlineData(null, "PhysicalTherapy", "physiotherapy")]
    [InlineData(null, "MentalHealth", "psychology")]
    [InlineData(null, "Other", null)]
    public void ProfessionOf_CouncilThenSpecialty_ReturnsTheCatalogProfession(string? council, string specialty, string? expected)
    {
        // Arrange
        var provider = new Provider { CouncilType = council, Specialty = specialty };

        // Act
        var profession = GuideRules.ProfessionOf(provider);

        // Assert
        profession.Should().Be(expected);
    }

    [Theory]
    [InlineData("psychology", 50, "50000470")]
    [InlineData("psychology", null, "50000470")]
    [InlineData("physiotherapy", 40, null)]
    [InlineData(null, 50, null)]
    public void SuggestProcedure_WithoutDurations_ReturnsThePsychologyDefaultOnly(string? profession, int? minutes, string? expected)
    {
        // Act
        var code = GuideRules.SuggestProcedure(Catalog, profession, minutes);

        // Assert
        code.Should().Be(expected);
    }

    [Fact]
    public void SuggestProcedure_CodesWithMinimumDurations_PicksTheLongestThatFits()
    {
        // Arrange
        TussProcedure[] catalog = [Code("50000470", "psychology"), Code("50001183", "psychology", 30), Code("50001221", "psychology", 60)];

        // Act
        var forty = GuideRules.SuggestProcedure(catalog, "psychology", 40);
        var ninety = GuideRules.SuggestProcedure(catalog, "psychology", 90);
        var twenty = GuideRules.SuggestProcedure(catalog, "psychology", 20);

        // Assert
        forty.Should().Be("50001183");
        ninety.Should().Be("50001221");
        twenty.Should().Be("50000470");
    }

    [Fact]
    public void SuggestProcedure_DefaultInactive_IsNullAndNeverAnotherCode()
    {
        // Arrange
        TussProcedure[] catalog = [Code("50000470", "psychology", active: false), Code("50001183", "psychology")];

        // Act
        var code = GuideRules.SuggestProcedure(catalog, "psychology", 50);

        // Assert
        code.Should().BeNull();
    }

    [Fact]
    public void MissingFields_ExpiredPlanAndArchivedInsurer_AreReported()
    {
        // Arrange
        var (guide, plan, insurer, provider) = Complete();
        plan.ValidUntil = guide.ServiceDate.AddDays(-1);
        insurer.ArchivedAt = DateTimeOffset.UnixEpoch;
        var (sameDay, samePlan, _, _) = Complete();
        samePlan.ValidUntil = sameDay.ServiceDate;

        // Act
        var missing = GuideRules.MissingFields(guide, plan, insurer, provider);
        var lastDay = GuideRules.MissingFields(sameDay, samePlan, new Insurer { ProviderCode = "P", AnsRegistry = "123456" }, provider);

        // Assert
        missing.Should().Equal("plan_expired", "insurer_archived");
        lastDay.Should().BeEmpty();
    }

    [Fact]
    public void PriceOn_SeveralValidFromDates_ReturnsTheOneValidOnTheDate()
    {
        // Arrange
        var insurer = Guid.NewGuid();
        InsurerPrice[] prices =
        [
            new() { InsurerId = insurer, ProcedureCode = "50000470", UnitValue = 100m, ValidFrom = new(2026, 1, 1) },
            new() { InsurerId = insurer, ProcedureCode = "50000470", UnitValue = 120m, ValidFrom = new(2026, 7, 1) },
            new() { InsurerId = insurer, ProcedureCode = "50001183", UnitValue = 999m, ValidFrom = new(2026, 1, 1) },
        ];

        // Act
        var june = GuideRules.PriceOn(prices, "50000470", new DateOnly(2026, 6, 30));
        var july = GuideRules.PriceOn(prices, "50000470", new DateOnly(2026, 7, 1));
        var before = GuideRules.PriceOn(prices, "50000470", new DateOnly(2025, 12, 31));
        var noCode = GuideRules.PriceOn(prices, null, new DateOnly(2026, 7, 1));

        // Assert
        june.Should().Be(100m);
        july.Should().Be(120m);
        before.Should().BeNull();
        noCode.Should().BeNull();
    }

    [Fact]
    public void ServiceDateAndDuration_FromTheSession_UsePracticeLocalDateAndActualMinutes()
    {
        // Arrange: 01:30 UTC on the 11th is 22:30 on the 10th in São Paulo.
        var start = new DateTimeOffset(2026, 11, 11, 1, 30, 0, TimeSpan.Zero);
        var session = new Session { ActualStart = start, ActualEnd = start.AddMinutes(49).AddSeconds(40), ScheduledMinutes = 30 };
        var scheduled = new Session { ScheduledStart = start, ScheduledMinutes = 45 };

        // Act
        var date = GuideRules.ServiceDate(session, start.AddDays(3));
        var duration = GuideRules.DurationMinutes(session);
        var scheduledDuration = GuideRules.DurationMinutes(scheduled);
        var noSessionDate = GuideRules.ServiceDate(null, start);
        var noSessionDuration = GuideRules.DurationMinutes(null);

        // Assert
        date.Should().Be(new DateOnly(2026, 11, 10));
        duration.Should().Be(50);
        scheduledDuration.Should().Be(45);
        noSessionDate.Should().Be(new DateOnly(2026, 11, 10));
        noSessionDuration.Should().BeNull();
    }

    [Fact]
    public void MissingFields_CompleteGuide_IsEmpty()
    {
        // Arrange
        var (guide, plan, insurer, provider) = Complete();

        // Act
        var missing = GuideRules.MissingFields(guide, plan, insurer, provider);

        // Assert
        missing.Should().BeEmpty();
    }

    [Fact]
    public void MissingFields_EverythingMissing_ListsEveryCodeInOrder()
    {
        // Arrange
        var (guide, plan, insurer, provider) = Complete();
        guide.ProcedureCode = null;
        guide.UnitValue = null;
        guide.ServiceDate = default;
        plan.CardNumber = " ";
        insurer.ProviderCode = null;
        provider.CouncilNumber = null;
        provider.CboCode = null;

        // Act
        var missing = GuideRules.MissingFields(guide, plan, insurer, provider);

        // Assert
        missing.Should().Equal("card", "insurer_code", "procedure", "value", "council", "cbo", "service_date");
    }

    [Fact]
    public void MissingFields_NoUfCboOutsideTissAndSenhaWithoutDate_AreReportedInOrder()
    {
        // Arrange: the council region alone (no state), a real psychologist CBO that dm_CBOS lacks, a senha without its date.
        var (guide, plan, insurer, provider) = Complete();
        provider.CouncilUf = null;
        provider.CboCode = "251520";
        guide.AuthorizationNumber = "SENHA1";

        // Act
        var missing = GuideRules.MissingFields(guide, plan, insurer, provider);
        guide.AuthorizationDate = new DateOnly(2026, 11, 1);
        provider.CouncilUf = "SP";
        provider.CboCode = "251545";
        var complete = GuideRules.MissingFields(guide, plan, insurer, provider);

        // Assert
        missing.Should().Equal("council_uf", "cbo", "authorization_date");
        complete.Should().BeEmpty();
    }

    [Fact]
    public void MissingFields_NoPlanOrInsurer_ReportsCardAndInsurerCode()
    {
        // Arrange
        var (guide, _, _, provider) = Complete();

        // Act
        var missing = GuideRules.MissingFields(guide, null, null, provider);

        // Assert
        missing.Should().Equal("card", "insurer_code", "insurer_ans");
    }

    [Fact]
    public void MissingFields_ProcedureOfAnotherProfessionOrBadAnsRegistry_IsReported()
    {
        // Arrange
        var (guide, plan, insurer, provider) = Complete();
        provider.CouncilType = "CREFITO";
        insurer.AnsRegistry = "12A456";

        // Act
        var missing = GuideRules.MissingFields(guide, plan, insurer, provider, "psychology");
        var same = GuideRules.MissingFields(guide, plan, new Insurer { ProviderCode = "P", AnsRegistry = "123456" }, provider, "physiotherapy");

        // Assert
        missing.Should().Equal("insurer_ans", "procedure_profession");
        same.Should().BeEmpty();
    }

    private static (TissGuide, PatientPlan, Insurer, Provider) Complete() =>
    (
        new TissGuide { ProcedureCode = "50000470", UnitValue = 150m, ServiceDate = new DateOnly(2026, 11, 10), Quantity = 1 },
        new PatientPlan { CardNumber = "0001234567890" },
        new Insurer { ProviderCode = "PREST01", AnsRegistry = "123456" },
        new Provider { CouncilType = "CRP", CouncilNumber = "123456", CouncilState = "06", CouncilUf = "SP", CboCode = "251510" }
    );
}
