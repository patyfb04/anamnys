using Anamnys.Server.Data.Entities;
using Anamnys.Server.Tiss;
using FluentAssertions;

namespace Anamnys.Tests.Tiss;

// GuideChecks (design/specs/2026-12-02-pre-submission-checks-design.md §3): pure checks of a guide against the insurer's rule for
// its code, and the fingerprint of the checked inputs. Counts are the patient's other guides in the guide's month and year.
public class GuideChecksTests
{
    private static readonly Guid PlanId = Guid.NewGuid();
    private static readonly DateTimeOffset RuleEdited = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private static TissGuide Guide(int? minutes = 50, string? cid = "F41.1", Guid? authorization = null, string? code = "50000470") => new()
    {
        Id = Guid.NewGuid(),
        PatientPlanId = PlanId,
        ProcedureCode = code,
        ServiceDate = new DateOnly(2026, 11, 9),
        DurationMinutes = minutes,
        Quantity = 1,
        Cid10 = cid,
        AuthorizationId = authorization,
    };

    private static InsurerRule Rule(Action<InsurerRule>? configure = null)
    {
        var rule = new InsurerRule { Id = Guid.NewGuid(), ProcedureCode = "50000470", UpdatedAt = RuleEdited };
        configure?.Invoke(rule);
        return rule;
    }

    [Fact]
    public void Evaluate_NoRule_ReturnsNoWarnings()
    {
        // Act
        var warnings = GuideChecks.Evaluate(Guide(minutes: 1, cid: null), null, 99, 99);

        // Assert
        warnings.Should().BeEmpty();
    }

    [Fact]
    public void Evaluate_RuleWithNoLimits_ReturnsNoWarnings()
    {
        // Act
        var warnings = GuideChecks.Evaluate(Guide(minutes: 1, cid: null), Rule(), 99, 99);

        // Assert
        warnings.Should().BeEmpty();
    }

    [Theory]
    [InlineData(49, true)]
    [InlineData(50, false)]
    [InlineData(51, false)]
    public void Evaluate_MinDuration_WarnsOnlyBelowTheMinimum(int minutes, bool warns)
    {
        // Act
        var warnings = GuideChecks.Evaluate(Guide(minutes), Rule(r => r.MinDurationMinutes = 50), 0, 0);

        // Assert
        warnings.Select(w => w.RuleKey).Should().Equal(warns ? ["min_duration"] : []);
        if (warns)
        {
            warnings[0].Params.Should().Contain("required", 50).And.Contain("actual", minutes);
        }
    }

