using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Anamnys.Server.Tiss;
using FluentAssertions;

namespace Anamnys.Tests.Tiss;

// design/specs/2026-11-28-tiss-guides-design.md §3 "Batches", §6: the batch message (mensagemTISS / ENVIO_LOTE_GUIAS with SP/SADT
// guides) is stable byte for byte (golden files), carries the epilogue hash of the TISS rule, and validates against the committed
// official 4.03.00 schema; a guide missing a required value is refused before any XML, and no message ever carries a value.
public partial class TissXmlBuilderTests
{
    private static readonly string GoldenDirectory = Path.Combine(AppContext.BaseDirectory, "Tiss", "Golden");
    private static readonly XNamespace Ans = TissStandard.Namespace;

    [Theory]
    [InlineData("psychology")]
    [InlineData("physiotherapy")]
    public void Build_SampleBatch_MatchesGoldenFile(string sample)
    {
        // Arrange
        var data = sample == "psychology" ? TissSamples.Psychology() : TissSamples.Physiotherapy();
        var golden = File.ReadAllText(Path.Combine(GoldenDirectory, $"{sample}.xml"), Encoding.UTF8).TrimEnd('\r', '\n');

        // Act
        var xml = TissXmlBuilder.Build(data);

        // Assert
        xml.Xml.Should().Be(golden);
        xml.Bytes.Should().Equal(Encoding.Latin1.GetBytes(golden));
    }

    [Theory]
    [InlineData("psychology")]
    [InlineData("physiotherapy")]
    public void Build_SampleBatch_ValidatesAgainstTheOfficialSchema(string sample)
    {
        // Arrange
        var data = sample == "psychology" ? TissSamples.Psychology() : TissSamples.Physiotherapy();

        // Act
        var xml = TissXmlBuilder.Build(data);
        var errors = TissSchemaValidator.Validate(xml.Bytes);

        // Assert
        errors.Should().BeEmpty();
    }

    [Fact]
    public void Build_SampleBatch_HashIsTheMd5OfTheTagContentsInIso88591()
    {
        // Arrange: an independent reading of the rule (Componente Organizacional, "HASH MD-5"): every character between the tags,
        // tags dropped, from the header to the end of the body (the epilogue excluded), ISO-8859-1, MD5 in hexadecimal.
        var data = TissSamples.Physiotherapy();

        // Act
        var xml = TissXmlBuilder.Build(data);

        // Assert
        var body = xml.Xml[..xml.Xml.IndexOf("<ans:epilogo>", StringComparison.Ordinal)];
        var contents = System.Net.WebUtility.HtmlDecode(TagPattern().Replace(body[body.IndexOf("<ans:mensagemTISS", StringComparison.Ordinal)..], ""));
        var expected = Convert.ToHexStringLower(MD5.HashData(Encoding.Latin1.GetBytes(contents)));
        xml.Hash.Should().Be(expected);
        XDocument.Parse(xml.Xml).Root!.Element(Ans + "epilogo")!.Element(Ans + "hash")!.Value.Should().Be(expected);
        contents.Should().Contain("ENVIO_LOTE_GUIAS7").And.Contain("Atendimento fisioterapêutico");
    }

    [Fact]
    public void Compute_HandWrittenMessage_HashesOnlyTheValuesBeforeTheEpilogue()
    {
        // Arrange
        var message = XDocument.Parse(
            $"""<ans:mensagemTISS xmlns:ans="{TissStandard.Namespace}"><ans:cabecalho><ans:a>AB</ans:a><ans:b>Ção &amp; 1</ans:b></ans:cabecalho><ans:epilogo><ans:hash>ignored</ans:hash></ans:epilogo></ans:mensagemTISS>""");

        // Act
        var hash = TissHash.Compute(message);

        // Assert
        hash.Should().Be(Convert.ToHexStringLower(MD5.HashData(Encoding.Latin1.GetBytes("ABÇão & 1"))));
    }

