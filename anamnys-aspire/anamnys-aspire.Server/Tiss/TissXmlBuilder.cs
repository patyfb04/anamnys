using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Anamnys.Server.Availability;
using Anamnys.Server.Data.Entities;
using Anamnys.Server.Profile;

namespace Anamnys.Server.Tiss;

// The TISS 4.03.00 batch message (design/specs/2026-11-28-tiss-guides-design.md §3 "Batches"): mensagemTISS with an
// ENVIO_LOTE_GUIAS header, prestadorParaOperadora/loteGuias holding one guiaSP-SADT per guide, and the epilogue hash (TissHash).
// Pure: Prepare turns the database rows into TissBatchData (or the list of what is missing), Build turns that into the XML.
// Element order follows the schema sequences (tissV4_03_00.xsd, tissGuiasV4_03_00.xsd ctm_sp-sadtGuia, tissComplexTypes).
// Values the schema requires but no guide field holds take the meaning a psychology/physiotherapy session has, documented on
// each constant below; nothing else is filled in.
public static class TissXmlBuilder
{
    private static readonly XNamespace Ans = TissStandard.Namespace;

    // ct_guiaCabecalho/dadosSolicitacao: caraterAtendimento, domain table 23: 1 = eletiva.
    public const string ElectiveCare = "1";
    // dadosExecutante/CNES: the Componente de Conteúdo e Estrutura (legend of the SP/SADT guide, field 31 "Código CNES")
    // says "Caso o prestador não possua o código do CNES preencher o campo com 9999999". Providers carry no CNES today.
    public const string NoCnes = "9999999";
    // dadosAtendimento/tipoAtendimento, domain table 50: 03 = outras terapias (psychotherapy and physiotherapy sessions),
    // 04 = consulta (the consultation codes below), which then carries tipoConsulta (domain table 52: 1 primeira, 2 seguimento).
    public const string OtherTherapies = "03";
    public const string Consultation = "04";
    public const string FirstConsultation = "1";
    public const string FollowUpConsultation = "2";

    // The seeded catalog codes that are consultations (Tabela 22: consulta ambulatorial/domiciliar em psicologia e fisioterapia).
    public static readonly IReadOnlySet<string> ConsultationCodes = new HashSet<string>(StringComparer.Ordinal)
    {
        "50001221", "50000144", "50001248", "50000241",
    };
    // dadosAtendimento/indicacaoAcidente, domain table 36: 9 = não acidente. The guide has no accident field yet.
    public const string NotAnAccident = "9";
    // dadosBeneficiario/atendimentoRN (dm_simNao): N = the beneficiary's own care, not a newborn's.
    public const string NotNewborn = "N";
    // procedimentoExecutado/reducaoAcrescimo: legend field 45, "Caso não haja redução ou acréscimo [...] o fator é igual a 1,00".
    public const decimal NoReduction = 1.00m;
    // dm_regimeAtendimento.
    public const string Outpatient = "01";
    public const string Home = "02";
    public const string Telehealth = "05";

    public const int MaxDescription = 150;

    // dm_conselhoProfissional (domain table 26).
    private static readonly Dictionary<string, string> CouncilCodes = new()
    {
        [ProfessionalCouncil.Crp] = "09",
        [ProfessionalCouncil.Crefito] = "05",
    };