    [Fact]
    public void Evaluate_MinDurationWithoutADuration_WarnsWithANullActual()
    {
        // Act
        var warnings = GuideChecks.Evaluate(Guide(minutes: null), Rule(r => r.MinDurationMinutes = 50), 0, 0);

        // Assert
        warnings.Should().ContainSingle().Which.Params["required"].Should().Be(50);
        warnings[0].Params["actual"].Should().BeNull();
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    public void Evaluate_MaxMonth_WarnsWhenTheGuideWouldBeBeyondTheLimit(int others, bool warns)
    {
        // Act
        var warnings = GuideChecks.Evaluate(Guide(), Rule(r => r.MaxSessionsPerMonth = 3), others, 0);

        // Assert
        warnings.Select(w => w.RuleKey).Should().Equal(warns ? ["max_month"] : []);
        if (warns)
        {
            warnings[0].Params.Should().Contain("limit", 3).And.Contain("count", others);
        }
    }

    [Theory]
    [InlineData(9, false)]
    [InlineData(10, true)]
    public void Evaluate_MaxYear_WarnsWhenTheGuideWouldBeBeyondTheLimit(int others, bool warns)
    {
        // Act
        var warnings = GuideChecks.Evaluate(Guide(), Rule(r => r.MaxSessionsPerYear = 10), 0, others);

        // Assert
        warnings.Select(w => w.RuleKey).Should().Equal(warns ? ["max_year"] : []);
        if (warns)
        {
            warnings[0].Params.Should().Contain("limit", 10).And.Contain("count", others);
        }
    }

    [Fact]
    public void Evaluate_RequiresAuthorization_WarnsOnlyWithoutALinkedAuthorization()
    {
        // Arrange
        var rule = Rule(r => r.RequiresAuthorization = true);

        // Act
        var without = GuideChecks.Evaluate(Guide(), rule, 0, 0);
        var linked = GuideChecks.Evaluate(Guide(authorization: Guid.NewGuid()), rule, 0, 0);

        // Assert
        without.Should().ContainSingle().Which.RuleKey.Should().Be("authorization_required");
        without[0].Params.Should().BeEmpty();
        linked.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("F41.1", false)]
    public void Evaluate_RequiresCid_WarnsWithoutACid(string? cid, bool warns)
    {
        // Act
        var warnings = GuideChecks.Evaluate(Guide(cid: cid), Rule(r => r.RequiresCid = true), 0, 0);

        // Assert
        warnings.Select(w => w.RuleKey).Should().Equal(warns ? ["cid_required"] : []);
    }

    [Theory]
    [InlineData("F41.1", false)]
    [InlineData("F32", false)]
    [InlineData("Z00.0", false)]
    [InlineData("G47", true)]
    public void Evaluate_CidPrefixes_WarnsWhenTheCidStartsWithNoneOfThem(string cid, bool warns)
    {
        // Act
        var warnings = GuideChecks.Evaluate(Guide(cid: cid), Rule(r => r.CidPrefixes = ["F", "Z"]), 0, 0);

        // Assert
        warnings.Select(w => w.RuleKey).Should().Equal(warns ? ["cid_prefix"] : []);
        if (warns)
        {
            warnings[0].Params["expected"].Should().BeEquivalentTo(new[] { "F", "Z" });
            warnings[0].Params.Should().Contain("actual", cid);
        }
    }

    [Fact]
    public void Evaluate_CidPrefixesWithoutACid_DoesNotRaiseThePrefixWarning()
    {
        // Act
        var warnings = GuideChecks.Evaluate(Guide(cid: null), Rule(r => r.CidPrefixes = ["F"]), 0, 0);

        // Assert
        warnings.Should().BeEmpty();
    }

    [Fact]
    public void Evaluate_RequiredDocument_AlwaysAsksForTheConfirmation()
    {
        // Act
        var warnings = GuideChecks.Evaluate(Guide(), Rule(r => r.RequiredDocument = "relatório"), 0, 0);

        // Assert
        warnings.Should().ContainSingle().Which.RuleKey.Should().Be("document_required");
        warnings[0].Params.Should().Contain("label", "relatório");
    }

    [Fact]
    public void Evaluate_SeveralRules_ReturnsThemInTheSpecOrder()
    {
        // Arrange
        var rule = Rule(r =>
        {
            r.RequiredDocument = "laudo";
            r.CidPrefixes = ["F"];
            r.RequiresCid = true;
            r.RequiresAuthorization = true;
            r.MaxSessionsPerYear = 1;
            r.MaxSessionsPerMonth = 1;
            r.MinDurationMinutes = 60;
        });

        // Act
        var warnings = GuideChecks.Evaluate(Guide(minutes: 30, cid: "G47"), rule, 1, 1);

        // Assert
        warnings.Select(w => w.RuleKey).Should().Equal(
            "min_duration", "max_month", "max_year", "authorization_required", "cid_prefix", "document_required");
    }

    [Fact]
    public void Fingerprint_SameInputs_IsStableSha256Hex()
    {
        // Arrange
        var guide = Guide();

        // Act
        var first = GuideChecks.Fingerprint(guide, Rule());
        var second = GuideChecks.Fingerprint(guide, Rule());

        // Assert
        first.Should().MatchRegex("^[0-9a-f]{64}$");
        second.Should().Be(first);
    }

    [Fact]
    public void Fingerprint_AnyCheckedInputOrTheRuleEdit_Changes()
    {
        // Arrange
        var guide = Guide(authorization: Guid.NewGuid());
        var rule = Rule();
        var baseline = GuideChecks.Fingerprint(guide, rule);
        var changes = new List<(string Name, string Fingerprint)>();
        void Variant(string name, Action<TissGuide> change)
        {
            var copy = Guide(guide.DurationMinutes, guide.Cid10, guide.AuthorizationId);
            copy.Id = guide.Id;
            copy.PatientPlanId = guide.PatientPlanId;
            change(copy);
            changes.Add((name, GuideChecks.Fingerprint(copy, rule)));
        }

        // Act
        Variant("same", _ => { });
        Variant("procedure", g => g.ProcedureCode = "50001183");
        Variant("date", g => g.ServiceDate = g.ServiceDate.AddDays(1));
        Variant("duration", g => g.DurationMinutes = 51);
        Variant("quantity", g => g.Quantity = 2);
        Variant("authorization", g => g.AuthorizationId = null);
        Variant("cid", g => g.Cid10 = "F41.2");
        Variant("plan", g => g.PatientPlanId = Guid.NewGuid());
        var ruleEdited = GuideChecks.Fingerprint(guide, Rule(r => r.UpdatedAt = RuleEdited.AddSeconds(1)));
        var noRule = GuideChecks.Fingerprint(guide, null);

        // Assert
        changes.Single(c => c.Name == "same").Fingerprint.Should().Be(baseline);
        foreach (var (name, fingerprint) in changes.Where(c => c.Name != "same"))
        {
            fingerprint.Should().NotBe(baseline, name);
        }
        ruleEdited.Should().NotBe(baseline);
        noRule.Should().NotBe(baseline);
    }

    [Fact]
    public void Fingerprint_UnderAnotherCulture_IsTheSame()
    {
        // Arrange
        var guide = Guide(authorization: Guid.NewGuid());
        guide.Id = Guid.Empty;
        var rule = Rule();
        var original = System.Globalization.CultureInfo.CurrentCulture;
        var values = new List<string>();

        // Act
        try
        {
            foreach (var name in new[] { "pt-BR", "en-US", "th-TH", "ar-SA" })
            {
                System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(name);
                values.Add(GuideChecks.Fingerprint(guide, rule));
            }
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = original;
        }

        // Assert
        values.Distinct().Should().ContainSingle();
    }

    [Fact]
    public void Fingerprint_FieldsNotChecked_DoNotChange()
    {
        // Arrange
        var guide = Guide();
        var baseline = GuideChecks.Fingerprint(guide, Rule());

        // Act
        guide.UnitValue = 999m;
        guide.AuthorizationNumber = "X";
        var after = GuideChecks.Fingerprint(guide, Rule());

        // Assert
        after.Should().Be(baseline);
    }
}