    [Fact]
    public void Build_VariedGuides_EveryOutputValidates()
    {
        // Arrange: a deterministic sweep over the shapes a guide takes (council, state, regime, quantity, value, authorization,
        // long catalog descriptions cut to the schema's 150 characters, up to the 100 guides a batch holds).
        var random = new Random(4030);
        var councils = new[] { ("09", "CRP", "251510"), ("05", "CREFITO", "223605"), ("09", "CRP", "251545"), ("05", "CREFITO", "223660") };
        var states = new[] { ("35", "SP"), ("33", "RJ"), ("53", "DF"), ("11", "RO"), ("43", "RS") };
        var regimes = new[] { "01", "02", "05" };
        var descriptions = new[]
        {
            "Sessão de psicoterapia individual por psicólogo",
            "CONSULTA AMBULATORIAL EM PSICOLOGIA",
            new string('x', 150),
            "Atendimento fisioterapêutico ambulatorial ao paciente com disfunção decorrente de alterações do sistema músculo-esquelético",
        };
        var failures = new List<string>();

        // Act
        for (var run = 0; run < 40; run++)
        {
            var (councilCode, label, cbo) = councils[random.Next(councils.Length)];
            var (uf, acronym) = states[random.Next(states.Length)];
            var count = run == 0 ? TissStandard.MaxGuidesPerBatch : random.Next(1, 12);
            var guides = Enumerable.Range(1, count).Select(i =>
            {
                var senha = random.Next(3) == 0 ? "SENHA-" + i : null;
                var consultation = random.Next(3) == 0;
                return new TissGuideData(
                (run * 1000 + i).ToString(),
                random.Next(2) == 0 ? "0001234567890" : new string('9', 20),
                "Paciente Á'\"<&",
                senha,
                senha is null ? null : new DateOnly(2025, 1 + random.Next(12), 1 + random.Next(28)),
                new DateOnly(2026, 1 + random.Next(12), 1 + random.Next(28)),
                consultation ? "04" : "03",
                consultation ? (random.Next(2) == 0 ? "1" : "2") : null,
                regimes[random.Next(regimes.Length)],
                "22",
                "5000" + random.Next(1000, 9999),
                descriptions[random.Next(descriptions.Length)],
                1 + random.Next(99),
                decimal.Round((decimal)(random.NextDouble() * 9999) + 0.01m, 2));
            }).ToList();
            var data = new TissBatchData(
                (run + 1).ToString(), TissSamples.RegisteredAt.AddMinutes(run),
                new TissContractor("COD" + run, "Profissional D'Ávila & Cia <" + run + ">", councilCode, label, "N" + run, uf, acronym, cbo),
                new TissPayer(random.Next(100000, 999999).ToString(), "Operadora"),
                guides);
            var xml = TissXmlBuilder.Build(data);
            failures.AddRange(TissSchemaValidator.Validate(xml.Bytes).Select(e => $"run {run}: {e.Path} {e.Message}"));
        }

        // Assert
        failures.Should().BeEmpty();
    }

