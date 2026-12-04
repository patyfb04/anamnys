using System.IO.Compression;
using System.Xml;

namespace Anamnys.Tools.TussCheck;

// Minimal reader for one worksheet of an .xlsx file (shared strings and inline values), so the check needs no
// spreadsheet package. Cells are returned by column index (A = 0).
public static class Xlsx
{
    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XmlReaderSettings Safe = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };

    public static (string SheetName, List<string[]> Rows) ReadSheet(Stream xlsx, Func<string, bool> sheetName)
    {
        using var zip = new ZipArchive(xlsx, ZipArchiveMode.Read);
        var shared = ReadSharedStrings(zip);
        var (name, sheet) = FindSheet(zip, sheetName);
        return (name, ReadRows(sheet, shared));
    }

    public static List<string> SheetNames(Stream xlsx)
    {
        using var zip = new ZipArchive(xlsx, ZipArchiveMode.Read);
        var names = new List<string>();
        using var reader = XmlReader.Create(zip.GetEntry("xl/workbook.xml")!.Open(), Safe);
        while (reader.Read())
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "sheet")
                names.Add(reader.GetAttribute("name") ?? "");
        return names;
    }

    private static (string, ZipArchiveEntry) FindSheet(ZipArchive zip, Func<string, bool> sheetName)
    {
        string? name = null, relId = null;
        using (var reader = XmlReader.Create(zip.GetEntry("xl/workbook.xml")!.Open(), Safe))
        {
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "sheet" && sheetName(reader.GetAttribute("name") ?? ""))
                {
                    name = reader.GetAttribute("name");
                    relId = reader.GetAttribute("id", Rel);
                    break;
                }
            }
        }
        if (relId is null)
            throw new InvalidOperationException("Worksheet not found in the workbook.");
        using var rels = XmlReader.Create(zip.GetEntry("xl/_rels/workbook.xml.rels")!.Open(), Safe);
        while (rels.Read())
        {
            if (rels.NodeType == XmlNodeType.Element && rels.LocalName == "Relationship" && rels.GetAttribute("Id") == relId)
            {
                var target = rels.GetAttribute("Target")!.TrimStart('/');
                var path = target.StartsWith("xl/", StringComparison.Ordinal) ? target : "xl/" + target;
                return (name!, zip.GetEntry(path)!);
            }
        }
        throw new InvalidOperationException("Worksheet relationship not found.");
    }

    private static List<string[]> ReadRows(ZipArchiveEntry sheet, List<string> shared)
    {
        var rows = new List<string[]>();
        using var reader = XmlReader.Create(sheet.Open(), Safe);
        var current = new SortedDictionary<int, string>();
        string? cellRef = null, cellType = null;
        var inRow = false;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.NamespaceURI == Main)
            {
                switch (reader.LocalName)
                {
                    case "row":
                        current = new SortedDictionary<int, string>();
                        inRow = !reader.IsEmptyElement;
                        if (!inRow)
                            rows.Add([]);
                        break;
                    case "c":
                        cellRef = reader.GetAttribute("r");
                        cellType = reader.GetAttribute("t");
                        break;
                    case "v":
                        var raw = reader.ReadElementContentAsString();
                        current[ColumnIndex(cellRef)] = cellType == "s" ? shared[int.Parse(raw)] : raw;
                        break;
                    case "is":
                        current[ColumnIndex(cellRef)] = ReadText(reader);
                        break;
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "row" && inRow)
            {
                var width = current.Count == 0 ? 0 : current.Keys.Max() + 1;
                var row = new string[width];
                for (var i = 0; i < width; i++)
                    row[i] = current.TryGetValue(i, out var v) ? v : "";
                rows.Add(row);
                inRow = false;
            }
        }
        return rows;
    }

    private static List<string> ReadSharedStrings(ZipArchive zip)
    {
        var list = new List<string>();
        var entry = zip.GetEntry("xl/sharedStrings.xml");
        if (entry is null)
            return list;
        using var reader = XmlReader.Create(entry.Open(), Safe);
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "si" && reader.NamespaceURI == Main)
                list.Add(ReadText(reader));
        }
        return list;
    }

    // Concatenates every <t> under the current element (rich text runs), skipping phonetic runs.
    private static string ReadText(XmlReader reader)
    {
        if (reader.IsEmptyElement)
            return "";
        var depth = reader.Depth;
        var text = new System.Text.StringBuilder();
        var skipDepth = -1;
        while (reader.Read() && reader.Depth > depth)
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "rPh")
                skipDepth = reader.Depth;
            else if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == skipDepth)
                skipDepth = -1;
            else if (skipDepth < 0 && reader.NodeType is XmlNodeType.Text or XmlNodeType.SignificantWhitespace)
                text.Append(reader.Value);
        }
        return text.ToString();
    }

    private static int ColumnIndex(string? cellRef)
    {
        var index = 0;
        foreach (var ch in cellRef ?? "A")
        {
            if (!char.IsLetter(ch))
                break;
            index = index * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        }
        return index - 1;
    }
}
