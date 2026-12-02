using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace Anamnys.Server.Tiss;

// The epilogue hash of a TISS message (mensagemTISS/epilogo/hash).
//
// Rule (ANS, Padrão TISS - Componente Organizacional, setembro de 2026, chapter IX "Componente de Comunicação", section
// "HASH MD-5", item 148, pp. 48-49): "No Padrão TISS o cálculo do hash deve considerar apenas a concatenação do conteúdo das
// tags desprezando as tags XML propriamente ditas. O conteúdo das tags deve ser concatenado e considerado de forma literal [...]
// sem qualquer inserção, supressão, modificação ou ajuste [...]. O encoding a ser utilizado será sempre o ISO-8859-1. [...]
// O hash de uma transação deve conter, em hexadecimal, a representação MD5 dos valores contidos na transação, justapostos,
// lidos da esquerda para a direita. Não devem ser incluídos no cálculo os nomes dos elementos ou dos atributos."
//
// So: every text value of the message in document order (entities already resolved: "&amp;" counts as "&"), the epilogue
// itself (the hash) and an XML signature excluded, joined without separators, encoded ISO-8859-1, MD5, lowercase hexadecimal.
// TissXmlBuilder writes no whitespace between tags, so no reading of the rule can count indentation.
public static class TissHash
{
    public static string Compute(XDocument message)
    {
        var root = message.Root ?? throw new ArgumentException("Empty message.", nameof(message));
        var content = new StringBuilder();
        foreach (var text in root.DescendantNodes().OfType<XText>())
        {
            if (text.Ancestors().Any(a => a.Name == XName.Get("epilogo", TissStandard.Namespace)
                                          || a.Name.NamespaceName == TissStandard.SignatureNamespace))
            {
                continue;
            }
            content.Append(text.Value);
        }
        return Convert.ToHexStringLower(MD5.HashData(Encoding.Latin1.GetBytes(content.ToString())));
    }
}