    // dm_UF: IBGE state codes, as listed in tissSimpleTypesV4_03_00.xsd.
    private static readonly Dictionary<string, string> UfCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["RO"] = "11", ["AC"] = "12", ["AM"] = "13", ["RR"] = "14", ["PA"] = "15", ["AP"] = "16", ["TO"] = "17",
        ["MA"] = "21", ["PI"] = "22", ["CE"] = "23", ["RN"] = "24", ["PB"] = "25", ["PE"] = "26", ["AL"] = "27",
        ["SE"] = "28", ["BA"] = "29", ["MG"] = "31", ["ES"] = "32", ["RJ"] = "33", ["SP"] = "35", ["PR"] = "41",
        ["SC"] = "42", ["RS"] = "43", ["MS"] = "50", ["MT"] = "51", ["GO"] = "52", ["DF"] = "53",
    };

    private const string Header = "mensagemTISS/cabecalho";
    private const string Professional = "guiaSP-SADT/dadosSolicitante/profissionalSolicitante";

    public static (TissBatchData? Data, IReadOnlyList<TissError> Errors) Prepare(
        int batchNumber, DateTimeOffset now, Provider provider, Insurer insurer, IReadOnlyList<GuideSource> guides)
    {
        var errors = new List<TissError>();
        void Fail(string path, string message) => errors.Add(new TissError(path, message));

        if (insurer.AnsRegistry is not { Length: 6 } ans || !ans.All(char.IsAsciiDigit))
        {
            Fail($"{Header}/destino/registroANS", "O convênio não tem o registro ANS (6 dígitos).");
            ans = "";
        }
        var providerCode = insurer.ProviderCode is null ? null : Latin1(insurer.ProviderCode.Trim());
        if (providerCode is not { Length: > 0 and <= 14 })
        {
            Fail($"{Header}/origem/identificacaoPrestador/codigoPrestadorNaOperadora", "O convênio não tem o código do prestador na operadora (até 14 caracteres).");
        }
        var name = Latin1(provider.Name.Trim());
        if (name.Length is 0 or > 70)
        {
            Fail("guiaSP-SADT/dadosSolicitante/nomeContratadoSolicitante", "O nome do profissional deve ter de 1 a 70 caracteres.");
        }
        if (provider.CouncilType is not { } councilType || !CouncilCodes.TryGetValue(councilType, out var councilCode))
        {
            Fail($"{Professional}/conselhoProfissional", "Informe o conselho profissional (CRP ou CREFITO) no perfil.");
            councilCode = "";
        }
        var councilNumber = provider.CouncilNumber is null ? null : Latin1(provider.CouncilNumber.Trim());
        if (councilNumber is not { Length: > 0 and <= 15 })
        {
            Fail($"{Professional}/numeroConselhoProfissional", "Informe o número no conselho (até 15 caracteres) no perfil.");
        }
        // The council state (Providers.CouncilUf), never the region (CouncilState).
        var state = provider.CouncilUf ?? "";
        if (!ProfessionalCouncil.IsUf(state) || !UfCodes.TryGetValue(state, out var ufCode))
        {
            Fail($"{Professional}/UF", "Informe a UF do conselho (sigla do estado) no perfil.");
            ufCode = "";
        }
        if (!ProfessionalCouncil.IsTissCbo(provider.CboCode))
        {
            Fail($"{Professional}/CBOS", "Informe um código CBO aceito pelo padrão TISS no perfil.");
        }

        var data = new List<TissGuideData>();
        for (var i = 0; i < guides.Count; i++)
        {
            var (guide, plan, procedure, patientName, modality, hasEarlier) = guides[i];
            var card = guide.CardNumber is null ? null : Latin1(guide.CardNumber);
            var senha = guide.AuthorizationNumber is null ? null : Latin1(guide.AuthorizationNumber);
            var at = $"guiaSP-SADT[{i + 1}]";
            var coherentPlan = plan is not null && plan.Id == guide.PatientPlanId && plan.ProviderId == provider.Id
                               && plan.PatientId == guide.PatientId && plan.InsurerId == guide.InsurerId ? plan : null;
            var missing = GuideRules.MissingFields(guide, coherentPlan, insurer, provider, procedure?.Profession);
            if (guide.GuideNumber is not { Length: > 0 and <= 20 })
            {
                Fail($"{at}/cabecalhoGuia/numeroGuiaPrestador", "A guia não tem número no prestador.");
            }
            if (coherentPlan is null || card is not { Length: > 0 and <= 20 })
            {
                Fail($"{at}/dadosBeneficiario/numeroCarteira", "A guia não tem a carteira do plano registrada ao ficar pronta; volte-a para rascunho e marque como pronta.");
            }
            if (missing.Contains(GuideRules.PlanExpired))
            {
                Fail($"{at}/dadosBeneficiario/numeroCarteira", "O plano estava vencido na data do atendimento.");
            }
            if (missing.Contains(GuideRules.InsurerArchived) || guide.InsurerId != insurer.Id)
            {
                Fail($"{at}/cabecalhoGuia/registroANS", "A guia não é de um convênio ativo deste lote.");
            }
            if (missing.Contains(GuideRules.ServiceDateField))
            {
                Fail($"{at}/procedimentosExecutados/procedimentoExecutado/dataExecucao", "A guia não tem data de atendimento.");
            }
            if (procedure is null || procedure.Code != guide.ProcedureCode)
            {
                Fail($"{at}/procedimentosExecutados/procedimentoExecutado/procedimento", "O procedimento da guia não está no catálogo TUSS.");
            }
            else if (missing.Contains(GuideRules.ProcedureProfession))
            {
                Fail($"{at}/procedimentosExecutados/procedimentoExecutado/procedimento/codigoProcedimento", "O procedimento não é da profissão do conselho do profissional.");
            }
            if (guide.UnitValue is not { } value || !TissResults.IsMoney(value))
            {
                Fail($"{at}/procedimentosExecutados/procedimentoExecutado/valorUnitario", "A guia não tem valor unitário.");
            }
            if (guide.Quantity is < 1 or > 999)
            {
                Fail($"{at}/procedimentosExecutados/procedimentoExecutado/quantidadeExecutada", "Quantidade fora do intervalo do padrão.");
            }
            if (senha is { Length: > 20 })
            {
                Fail($"{at}/dadosAutorizacao/senha", "A senha de autorização tem até 20 caracteres.");
            }
            if (senha is not null && guide.AuthorizationDate is null)
            {
                Fail($"{at}/dadosAutorizacao/dataAutorizacao", "A guia tem senha mas não tem a data da autorização.");
            }
            if (errors.Count > 0)
            {
                continue;
            }
            var consultation = ConsultationCodes.Contains(procedure!.Code);
            data.Add(new TissGuideData(
                Latin1(guide.GuideNumber!),
                card!,
                patientName,
                senha,
                senha is null ? null : guide.AuthorizationDate,
                guide.ServiceDate,
                consultation ? Consultation : OtherTherapies,
                consultation ? (hasEarlier ? FollowUpConsultation : FirstConsultation) : null,
                RegimeOf(procedure!, modality),
                procedure!.TussTable,
                procedure.Code,
                Description(procedure.Description),
                guide.Quantity,
                guide.UnitValue!.Value));
        }
        if (errors.Count > 0)
        {
            return (null, errors);
        }

        var registeredAt = TimeZoneInfo.ConvertTime(now, AvailabilityTime.Provider).DateTime;
        return (new TissBatchData(
            batchNumber.ToString(CultureInfo.InvariantCulture),
            new DateTime(registeredAt.Ticks - registeredAt.Ticks % TimeSpan.TicksPerSecond),
            new TissContractor(providerCode!, name, councilCode, provider.CouncilType!, councilNumber!, ufCode, state, provider.CboCode!),
            new TissPayer(ans, insurer.Name),
            data), []);
    }

    // Home codes (the catalog says "domiciliar") are domiciliar; an online session is telessaúde; anything else ambulatorial.
    private static string RegimeOf(TussProcedure procedure, string? modality) =>
        procedure.Description.Contains("domicil", StringComparison.OrdinalIgnoreCase) ? Home
        : modality == "online" ? Telehealth
        : Outpatient;

    // descricaoProcedimento is st_texto150: longer official TUSS descriptions are cut to the field's size.
    private static string Description(string description)
    {
        var trimmed = Latin1(description.Trim());
        return trimmed.Length <= MaxDescription ? trimmed : trimmed[..MaxDescription].TrimEnd();
    }

    public static TissXml Build(TissBatchData data)
    {
        var epilogueHash = new XElement(Ans + "hash", "");
        var message = new XDocument(
            new XElement(Ans + "mensagemTISS",
                new XAttribute(XNamespace.Xmlns + "ans", TissStandard.Namespace),
                new XElement(Ans + "cabecalho",
                    new XElement(Ans + "identificacaoTransacao",
                        E("tipoTransacao", "ENVIO_LOTE_GUIAS"),
                        E("sequencialTransacao", data.BatchNumber),
                        E("dataRegistroTransacao", Date(DateOnly.FromDateTime(data.RegisteredAt))),
                        E("horaRegistroTransacao", data.RegisteredAt.ToString("HH:mm:ss", CultureInfo.InvariantCulture))),
                    new XElement(Ans + "origem",
                        new XElement(Ans + "identificacaoPrestador",
                            E("codigoPrestadorNaOperadora", data.Provider.ProviderCode))),
                    new XElement(Ans + "destino",
                        E("registroANS", data.Insurer.AnsRegistry)),
                    E("Padrao", TissStandard.Version)),
                new XElement(Ans + "prestadorParaOperadora",
                    new XElement(Ans + "loteGuias",
                        E("numeroLote", data.BatchNumber),
                        new XElement(Ans + "guiasTISS", data.Guides.Select(g => Guide(data, g))))),
                new XElement(Ans + "epilogo", epilogueHash)));

        var hash = TissHash.Compute(message);
        epilogueHash.Value = hash;

        var settings = new XmlWriterSettings { Encoding = Encoding.Latin1, Indent = false, OmitXmlDeclaration = false };
        using var buffer = new MemoryStream();
        using (var writer = XmlWriter.Create(buffer, settings))
        {
            message.Save(writer);
        }
        var bytes = buffer.ToArray();
        return new TissXml(Encoding.Latin1.GetString(bytes), bytes, hash);
    }

    private static XElement Guide(TissBatchData data, TissGuideData g)
    {
        var p = data.Provider;
        return new XElement(Ans + "guiaSP-SADT",
            new XElement(Ans + "cabecalhoGuia",
                E("registroANS", data.Insurer.AnsRegistry),
                E("numeroGuiaPrestador", g.GuideNumber)),
            g.AuthorizationNumber is null || g.AuthorizationDate is not { } granted ? null : new XElement(Ans + "dadosAutorizacao",
                E("dataAutorizacao", Date(granted)),
                E("senha", g.AuthorizationNumber)),
            new XElement(Ans + "dadosBeneficiario",
                E("numeroCarteira", g.CardNumber),
                E("atendimentoRN", NotNewborn)),
            new XElement(Ans + "dadosSolicitante",
                new XElement(Ans + "contratadoSolicitante", E("codigoPrestadorNaOperadora", p.ProviderCode)),
                E("nomeContratadoSolicitante", p.Name),
                new XElement(Ans + "profissionalSolicitante",
                    E("nomeProfissional", p.Name),
                    E("conselhoProfissional", p.CouncilCode),
                    E("numeroConselhoProfissional", p.CouncilNumber),
                    E("UF", p.UfCode),
                    E("CBOS", p.Cbo))),
            new XElement(Ans + "dadosSolicitacao",
                E("caraterAtendimento", ElectiveCare)),
            new XElement(Ans + "dadosExecutante",
                new XElement(Ans + "contratadoExecutante", E("codigoPrestadorNaOperadora", p.ProviderCode)),
                E("CNES", NoCnes)),
            new XElement(Ans + "dadosAtendimento",
                E("tipoAtendimento", g.CareType),
                E("indicacaoAcidente", NotAnAccident),
                g.ConsultationType is null ? null : E("tipoConsulta", g.ConsultationType),
                E("regimeAtendimento", g.Regime)),
            new XElement(Ans + "procedimentosExecutados",
                new XElement(Ans + "procedimentoExecutado",
                    E("sequencialItem", "1"),
                    E("dataExecucao", Date(g.ServiceDate)),
                    new XElement(Ans + "procedimento",
                        E("codigoTabela", g.TussTable),
                        E("codigoProcedimento", g.ProcedureCode),
                        E("descricaoProcedimento", g.ProcedureDescription)),
                    E("quantidadeExecutada", g.Quantity.ToString(CultureInfo.InvariantCulture)),
                    E("reducaoAcrescimo", Money(NoReduction)),
                    E("valorUnitario", Money(g.UnitValue)),
                    E("valorTotal", Money(g.Total)),
                    new XElement(Ans + "equipeSadt",
                        new XElement(Ans + "codProfissional", E("codigoPrestadorNaOperadora", p.ProviderCode)),
                        E("nomeProf", p.Name),
                        E("conselho", p.CouncilCode),
                        E("numeroConselhoProfissional", p.CouncilNumber),
                        E("UF", p.UfCode),
                        E("CBOS", p.Cbo)))),
            new XElement(Ans + "valorTotal",
                E("valorProcedimentos", Money(g.Total)),
                E("valorTotalGeral", Money(g.Total))));
    }

    private static XElement E(string name, string value) => new(Ans + name, value);

    // The TISS hash is defined over ISO-8859-1 (TissHash) and the file is written in it, so every text that goes into the XML is
    // first brought into that character set: typographic quotes become straight ones (U+2018 U+2019 U+201A U+2032 -> ',
    // U+201C U+201D U+201E U+2033 -> "), dashes, the minus sign and the bullet a hyphen (U+2012-U+2015 U+2212 U+2022 -> -), the
    // ellipsis three dots (U+2026 -> ...), other spaces a space (U+2000-U+200A U+202F U+205F), zero-width characters
    // (U+200B-U+200D U+FEFF) are dropped; a letter outside Latin-1 loses its accent when that leaves a Latin-1 letter
    // (U+015C -> S); anything else becomes "?". Latin-1 text (á, ç, ã, º) is kept as it is.
    public static string Latin1(string text)
    {
        if (text.All(c => c <= '\u00FF'))
        {
            return text;
        }
        var result = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            switch (c)
            {
                case <= '\u00FF':
                    result.Append(c);
                    continue;
                case '\u2018' or '\u2019' or '\u201A' or '\u2032':
                    result.Append('\'');
                    continue;
                case '\u201C' or '\u201D' or '\u201E' or '\u2033':
                    result.Append('"');
                    continue;
                case (>= '\u2012' and <= '\u2015') or '\u2212' or '\u2022':
                    result.Append('-');
                    continue;
                case '\u2026':
                    result.Append("...");
                    continue;
                case (>= '\u2000' and <= '\u200A') or '\u202F' or '\u205F':
                    result.Append(' ');
                    continue;
                case (>= '\u200B' and <= '\u200D') or '\uFEFF':
                    continue;
            }
            var bare = c.ToString().Normalize(NormalizationForm.FormD)
                .Where(d => CharUnicodeInfo.GetUnicodeCategory(d) != UnicodeCategory.NonSpacingMark).ToArray();
            result.Append(bare.Length == 1 && bare[0] <= '\u00FF' ? bare[0] : '?');
        }
        return result.ToString();
    }

    // st_data is xs:date; st_decimal10-2 two fraction digits with a point.
    private static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Money(decimal value) => decimal.Round(value, 2).ToString("0.00", CultureInfo.InvariantCulture);
}
