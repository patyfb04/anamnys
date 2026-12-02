using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Schema;
using FluentAssertions;

namespace Anamnys.Tests.Tiss;

// The official ANS TISS 4.03.00 schema files committed under anamnys-aspire.Server/Tiss/Schemas/4.03.00 stay identical to
// the published ones and compile as a schema set (design/specs/2026-11-28-tiss-guides-design.md, section 3).
public partial class SchemaFilesTests
{
    private const string TissNamespace = "http://www.ans.gov.br/padroes/tiss/schemas";
    private static readonly string SchemaDirectory = Path.Combine(AppContext.BaseDirectory, "Tiss", "Schemas", "4.03.00");

    [Fact]
    public void SchemaFiles_ComparedWithSourceMd_HaveTheRecordedSha256()
    {
        // Arrange
        var recorded = ReadRecordedHashes();
        var files = Directory.GetFiles(SchemaDirectory, "*.xsd").Select(Path.GetFileName).ToList();

        // Act
        var actual = files.ToDictionary(f => f!, f => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(SchemaDirectory, f!)))));

        // Assert
        recorded.Should().NotBeEmpty();
        actual.Keys.Should().BeEquivalentTo(recorded.Keys);
        actual.Should().BeEquivalentTo(recorded);
    }

    [Fact]
    public void SchemaSet_Compile_HasNoErrorsAndDeclaresMensagemTiss()
    {
        // Arrange
        var errors = new List<string>();
        var set = new XmlSchemaSet { XmlResolver = new LocalSchemaResolver(SchemaDirectory) };
        set.ValidationEventHandler += (_, e) =>
        {
            if (e.Severity == XmlSeverityType.Error)
                errors.Add(e.Message);
        };
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = new LocalSchemaResolver(SchemaDirectory) };
        foreach (var file in new[] { "tissV4_03_00.xsd", "tissWebServicesV4_03_00.xsd" })
        {
            using var reader = XmlReader.Create(Path.Combine(SchemaDirectory, file), settings);
            set.Add(null, reader);
        }

        // Act
        set.Compile();

        // Assert
        errors.Should().BeEmpty();
        set.IsCompiled.Should().BeTrue();
        set.GlobalElements.Contains(new XmlQualifiedName("mensagemTISS", TissNamespace)).Should().BeTrue();
    }

    private static Dictionary<string, string> ReadRecordedHashes()
    {
        var source = File.ReadAllText(Path.Combine(SchemaDirectory, "SOURCE.md"));
        return HashRow().Matches(source).ToDictionary(m => m.Groups["file"].Value, m => m.Groups["hash"].Value);
    }

    [GeneratedRegex(@"^\|\s*(?<file>[\w.\-]+\.xsd)\s*\|\s*(?<hash>[0-9a-f]{64})\s*\|", RegexOptions.Multiline)]
    private static partial Regex HashRow();

    // Resolves only files inside the schema folder; anything else (the external DTD named by xmldsig-core-schema.xsd)
    // resolves to an empty document, so compiling never reaches the network.
    private sealed class LocalSchemaResolver(string directory) : XmlUrlResolver
    {
        private readonly string _root = Path.GetFullPath(directory) + Path.DirectorySeparatorChar;

        public override object? GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn)
        {
            if (absoluteUri.IsFile && Path.GetFullPath(absoluteUri.LocalPath).StartsWith(_root, StringComparison.OrdinalIgnoreCase))
                return base.GetEntity(absoluteUri, role, ofObjectToReturn);
            return new MemoryStream();
        }
    }
}
