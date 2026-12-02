using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Schema;

namespace Anamnys.Server.Tiss;

// Validates a batch message against the official TISS schema committed under Tiss/Schemas/<version> (SOURCE.md records where
// each file came from). Never reaches the network: only files inside that folder resolve; the external DTD that
// xmldsig-core-schema.xsd names resolves to nothing (its internal entity declarations need DtdProcessing.Parse).
// Each error is the element path plus the validator's message with the offending value taken out, so a message can be shown
// and logged without the patient's data.
public static partial class TissSchemaValidator
{
    public static readonly string SchemaDirectory = Path.Combine(AppContext.BaseDirectory, "Tiss", "Schemas", TissStandard.Version);

    private static readonly Lazy<XmlSchemaSet> Schemas = new(() => Load(new LocalSchemaResolver(SchemaDirectory)));

    public static IReadOnlyList<TissError> Validate(byte[] xml)
    {
        var errors = new List<TissError>();
        var path = new List<string>();
        var guideIndex = 0;
        string? lastText = null;
        var settings = new XmlReaderSettings
        {
            ValidationType = ValidationType.Schema,
            Schemas = Schemas.Value,
            ValidationFlags = XmlSchemaValidationFlags.ProcessIdentityConstraints | XmlSchemaValidationFlags.ReportValidationWarnings,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        };
        settings.ValidationEventHandler += (_, e) =>
            errors.Add(new TissError(string.Join("/", path), Redact(e.Message, lastText)));

        try
        {
            using var reader = XmlReader.Create(new MemoryStream(xml, writable: false), settings);
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        var name = reader.LocalName;
                        if (name == "guiaSP-SADT")
                        {
                            name = $"{name}[{++guideIndex}]";
                        }
                        path.Add(name);
                        lastText = null;
                        if (reader.IsEmptyElement)
                        {
                            path.RemoveAt(path.Count - 1);
                        }
                        break;
                    case XmlNodeType.Text:
                    case XmlNodeType.CDATA:
                        lastText = reader.Value;
                        break;
                    case XmlNodeType.EndElement:
                        // The simple-type check of an element runs when its end tag is read; the path still names it.
                        if (path.Count > 0)
                        {
                            path.RemoveAt(path.Count - 1);
                        }
                        break;
                }
            }
        }
        catch (XmlException)
        {
            errors.Add(new TissError(string.Join("/", path), "O arquivo não é um XML bem formado."));
        }
        return errors;
    }

    // The validator quotes the rejected value ("The value 'x' is invalid", "The string 'x' is not a valid ..."): the value of
    // the element being checked is removed wherever it appears, then any remaining quoted value after "value"/"string".
    private static string Redact(string message, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            message = message.Replace($"'{value}'", "", StringComparison.Ordinal);
            if (value.Length >= 3)
            {
                message = message.Replace(value, "…", StringComparison.Ordinal);
            }
        }
        message = QuotedValue().Replace(message, "$1");
        return message.Replace(TissStandard.Namespace + ":", "ans:", StringComparison.Ordinal);
    }

    [GeneratedRegex(@"\b(value|string|Value|String)\s+'[^']*'")]
    private static partial Regex QuotedValue();

    internal static XmlSchemaSet Load(LocalSchemaResolver resolver)
    {
        var set = new XmlSchemaSet { XmlResolver = resolver };
        var errors = new List<string>();
        set.ValidationEventHandler += (_, e) => errors.Add(e.Message);
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = resolver };
        using (var reader = XmlReader.Create(Path.Combine(SchemaDirectory, $"tissV{TissStandard.Version.Replace('.', '_')}.xsd"), settings))
        {
            set.Add(null, reader);
        }
        set.Compile();
        if (errors.Count > 0)
        {
            throw new InvalidOperationException("The TISS schema files do not compile.");
        }
        return set;
    }

    // Opens only files inside the schema folder (recorded in Opened); any other URI (the W3C DTD that xmldsig-core-schema.xsd
    // names, or anything else) is answered with an empty document without being fetched (recorded in Refused).
    internal sealed class LocalSchemaResolver(string directory) : XmlUrlResolver
    {
        private readonly string _root = Path.GetFullPath(directory) + Path.DirectorySeparatorChar;

        public List<Uri> Opened { get; } = [];
        public List<Uri> Refused { get; } = [];

        public override object? GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn)
        {
            if (absoluteUri.IsFile && Path.GetFullPath(absoluteUri.LocalPath).StartsWith(_root, StringComparison.OrdinalIgnoreCase))
            {
                Opened.Add(absoluteUri);
                return File.OpenRead(absoluteUri.LocalPath);
            }
            Refused.Add(absoluteUri);
            return new MemoryStream();
        }
    }
}