    [Fact]
    public void Prepare_ReadyGuides_MapsSnapshotCodesAndNotTheLivePlan()
    {
        // Arrange
        var provider = TissSamples.Provider(uf: "SP");
        var insurer = TissSamples.Insurer(provider.Id);
        var plan = TissSamples.Plan(insurer, Guid.NewGuid());
        var long177 = "Atendimento fisioterapêutico ambulatorial ao paciente independente ou com dependência parcial, com disfunção decorrente de lesão do sistema nervoso central e/ou periférico";
        var sources = new List<GuideSource>
        {
            new(TissSamples.Guide(plan, "1", authorization: "AUT9", authorizationDate: new DateOnly(2026, 10, 20)), plan, TissSamples.Procedure(), "Ana Silva", "presencial"),
            new(TissSamples.Guide(plan, "2", quantity: 3), plan, TissSamples.Procedure(), "Ana Silva", "online"),
            new(TissSamples.Guide(plan, "3", code: "50000713"), plan, TissSamples.Procedure("50000713", long177), "Ana Silva", null),
            new(TissSamples.Guide(plan, "4", code: "50001248"), plan, TissSamples.Procedure("50001248", "CONSULTA DOMICILIAR EM PSICOLOGIA"), "Ana Silva", "online"),
            new(TissSamples.Guide(plan, "5", code: "50001221"), plan, TissSamples.Procedure("50001221", "CONSULTA AMBULATORIAL EM PSICOLOGIA"), "Ana Silva", null, HasEarlierGuide: true),
        };

        // Act
        var (data, errors) = TissXmlBuilder.Prepare(12, new DateTimeOffset(2026, 11, 10, 15, 0, 0, TimeSpan.Zero), provider, insurer, sources);

        // Assert
        errors.Should().BeEmpty();
        data!.BatchNumber.Should().Be("12");
        data.RegisteredAt.Should().Be(new DateTime(2026, 11, 10, 12, 0, 0));
        data.Provider.Should().Be(new TissContractor("PREST01", "Dra. Teste", "09", "CRP", "123456", "35", "SP", "251510"));
        data.Insurer.Should().Be(new TissPayer("123456", "Unimed"));
        data.Guides.Select(g => g.CardNumber).Should().AllBe("0001234567890");
        data.Guides.Select(g => g.Regime).Should().Equal("01", "05", "01", "02", "01");
        data.Guides.Select(g => g.CareType).Should().Equal("03", "03", "03", "04", "04");
        data.Guides.Select(g => g.ConsultationType).Should().Equal(null, null, null, "1", "2");
        data.Guides[0].AuthorizationNumber.Should().Be("AUT9");
        data.Guides[0].AuthorizationDate.Should().Be(new DateOnly(2026, 10, 20));
        data.Guides[1].AuthorizationDate.Should().BeNull();
        data.Guides[1].Quantity.Should().Be(3);
        data.Guides[2].ProcedureDescription.Should().HaveLength(150).And.Be(long177[..150].TrimEnd());
        var xml = TissXmlBuilder.Build(data);
        TissSchemaValidator.Validate(xml.Bytes).Should().BeEmpty();
        xml.Xml.Should().Contain("<ans:dataAutorizacao>2026-10-20</ans:dataAutorizacao><ans:senha>AUT9</ans:senha>");
        xml.Xml.Should().Contain("<ans:tipoAtendimento>04</ans:tipoAtendimento><ans:indicacaoAcidente>9</ans:indicacaoAcidente><ans:tipoConsulta>1</ans:tipoConsulta><ans:regimeAtendimento>02</ans:regimeAtendimento>");
        xml.Xml.Should().Contain("<ans:tipoConsulta>2</ans:tipoConsulta><ans:regimeAtendimento>01</ans:regimeAtendimento>");
    }

    [Fact]
    public void Prepare_TextOutsideLatin1_IsMappedBeforeBuildingAndHashing()
    {
        // Arrange: a typographic apostrophe, an en dash, an ellipsis, a letter with a circumflex outside Latin-1 and a CJK sign.
        var provider = TissSamples.Provider();
        provider.Name = "Dra. D’Ávila – Ŝilva… 漢";
        var insurer = TissSamples.Insurer(provider.Id);
        var plan = TissSamples.Plan(insurer, Guid.NewGuid());

        // Act
        var (data, errors) = TissXmlBuilder.Prepare(1, DateTimeOffset.UnixEpoch, provider, insurer,
            [new GuideSource(TissSamples.Guide(plan), plan, TissSamples.Procedure(), "Ana", null)]);
        var xml = TissXmlBuilder.Build(data!);

        // Assert
        errors.Should().BeEmpty();
        data!.Provider.Name.Should().Be("Dra. D'Ávila - Silva... ?");
        xml.Xml.Should().NotContain("&#").And.Contain("D'Ávila - Silva... ?");
        xml.Bytes.Should().Equal(Encoding.Latin1.GetBytes(xml.Xml));
        TissSchemaValidator.Validate(xml.Bytes).Should().BeEmpty();
        TissXmlBuilder.Latin1("ação º ç").Should().Be("ação º ç");
    }

    [Fact]
    public void Prepare_ProcedureOfAnotherProfession_IsRefusedAtTheProcedure()
    {
        // Arrange: a CREFITO provider with a psychology code.
        var provider = TissSamples.Provider("CREFITO");
        var insurer = TissSamples.Insurer(provider.Id);
        var plan = TissSamples.Plan(insurer, Guid.NewGuid());

        // Act
        var (data, errors) = TissXmlBuilder.Prepare(1, DateTimeOffset.UnixEpoch, provider, insurer,
            [new GuideSource(TissSamples.Guide(plan), plan, TissSamples.Procedure(), "Ana", null)]);

        // Assert
        data.Should().BeNull();
        errors.Should().ContainSingle(e => e.Path == "guiaSP-SADT[1]/procedimentosExecutados/procedimentoExecutado/procedimento/codigoProcedimento");
    }

