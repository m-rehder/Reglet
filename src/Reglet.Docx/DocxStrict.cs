using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Reglet;

/// <summary>
/// Reads "Strict Open XML" (ISO/IEC 29500 strict, Word's own file type) as the transitional package it corresponds to:
/// the same parts with the transitional namespaces and relationship types, and lengths and percentages with a unit
/// ("36pt", "50%") as the plain numbers transitional files hold. The result is also the preserved source, so a
/// rewritten document is transitional throughout.
/// </summary>
internal static partial class DocxStrict
{
    private const string Prefix = "http://purl.oclc.org/ooxml/";
    private static readonly DateTimeOffset FixedTimestamp = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly XNamespace W = DocxConstants.WordprocessingML;

    [GeneratedRegex(@"^(-?[0-9]{1,9}(?:\.[0-9]{1,9})?)(%|mm|cm|in|pt|pc|pi)$", RegexOptions.CultureInvariant)]
    private static partial Regex Measure();

    /// <summary>Whether the main part uses the strict namespaces (declared on its root element).</summary>
    public static bool IsStrict(ZipArchive zip)
    {
        if (zip.GetEntry(DocxConstants.DocumentPart) is not { } entry)
        {
            return false;
        }

        using var stream = ReaderGuard.OpenBounded(entry);
        var start = new byte[16 * 1024];
        return start.AsSpan(0, stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false))
            .IndexOf("http://purl.oclc.org/ooxml/wordprocessingml/main"u8) >= 0;
    }

    /// <summary>The package with every XML part in its transitional form; other parts are copied.</summary>
    public static byte[] ToTransitional(byte[] package)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in ReaderGuard.ReadPackageParts(package, "DOCX"))
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                entry.LastWriteTime = FixedTimestamp;
                using var stream = entry.Open();
                stream.Write(data.AsSpan().IndexOf("http://purl.oclc.org/ooxml/"u8) >= 0 && DocxFlatOpc.IsXml(data) ? Convert(data) : data);
            }
        }

        return output.ToArray();
    }

    private static byte[] Convert(byte[] data)
    {
        var document = ReaderGuard.LoadXmlPreservingWhitespace(new MemoryStream(data, writable: false));
        foreach (var element in document.Descendants())
        {
            element.Name = Name(element.Name);
            element.ReplaceAttributes(element.Attributes()
                .Where(attribute => attribute.Name.LocalName != "conformance" || element.Parent is not null)
                .Select(attribute => new XAttribute(Name(attribute.Name), attribute.Value))
                .Select(attribute => new XAttribute(attribute.Name, Value(element, attribute)))
                .ToList());
        }

        using var output = new MemoryStream();
        using (var writer = XmlWriter.Create(output, new XmlWriterSettings { Encoding = new UTF8Encoding(false), NewLineHandling = NewLineHandling.Entitize }))
        {
            document.Save(writer);
        }

        return output.ToArray();
    }

    private static XName Name(XName name) => XName.Get(name.LocalName, Uri(name.NamespaceName));

    /// <summary>The transitional form of a strict namespace or relationship type: the year after the first segment, and two names with a hyphen.</summary>
    private static string Uri(string uri)
    {
        if (!uri.StartsWith(Prefix, StringComparison.Ordinal) || uri.IndexOf('/', Prefix.Length) is not (> 0 and var slash))
        {
            return uri;
        }

        var rest = uri[slash..]
            .Replace("extendedProperties", "extended-properties", StringComparison.Ordinal)
            .Replace("customProperties", "custom-properties", StringComparison.Ordinal);
        return "http://schemas.openxmlformats.org/" + uri[Prefix.Length..slash] + "/2006" + rest;
    }

    private static string Value(XElement element, XAttribute attribute)
    {
        var value = attribute.Value;
        if (value.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return Uri(value);
        }

        // Only these vocabularies state measures; a number format of a chart ("0%") or a custom part stays as it is.
        var word = element.Name.Namespace == W && attribute.Name.Namespace == W;
        var drawing = element.Name.NamespaceName.StartsWith("http://schemas.openxmlformats.org/drawingml/2006/", StringComparison.Ordinal);
        var chart = element.Name.NamespaceName == DocxCharts.ChartNamespace;
        if (!(word || drawing) || (chart && attribute.Name.LocalName != "val") || Measure().Match(value) is not { Success: true } match)
        {
            return value;
        }

        var number = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var local = element.Name.LocalName;
        if (match.Groups[2].Value == "%")
        {
            // Table widths count fiftieths of a percent, drawings thousandths; text scale, zoom and charts whole percents.
            number *= word ? attribute.Name.LocalName == "w" ? 50 : 1 : chart ? 1 : 1000;
        }
        else
        {
            var points = number * match.Groups[2].Value switch
            {
                "mm" => 72 / 25.4,
                "cm" => 72 / 2.54,
                "in" => 72,
                "pc" or "pi" => 12,
                _ => 1,
            };
            number = points * (drawing ? 12700 : local is "sz" or "szCs" or "kern" or "position" ? 2 : 20);
        }

        return Math.Round(number).ToString("0", CultureInfo.InvariantCulture);
    }
}
