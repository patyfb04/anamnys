using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Anamnys.Tools.TussCheck;

// TUSS check (decision D-04, design/specs/2026-11-28-tiss-guides-design.md section 4). Reads Tabela 22 from the official
// ANS release zip ("Componente de Representação de Conceitos em Saúde") and checks the candidate catalog codes.
//
//   dotnet run -c Release -- check <release.zip> <report.md> [yyyy-MM-dd reference date]
//   dotnet run -c Release -- dump  <release.zip> [regex]
//   dotnet run -c Release -- table38 <release.zip> <report.md> <seed.sql>   (denial reasons, F-22)
//   dotnet run -c Release -- sheets <release.zip>
//
// The zip is downloaded beforehand (it is ~400 MB and the ANS server stalls; resume with curl -C -), see the report.

if (args.Length >= 2 && args[0] == "dump")
{
    var (_, _, _, rows) = Check.LoadTable22(args[1]);
    var filter = args.Length > 2 ? new Regex(args[2], RegexOptions.IgnoreCase) : null;
    for (var i = 0; i < rows.Count; i++)
    {
        var line = string.Join(" | ", rows[i]);
        if (i < 8 || (filter?.IsMatch(line) ?? false))
            Console.WriteLine($"{i}: {line}");
    }
    Console.WriteLine($"rows: {rows.Count}");
    return 0;
}

if (args.Length >= 2 && args[0] == "sheets")
    return Table38.Sheets(args[1]);

if (args.Length >= 4 && args[0] == "table38")
    return Table38.Run(args[1], args[2], args[3]);

if (args.Length >= 3 && args[0] == "check")
{
    var reference = args.Length > 3 ? DateOnly.ParseExact(args[3], "yyyy-MM-dd", CultureInfo.InvariantCulture) : DateOnly.FromDateTime(DateTime.Today);
    var report = Check.Run(args[1], reference);
    File.WriteAllText(args[2], report, new UTF8Encoding(false));
    Console.WriteLine($"written {args[2]}");
    return 0;
}

Console.Error.WriteLine("usage: check <release.zip> <report.md> [yyyy-MM-dd] | dump <release.zip> [regex]");
return 1;

internal sealed record TussRow(string Code, string Term, string Detail, DateOnly? Start, DateOnly? End, DateOnly? ImplementationEnd);

internal sealed record Candidate(string Code, string Profession, bool Seed, string Origin, string? OperatorLabel, string Note);

internal static partial class Check
{
    private const string Release = "202609";
    private const string PageUrl = "https://www.gov.br/ans/pt-br/assuntos/prestadores/padrao-para-troca-de-informacao-de-saude-suplementar-2013-tiss/padrao-tiss-setembro-2026";
    private const string ZipUrl = "https://www.ans.gov.br/arquivos/extras/tiss/Padrao_TISS_Representacao_de_Conceitos_em_Saude_202609.zip";

