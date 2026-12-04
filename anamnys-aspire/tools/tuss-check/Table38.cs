using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Anamnys.Tools.TussCheck;

// Table 38 (terminologia de mensagens / glosas) of the official TUSS package, for the denial catalog (F-22).
//
//   dotnet run -c Release -- table38 <release.zip> <report.md> <seed.sql>
//   dotnet run -c Release -- sheets  <release.zip>
internal static class Table38
{
    private const string Release = "202609";
    private const string PageUrl = "https://www.gov.br/ans/pt-br/assuntos/prestadores/padrao-para-troca-de-informacao-de-saude-suplementar-2013-tiss/padrao-tiss-setembro-2026";
    private const string ZipUrl = "https://www.ans.gov.br/arquivos/extras/tiss/Padrao_TISS_Representacao_de_Conceitos_em_Saude_202609.zip";

    private static (string ZipSha, string EntryName, string EntrySha, MemoryStream Book) OpenBook(string releaseZip, string entryPrefix)
    {
        string zipSha;
        using (var file = File.OpenRead(releaseZip))
            zipSha = Convert.ToHexStringLower(SHA256.HashData(file));
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var zip = ZipFile.Open(releaseZip, ZipArchiveMode.Read, Encoding.GetEncoding(850));
        var entry = zip.Entries.Single(e => e.Name.StartsWith(entryPrefix, StringComparison.Ordinal) && e.Name.EndsWith(".xlsx", StringComparison.Ordinal));
        var buffer = new MemoryStream();
        using (var s = entry.Open())
            s.CopyTo(buffer);
        var sha = Convert.ToHexStringLower(SHA256.HashData(buffer.ToArray()));
        buffer.Position = 0;
        return (zipSha, entry.FullName, sha, buffer);
    }

    private static readonly DateOnly Reference = new(2026, 12, 3);

    private static bool IsActive(DateOnly? end) => end is null || end >= Reference;

    private static DateOnly? Date(string[] r, int i)
    {
        var v = i < r.Length ? r[i].Trim() : "";
        return v.Length == 0 ? null : DateOnly.FromDateTime(DateTime.FromOADate(double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)));
    }

    private static string Esc(string d) => d.Replace("|", @"\|");

    public static int Sheets(string releaseZip)
    {
        var (_, name, _, book) = OpenBook(releaseZip, "TUSS - Demais terminologias");
        Console.WriteLine(name);
        foreach (var n in Xlsx.SheetNames(book))
            Console.WriteLine($"sheet: {n}");
        return 0;
    }

    public static int Run(string releaseZip, string reportPath, string seedPath)
    {
        var (zipSha, entryName, entrySha, book) = OpenBook(releaseZip, "TUSS - Demais terminologias");
        var (sheet, raw) = Xlsx.ReadSheet(book, n => Regex.IsMatch(n, @"^Tab(ela)?\s*38\b", RegexOptions.IgnoreCase));
        var header = raw.FindIndex(r => r.Length > 1 && r[0].Trim().StartsWith("Código", StringComparison.Ordinal));
        if (header < 0)
            throw new InvalidOperationException("Unexpected Table 38 layout (header row not found).");
        var rows = new List<(string Code, string Description, DateOnly? Start, DateOnly? End)>();
        var seen = new HashSet<string>();
        foreach (var r in raw.Skip(header + 1))
        {
            if (r.Length < 2 || r[0].Trim().Length == 0)
                continue;
            var code = r[0].Trim();
            if (!Regex.IsMatch(code, @"^\d+$"))
                throw new InvalidOperationException($"Unexpected Table 38 code '{code}'.");
            if (!seen.Add(code))
                throw new InvalidOperationException($"Duplicate code {code} in Table 38.");
            rows.Add((code, r[1].Trim(), Date(r, 2), Date(r, 3)));
        }

        var sb = new StringBuilder();
        sb.AppendLine("# Tabela 38 do TUSS (mensagens / glosas) — catálogo `DenialReasons`");
        sb.AppendLine();
        sb.AppendLine("<!-- Gerado por tools/tuss-check (dotnet run -c Release -- table38). Não editar à mão: rodar de novo. -->");
        sb.AppendLine();
        sb.AppendLine("Códigos e descrições exatamente como publicados pela ANS; todos os registros da tabela são semeados (nenhum foi inventado ou omitido).");
        sb.AppendLine();
        sb.AppendLine("## Fonte");
        sb.AppendLine();
        sb.AppendLine($"- Release TUSS: **{Release}** (Padrão TISS – Setembro/2026, o mesmo da conferência D-04 da Tabela 22)");
        sb.AppendLine($"- Página: {PageUrl}");
        sb.AppendLine($"- Download: {ZipUrl}");
        sb.AppendLine($"- SHA-256 do zip: `{zipSha}`");
        sb.AppendLine($"- Arquivo no zip: `{entryName}` (SHA-256 `{entrySha}`), planilha `{sheet}`");
        sb.AppendLine($"- Linhas de código na Tabela 38: {rows.Count} (ativas em {Reference:yyyy-MM-dd}: {rows.Count(x => IsActive(x.End))}; \"ativo\" = sem fim de vigência ou fim de vigência não anterior à data de referência)");
        sb.AppendLine($"- Reproduzir (de `anamnys-aspire/`): `dotnet run -c Release --project tools/tuss-check -- table38 tuss.zip design/tuss/2026-12-03-table38.md <seed.sql>` (o zip é o mesmo de `design/tuss/2026-11-28-tuss-check.md`)");
        sb.AppendLine();
        sb.AppendLine("## Linhas");
        sb.AppendLine();
        sb.AppendLine("| Código | Descrição ANS (exata) | Início vigência | Fim vigência | Ativo |");
        sb.AppendLine("|---|---|---|---|---|");
        foreach (var (c, d, st, en) in rows)
            sb.AppendLine($"| {c} | {Esc(d)} | {st?.ToString("yyyy-MM-dd") ?? "—"} | {en?.ToString("yyyy-MM-dd") ?? "—"} | {(IsActive(en) ? "sim" : "não")} |");
        File.WriteAllText(reportPath, sb.ToString(), new UTF8Encoding(false));

        var sql = new StringBuilder();
        for (var i = 0; i < rows.Count; i++)
            sql.AppendLine($"    ('{rows[i].Code}', '{rows[i].Description.Replace("'", "''")}', '{Release}', {(IsActive(rows[i].End) ? "true" : "false")}){(i < rows.Count - 1 ? "," : "")}");
        File.WriteAllText(seedPath, sql.ToString(), new UTF8Encoding(false));
        Console.WriteLine($"rows: {rows.Count}; written {reportPath} and {seedPath}");
        return 0;
    }
}