    [Fact]
    public void Load_SchemaSet_OpensOnlyTheCommittedFilesAndNeverANetworkUri()
    {
        // Arrange
        var resolver = new TissSchemaValidator.LocalSchemaResolver(TissSchemaValidator.SchemaDirectory);

        // Act
        var set = TissSchemaValidator.Load(resolver);

        // Assert
        set.IsCompiled.Should().BeTrue();
        resolver.Opened.Should().NotBeEmpty().And.OnlyContain(u => u.IsFile
            && Path.GetFullPath(u.LocalPath).StartsWith(Path.GetFullPath(TissSchemaValidator.SchemaDirectory), StringComparison.OrdinalIgnoreCase));
        resolver.Refused.Should().Contain(u => !u.IsFile);
    }

    [Fact]
    public void CboOptions_EveryOfferedCodeAndDefault_IsInTheSchemaDomain()
    {
        // Arrange: dm_CBOS of the committed 4.03.00 simple types.
        XNamespace xs = "http://www.w3.org/2001/XMLSchema";
        var types = XDocument.Load(Path.Combine(TissSchemaValidator.SchemaDirectory, "tissSimpleTypesV4_03_00.xsd"));
        var domain = types.Descendants(xs + "simpleType").Single(t => (string?)t.Attribute("name") == "dm_CBOS")
            .Descendants(xs + "enumeration").Select(e => (string)e.Attribute("value")!).ToHashSet();

        // Act
        var offered = new[] { "CRP", "CREFITO" }
            .SelectMany(Anamnys.Server.Profile.ProfessionalCouncil.CboOptions).Select(o => o.Code).ToList();

        // Assert
        domain.Should().Contain(offered);
        domain.Should().Contain([Anamnys.Server.Profile.ProfessionalCouncil.PsychologistCbo, Anamnys.Server.Profile.ProfessionalCouncil.PhysiotherapistCbo]);
        offered.Should().Contain(["251510", "251545", "223605", "223625", "223630", "223635", "223655", "223660"]).And.HaveCount(8);
    }

    [Fact]
    public void Prepare_CrefitoProvider_UsesCouncil05()
    {
        // Arrange
        var provider = TissSamples.Provider("CREFITO", "RJ", "223605");
        var insurer = TissSamples.Insurer(provider.Id);
        var plan = TissSamples.Plan(insurer, Guid.NewGuid());

        // Act
        var (data, errors) = TissXmlBuilder.Prepare(1, DateTimeOffset.UnixEpoch, provider, insurer,
            [new GuideSource(TissSamples.Guide(plan, code: "50000144"), plan, TissSamples.Procedure("50000144", "Consulta ambulatorial em fisioterapia", "physiotherapy"), "Ana", null)]);

        // Assert
        errors.Should().BeEmpty();
        data!.Provider.CouncilCode.Should().Be("05");
        data.Provider.UfCode.Should().Be("33");
    }