    // Candidates of spec section 4 (from operator tables, not trusted) and the decisions for the Table 22 rows found by
    // keyword. Every keyword row not listed here is reported as "listado, não semeado".
    private static readonly Candidate[] Decisions =
    [
        new("50000462", "psychology", false, "spec §4 (tabela de operadora)", "consulta em psicologia", "Candidato da operadora."),
        new("50001221", "psychology", true, "Tabela 22 (palavra-chave)", null, "Consulta ambulatorial do psicólogo na Tabela 22 vigente."),
        new("50000470", "psychology", true, "spec §4 (tabela de operadora)", "sessão de psicoterapia individual por psicólogo", "Sessão individual."),
        new("50000489", "psychology", true, "spec §4 (tabela de operadora)", "psicoterapia em grupo", "Sessão em grupo."),
        new("50000497", "psychology", true, "spec §4 (casal/família, se presente)", null, "Sessão de casal."),
        new("50000500", "psychology", true, "spec §4 (casal/família, se presente)", null, "Sessão familiar."),
        new("50001183", "psychology", true, "Tabela 22 (palavra-chave)", null, $"Sessão em psicologia (não psicoterapia); {UserDecision}."),
        new("50001191", "psychology", true, "Tabela 22 (palavra-chave)", null, $"Sessão em psicologia em grupo; {UserDecision}."),
        new("50001248", "psychology", true, "Tabela 22 (palavra-chave)", null, $"Consulta domiciliar; {UserDecision}."),
        new("50000519", "psychology", false, "Tabela 22 (palavra-chave)", null, $"Reabilitação profissional: não semeado, {UserDecision}."),
        new("50000144", "physiotherapy", true, "spec §4 (tabela de operadora)", "consulta ambulatorial em fisioterapia", "Consulta ambulatorial."),
        new("50000160", "physiotherapy", true, "spec §4 (faixa 500001xx–500003xx)", null, "Atendimento ambulatorial."),
        new("50000195", "physiotherapy", true, "spec §4 (faixa 500001xx–500003xx)", null, "Atendimento ambulatorial."),
        new("50000209", "physiotherapy", true, "spec §4 (faixa 500001xx–500003xx)", null, "Atendimento ambulatorial."),
        new("50000217", "physiotherapy", true, "spec §4 (faixa 500001xx–500003xx)", null, "Atendimento ambulatorial."),
        new("50000233", "physiotherapy", true, "spec §4 (faixa 500001xx–500003xx)", null, "Atendimento ambulatorial."),
        new("50000713", "physiotherapy", true, "Tabela 22 (palavra-chave)", null, "Atendimento ambulatorial (fora da faixa 500001xx–500003xx da spec)."),
        new("50001078", "physiotherapy", true, "Tabela 22 (palavra-chave)", null, "Atendimento ambulatorial (fora da faixa da spec)."),
        new("50000730", "physiotherapy", true, "Tabela 22 (palavra-chave)", null, "Atendimento ambulatorial individual (fora da faixa da spec)."),
        new("50000748", "physiotherapy", true, "Tabela 22 (palavra-chave)", null, "Atendimento ambulatorial em grupo (fora da faixa da spec)."),
        new("50000756", "physiotherapy", true, "Tabela 22 (palavra-chave)", null, "Atendimento ambulatorial individual (fora da faixa da spec)."),
        new("50000764", "physiotherapy", true, "Tabela 22 (palavra-chave)", null, "Atendimento ambulatorial em grupo (fora da faixa da spec)."),
        new("50000772", "physiotherapy", true, "Tabela 22 (palavra-chave)", null, "Atendimento ambulatorial individual (fora da faixa da spec)."),
        new("50000780", "physiotherapy", true, "Tabela 22 (palavra-chave)", null, "Atendimento ambulatorial em grupo (fora da faixa da spec)."),
        new("50000241", "physiotherapy", true, "Tabela 22 (palavra-chave)", null, $"Consulta domiciliar; {UserDecision}."),
        new("50000250", "physiotherapy", true, "Tabela 22 (palavra-chave)", null, $"Atendimento domiciliar; {UserDecision}."),
        new("50000268", "physiotherapy", true, "Tabela 22 (palavra-chave)", null, $"Atendimento domiciliar; {UserDecision}."),
        new("50000276", "physiotherapy", true, "Tabela 22 (palavra-chave)", null, $"Atendimento domiciliar; {UserDecision}."),
        new("50000284", "physiotherapy", true, "Tabela 22 (palavra-chave)", null, $"Atendimento domiciliar; {UserDecision}."),
        new("50000292", "physiotherapy", true, "Tabela 22 (palavra-chave)", null, $"Atendimento domiciliar; {UserDecision}."),
        new("50000306", "physiotherapy", true, "Tabela 22 (palavra-chave)", null, $"Atendimento domiciliar; {UserDecision}."),
        new("50000314", "physiotherapy", true, "Tabela 22 (palavra-chave)", null, $"Atendimento domiciliar; {UserDecision}."),
        new("50000322", "physiotherapy", true, "Tabela 22 (palavra-chave)", null, $"Atendimento domiciliar; {UserDecision}."),
        new("50000330", "physiotherapy", true, "Tabela 22 (palavra-chave)", null, $"Atendimento domiciliar; {UserDecision}."),
        new("50000837", "physiotherapy", false, "Tabela 22 (palavra-chave)", null, $"Técnica específica (hidroterapia): não semeado, {UserDecision}."),
        new("50000845", "physiotherapy", false, "Tabela 22 (palavra-chave)", null, $"Técnica específica (hidroterapia): não semeado, {UserDecision}."),
        new("50000853", "physiotherapy", false, "Tabela 22 (palavra-chave)", null, $"Técnica específica (Pilates): não semeado, {UserDecision}."),
        new("50000861", "physiotherapy", false, "Tabela 22 (palavra-chave)", null, $"Técnica específica (Pilates): não semeado, {UserDecision}."),
        new("50000870", "physiotherapy", false, "Tabela 22 (palavra-chave)", null, $"Técnica específica (quiropraxia): não semeado, {UserDecision}."),
        new("50000446", "physiotherapy", false, "Tabela 22 (faixa 5000xxxx, sem a palavra fisioterapia)", null, $"Técnica específica (RPG): não semeado, {UserDecision}."),
    ];

