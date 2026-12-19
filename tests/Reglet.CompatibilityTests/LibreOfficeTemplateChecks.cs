using System.Text;
using System.Text.RegularExpressions;
using Reglet;

/// <summary>
/// Phase 13c: LibreOffice's own Writer templates (fixtures/libreoffice-templates, MPL 2.0). Each is read without an
/// unmapped drawing object, written to every format, and the words of its plain text survive DOCX and ODT.
/// </summary>
internal static class LibreOfficeTemplateChecks
{
    internal static string Fixtures => Path.Combine(GoldenPaths.RepositoryRoot, "tests", "Reglet.CompatibilityTests", "fixtures", "libreoffice-templates");

    internal static IEnumerable<string> Files() => Directory.GetFiles(Fixtures).Where(file => file.EndsWith(".odt", StringComparison.Ordinal) || file.EndsWith(".docx", StringComparison.Ordinal)).Order();

    internal static int Run()
    {
        try
        {
            var files = Files().ToList();
            Require(files.Count >= 10, "the template fixtures are there: " + files.Count);
            foreach (var file in files)
            {
                var name = Path.GetFileName(file);
                var read = DocumentReader.Read(file);
                Require(!read.Warnings.Any(warning => warning.Message.Contains("drawing object", StringComparison.Ordinal)),
                    name + ": every drawing object is read: " + string.Join("; ", read.Warnings.Select(warning => warning.Message)));
                var words = Words(Text(read.Document));
                foreach (var format in new[] { DocumentFormat.Docx, DocumentFormat.Odt, DocumentFormat.Rtf, DocumentFormat.Pdf, DocumentFormat.Html, DocumentFormat.Markdown })
                {
                    var written = Write(read.Document, format);
                    if (format is DocumentFormat.Docx or DocumentFormat.Odt)
                    {
                        var back = Words(Text(DocumentReader.Read(new MemoryStream(written), format).Document));
                        var lost = words.Where(pair => back.GetValueOrDefault(pair.Key) < pair.Value).Select(pair => pair.Key).ToList();
                        Require(lost.Count == 0, $"{name} -> {format}: words lost: {string.Join(" ", lost.Take(10))}");
                    }
                }
            }

            Console.WriteLine($"LibreOffice templates (13c): {files.Count} templates read, written and read back.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("LibreOffice templates (13c): " + exception);
            return 1;
        }
    }

    private static byte[] Write(PortableDocument document, DocumentFormat format)
    {
        using var output = new MemoryStream();
        DocumentWriter.WriteAsync(document, output, format).GetAwaiter().GetResult();
        return output.ToArray();
    }

    private static string Text(PortableDocument document) => Encoding.UTF8.GetString(Write(document, DocumentFormat.Text));

    private static Dictionary<string, int> Words(string text)
        => Regex.Matches(text, @"\w+").GroupBy(match => match.Value.ToLowerInvariant()).ToDictionary(group => group.Key, group => group.Count());

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