    [Fact]
    public void Prepare_MissingRequiredValues_RefusesWithPathsAndNoValues()
    {
        // Arrange: a council region instead of a state, no ANS registry, a guide without its card snapshot, another without a
        // value, one whose plan is not coherent and one whose code is not in the catalog.
        var provider = TissSamples.Provider(uf: null, cbo: "251520");
        var insurer = TissSamples.Insurer(provider.Id, ans: null);
        var plan = TissSamples.Plan(insurer, Guid.NewGuid());
        var foreignPlan = TissSamples.Plan(TissSamples.Insurer(Guid.NewGuid()), plan.PatientId);
        var sources = new List<GuideSource>
        {
            new(TissSamples.Guide(plan, "1", card: null), plan, TissSamples.Procedure(), "Ana", null),
            new(TissSamples.Guide(plan, "2", value: null), plan, TissSamples.Procedure(), "Ana", null),
            new(TissSamples.Guide(plan, "3"), null, TissSamples.Procedure(), "Ana", null),
            new(TissSamples.Guide(plan, "4", code: "50009999"), plan, null, "Ana", null),
            new(TissSamples.Guide(plan, "5"), foreignPlan, TissSamples.Procedure(), "Ana", null),
            new(TissSamples.Guide(plan, "6", authorization: "AUT1"), plan, TissSamples.Procedure(), "Ana", null),
        };

        // Act
        var (data, errors) = TissXmlBuilder.Prepare(1, DateTimeOffset.UnixEpoch, provider, insurer, sources);

        // Assert
        data.Should().BeNull();
        errors.Select(e => e.Path).Should().Contain([
            "mensagemTISS/cabecalho/destino/registroANS",
            "guiaSP-SADT/dadosSolicitante/profissionalSolicitante/UF",
            "guiaSP-SADT[1]/dadosBeneficiario/numeroCarteira",
            "guiaSP-SADT[2]/procedimentosExecutados/procedimentoExecutado/valorUnitario",
            "guiaSP-SADT[3]/dadosBeneficiario/numeroCarteira",
            "guiaSP-SADT[4]/procedimentosExecutados/procedimentoExecutado/procedimento",
            "guiaSP-SADT[5]/dadosBeneficiario/numeroCarteira",
            "guiaSP-SADT/dadosSolicitante/profissionalSolicitante/CBOS",
            "guiaSP-SADT[6]/dadosAutorizacao/dataAutorizacao",
        ]);
        var text = string.Join("\n", errors.Select(e => e.Path + " " + e.Message));
        text.Should().NotContain("06").And.NotContain("251520").And.NotContain("AUT1").And.NotContain("0001234567890").And.NotContain("LIVE-CARD").And.NotContain("50009999")
            .And.NotContain("Ana").And.NotContain("Dra. Teste");
    }

    [Fact]
    public void Validate_InvalidValues_ReportPathsAndSchemaMessagesWithoutTheValues()
    {
        // Arrange: a card longer than st_texto20, a CBO outside dm_CBOS and a date that is not a date, each a secret marker.
        var data = TissSamples.Psychology();
        var xml = TissXmlBuilder.Build(data).Xml
            .Replace("<ans:numeroCarteira>0001234567890</ans:numeroCarteira>", "<ans:numeroCarteira>SECRET'CARD-0123456789-XYZ</ans:numeroCarteira>")
            .Replace("<ans:CBOS>251510</ans:CBOS>", "<ans:CBOS>777777</ans:CBOS>")
            .Replace("<ans:dataExecucao>2026-11-09</ans:dataExecucao>", "<ans:dataExecucao>9-nov-SECRET</ans:dataExecucao>");

        // Act
        var errors = TissSchemaValidator.Validate(Encoding.Latin1.GetBytes(xml));

        // Assert
        errors.Select(e => e.Path).Should().Contain([
            "mensagemTISS/prestadorParaOperadora/loteGuias/guiasTISS/guiaSP-SADT[1]/dadosBeneficiario/numeroCarteira",
            "mensagemTISS/prestadorParaOperadora/loteGuias/guiasTISS/guiaSP-SADT[1]/dadosSolicitante/profissionalSolicitante/CBOS",
            "mensagemTISS/prestadorParaOperadora/loteGuias/guiasTISS/guiaSP-SADT[1]/procedimentosExecutados/procedimentoExecutado/dataExecucao",
        ]);
        errors.Should().OnlyContain(e => e.Message.Length > 0);
        var text = string.Join("\n", errors.Select(e => e.Path + " " + e.Message));
        text.Should().NotContain("SECRET").And.NotContain("CARD").And.NotContain("777777").And.NotContain("XYZ");
    }

    [Fact]
    public void Validate_NotXml_ReportsOneErrorWithoutContent()
    {
        // Arrange
        var bytes = Encoding.Latin1.GetBytes("<ans:mensagemTISS>SECRET");

        // Act
        var errors = TissSchemaValidator.Validate(bytes);

        // Assert
        errors.Should().ContainSingle();
        errors[0].Message.Should().NotContain("SECRET");
    }

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagPattern();
}