    private const string UserDecision = "decisão do usuário 2026-11-29";

    // Rows of Table 22 the check must not miss (brief: psicologia/psicoterapia/avaliação psicológica/fisioterapia).
    [GeneratedRegex(@"psicolog|psicoterap|avalia\w*\s+psicol|fisioterap", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Keyword();

    [GeneratedRegex(@"hospitalar", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Hospital();

    public static (string ZipSha, string EntryName, string EntrySha, List<string[]> Rows) LoadTable22(string releaseZip)
    {
        string zipSha;
        using (var file = File.OpenRead(releaseZip))
            zipSha = Convert.ToHexStringLower(SHA256.HashData(file));
        // The ANS zip stores entry names in the DOS code page (no UTF-8 flag).
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var zip = ZipFile.Open(releaseZip, ZipArchiveMode.Read, Encoding.GetEncoding(850));
        var entry = zip.Entries.Single(e => e.Name.StartsWith("TUSS 22", StringComparison.Ordinal) && e.Name.EndsWith(".xlsx", StringComparison.Ordinal));
        using var buffer = new MemoryStream();
        using (var s = entry.Open())
            s.CopyTo(buffer);
        var entrySha = Convert.ToHexStringLower(SHA256.HashData(buffer.ToArray()));
        buffer.Position = 0;
        var rows = Xlsx.ReadSheet(buffer, n => n.StartsWith("Tab 22", StringComparison.Ordinal)).Rows;
        return (zipSha, entry.FullName, entrySha, rows);
    }

    public static string Run(string releaseZip, DateOnly reference)
    {
        var (zipSha, entryName, entrySha, raw) = LoadTable22(releaseZip);

        var header = raw.FindIndex(r => r.Length > 0 && r[0].Trim() == "Código do Termo");
        if (header < 0 || raw[header].Length < 6 || raw[header][1].Trim() != "Termo" || raw[header][3].Trim() != "Data de início de vigência"
            || raw[header][4].Trim() != "Data de fim de vigência" || raw[header][5].Trim() != "Data de fim de implantação")
            throw new InvalidOperationException("Unexpected Table 22 layout (header row not found or columns changed).");
        var table = new Dictionary<string, TussRow>();
        foreach (var r in raw.Skip(header + 1))
        {
            if (r.Length < 2 || !Regex.IsMatch(r[0].Trim(), @"^\d{8}$"))
                continue;
            var row = new TussRow(r[0].Trim(), r[1].Trim(), Cell(r, 2).Trim(), Date(Cell(r, 3)), Date(Cell(r, 4)), Date(Cell(r, 5)));
            if (!table.TryAdd(row.Code, row))
                throw new InvalidOperationException($"Duplicate code {row.Code} in Table 22.");
        }

        var decided = Decisions.ToDictionary(d => d.Code);
        var keywordRows = table.Values.Where(t => Keyword().IsMatch(t.Term) || Keyword().IsMatch(t.Detail)).Select(t => t.Code);
        var codes = Decisions.Select(d => d.Code).Concat(keywordRows).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToList();

        var sb = new StringBuilder();
        sb.AppendLine("# Conferência TUSS (D-04) — Tabela 22 × catálogo `TussProcedures`");
        sb.AppendLine();
        sb.AppendLine("<!-- Gerado por tools/tuss-check (dotnet run -c Release -- check). Não editar à mão: rodar de novo. -->");
        sb.AppendLine();
        sb.AppendLine("Para o usuário validar (Group F \"com ressalva\", decisão D-04): os códigos vêm de tabelas de operadora e da própria Tabela 22; só os confirmados aqui (existem, vigentes, do psicólogo ou do fisioterapeuta, e escolhidos pelo usuário) são semeados. Os demais ficam listados, não semeados.");
        sb.AppendLine();
        sb.AppendLine("## Fonte");
        sb.AppendLine();
        sb.AppendLine($"- Release TUSS: **{Release}** (Padrão TISS – Setembro/2026, versão vigente na data da conferência)");
        sb.AppendLine($"- Página: {PageUrl}");
        sb.AppendLine($"- Download: {ZipUrl}");
        sb.AppendLine($"- SHA-256 do zip: `{zipSha}`");
        sb.AppendLine($"- Arquivo no zip: `{entryName}` (SHA-256 `{entrySha}`), planilha `Tab 22  VERSÃO {Release}`");
        sb.AppendLine($"- Linhas de código na Tabela 22: {table.Count}");
        sb.AppendLine($"- Data de referência para \"vigente\": {reference:yyyy-MM-dd}");
        sb.AppendLine($"- Reproduzir (de `anamnys-aspire/`): `curl -L -C - -o tuss.zip {ZipUrl}` (repetir até completar; o servidor da ANS interrompe), depois `dotnet run -c Release --project tools/tuss-check -- check tuss.zip design/tuss/2026-11-28-tuss-check.md {reference:yyyy-MM-dd}`");
        sb.AppendLine();
        sb.AppendLine("## Candidatos");
        sb.AppendLine();
        sb.AppendLine("| Código | Descrição ANS (exata) | Início vigência | Fim vigência | Fim implantação | Status | Profissão | Semeado | Origem | Observação |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|");
        var differences = new List<string>();
        var seed = new List<(TussRow Row, string Profession)>();
        foreach (var code in codes)
        {
            table.TryGetValue(code, out var row);
            decided.TryGetValue(code, out var d);
            var profession = d?.Profession ?? Profession(row!);
            var active = row is not null && (row.Start is null || row.Start <= reference) && (row.End is null || row.End >= reference);
            var status = row is null ? "não encontrado" : active ? "vigente" : "não vigente";
            var notHospital = row is not null && !Hospital().IsMatch(row.Term);
            var seeded = d?.Seed == true && active && notHospital && profession is "psychology" or "physiotherapy";
            var note = d?.Note ?? AutoNote(row!, profession);
            sb.AppendLine($"| {code} | {Escape(row?.Term ?? "—")} | {Fmt(row?.Start)} | {Fmt(row?.End)} | {Fmt(row?.ImplementationEnd)} | {status} | {profession} | {(seeded ? "sim" : "não")} | {Escape(d?.Origin ?? "Tabela 22 (palavra-chave)")} | {Escape(note)} |");

            if (row is null)
                differences.Add($"**{code}** ({d?.OperatorLabel ?? "?"}, {d?.Origin}): não existe na Tabela 22 {Release}. Não semeado.");
            else
            {
                if (!active)
                    differences.Add($"**{code}** \"{row.Term}\": não vigente em {reference:yyyy-MM-dd} (fim de vigência {Fmt(row.End)}). Não semeado.");
                if (d?.OperatorLabel is { } label && !Same(label, row.Term))
                    differences.Add($"**{code}**: rótulo da operadora \"{label}\" ≠ descrição ANS \"{row.Term}\" (semeado com a descrição ANS).");
                if (d?.Seed == true && !seeded)
                    differences.Add($"**{code}**: estava previsto para semear, mas a conferência não confirmou (status {status}).");
                if (seeded && d!.Origin.StartsWith("Tabela 22", StringComparison.Ordinal))
                    differences.Add($"**{code}** \"{row.Term}\": não estava entre os candidatos da spec; achado na Tabela 22 e semeado.");
                if (d is { Seed: false } && active && notHospital && profession is "psychology" or "physiotherapy")
                    differences.Add($"**{code}** \"{row.Term}\": vigente, listado mas não semeado — {d.Note}");
                if (row.End is { } end && active)
                    differences.Add($"**{code}** \"{row.Term}\": vigente, mas com fim de vigência marcado para {Fmt(end)}.");
            }
            if (seeded)
            {
                seed.Add((row!, profession));
                if (row!.Detail.Length > 0)
                    differences.Add($"**{code}**: a \"Descrição Detalhada\" não está vazia (\"{row.Detail}\"); conferir duração/regra.");
            }
        }

        sb.AppendLine();
        sb.AppendLine("## Decisão do usuário");
        sb.AppendLine();
        sb.AppendLine("Validado pelo usuário em 2026-11-29 (D-04):");
        sb.AppendLine();
        sb.AppendLine("- **Semear:** os 19 códigos confirmados na primeira conferência (consulta ambulatorial e psicoterapia individual/grupo/casal/família do psicólogo; consulta e atendimentos ambulatoriais do fisioterapeuta), mais as sessões em psicologia 50001183 e 50001191 e **todos os códigos domiciliares** do relatório (psicologia 50001248; fisioterapia 50000241 e todos os atendimentos domiciliares 500002xx–500003xx).");
        sb.AppendLine("- **Não semear:** RPG (50000446), Pilates (50000853, 50000861), quiropraxia (50000870), hidroterapia (50000837, 50000845), todos os códigos hospitalares, 50000519 (reabilitação profissional) e os códigos médicos 2010xxxx.");
        sb.AppendLine("- 50000462 continua fora: não existe na Tabela 22 vigente.");
        sb.AppendLine();
        sb.AppendLine("## Diferenças (geradas)");
        sb.AppendLine();
        foreach (var line in differences)
            sb.AppendLine($"- {line}");
        sb.AppendLine();
        sb.AppendLine("## Lista confirmada para semear (Task 3)");
        sb.AppendLine();
        sb.AppendLine($"{seed.Count} códigos. Colunas na ordem de `TussProcedures`: `Code, Description, Profession, TussTable, MinDurationMinutes, CheckedAgainst, Active`.");
        sb.AppendLine("A Tabela 22 não traz duração (não há coluna de duração e a \"Descrição Detalhada\" está vazia nestes códigos), então `MinDurationMinutes` é `NULL`.");
        sb.AppendLine();
        sb.AppendLine("```sql");
        for (var i = 0; i < seed.Count; i++)
        {
            var (r, p) = seed[i];
            sb.AppendLine($"    ('{r.Code}', '{r.Term.Replace("'", "''")}', '{p}', '22', NULL, '{Release}', true){(i < seed.Count - 1 ? "," : "")}");
        }
        sb.AppendLine("```");
        return sb.ToString();
    }

    private static string Cell(string[] r, int i) => i < r.Length ? r[i] : "";

    // Dates are Excel serial numbers in the official spreadsheet.
    private static DateOnly? Date(string value)
    {
        value = value.Trim();
        if (value.Length == 0)
            return null;
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial))
            return DateOnly.FromDateTime(DateTime.FromOADate(serial));
        if (DateOnly.TryParseExact(value, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return d;
        throw new InvalidOperationException($"Unexpected date value '{value}'.");
    }

    private static string Profession(TussRow row) =>
        row.Code.StartsWith("2010", StringComparison.Ordinal) ? "medicine"
        : Regex.IsMatch(row.Term, "fisioterap", RegexOptions.IgnoreCase) ? "physiotherapy"
        : Regex.IsMatch(row.Term, "psicolog|psicoterap", RegexOptions.IgnoreCase) ? "psychology"
        : "other";

    private static string AutoNote(TussRow row, string profession) =>
        profession == "medicine" ? $"Procedimento médico (grupo 2010): não é do psicólogo/fisioterapeuta; não semeado, {UserDecision}."
        : Hospital().IsMatch(row.Term) ? $"Hospitalar: não semeado, {UserDecision}."
        : "Encontrado por palavra-chave; sem decisão (revisar).";

    private static bool Same(string a, string b) => Normalize(a) == Normalize(b);

    private static string Normalize(string s)
    {
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var ch in d)
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(ch));
        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }

    private static string Fmt(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "—";

    private static string Escape(string s) => s.Replace("|", "\\|");
}
