using System.Text;
using System.Text.RegularExpressions;
using Reglet;

/// <summary>
/// Phases 13b and 13c: real documents of other applications — LibreOffice's own Writer templates
/// (fixtures/libreoffice-templates, MPL 2.0) and documents made with Word (fixtures/word-documents, public domain or OGL).
/// Each is read without an unmapped drawing object, written to every format (DOCX and ODT valid), and the words of its
/// plain text survive DOCX and ODT; the Word PDFs are rewritten and a page extracted with their text intact.
/// </summary>
internal static class LibreOfficeTemplateChecks
{
    private static string Folder(string name) => Path.Combine(GoldenPaths.RepositoryRoot, "tests", "Reglet.CompatibilityTests", "fixtures", name);

    internal static IEnumerable<string> Files() => new[] { "libreoffice-templates", "word-documents" }
        .SelectMany(name => Directory.GetFiles(Folder(name)))
        .Where(file => file.EndsWith(".odt", StringComparison.Ordinal) || file.EndsWith(".docx", StringComparison.Ordinal)).Order();

    internal static int Run()
    {
        try
        {
            var files = Files().ToList();
            Require(files.Count >= 15, "the fixtures are there: " + files.Count);
            foreach (var file in files)
            {
                var name = Path.GetFileName(file);
                var read = DocumentReader.Read(file);
                Require(!read.Warnings.Any(warning => warning.Message.Contains("drawing object", StringComparison.Ordinal)),
                    name + ": every drawing object is read: " + string.Join("; ", read.Warnings.Select(warning => warning.Message)));
                var words = Words(Text(read.Document));
                // A copy is no longer the unchanged instance: it is written from the model and the kept source parts, valid.
                if (file.EndsWith(".docx", StringComparison.Ordinal))
                {
                    var copy = Write(read.Document with { }, DocumentFormat.Docx);
                    var copyErrors = DocxPackageValidator.Validate(copy);
                    Require(copyErrors.Count == 0, $"{name}: a changed copy is a valid DOCX: {string.Join("; ", copyErrors.Take(3))}");
                }

                foreach (var format in new[] { DocumentFormat.Docx, DocumentFormat.Odt, DocumentFormat.Rtf, DocumentFormat.Pdf, DocumentFormat.Html, DocumentFormat.Markdown })
                {
                    var written = Write(read.Document, format);
                    if (format is DocumentFormat.Docx or DocumentFormat.Odt)
                    {
                        // An unchanged document is written back byte for byte (AF07): it is what the source application wrote.
                        var errors = written.AsSpan().SequenceEqual(File.ReadAllBytes(file)) ? []
                            : format == DocumentFormat.Docx ? DocxPackageValidator.Validate(written) : OdtPackageValidator.Validate(written);
                        Require(errors.Count == 0, $"{name} -> {format} is valid: {string.Join("; ", errors.Take(3))}");
                        var back = Words(Text(DocumentReader.Read(new MemoryStream(written), format).Document));
                        var lost = words.Where(pair => back.GetValueOrDefault(pair.Key) < pair.Value).Select(pair => pair.Key).ToList();
                        Require(lost.Count == 0, $"{name} -> {format}: words lost: {string.Join(" ", lost.Take(10))}");
                    }
                }
            }

            var pdfs = Directory.GetFiles(Folder("word-documents"), "*.pdf").Order().ToList();
            foreach (var file in pdfs)
            {
                var bytes = File.ReadAllBytes(file);
                var words = Words(Text(DocumentReader.Read(new MemoryStream(bytes), DocumentFormat.Pdf).Document));
                using var rewritten = new MemoryStream();
                PdfRewriter.Rewrite(new MemoryStream(bytes), rewritten);
                var back = Words(Text(DocumentReader.Read(new MemoryStream(rewritten.ToArray()), DocumentFormat.Pdf).Document));
                Require(words.All(pair => back.GetValueOrDefault(pair.Key) >= pair.Value), Path.GetFileName(file) + ": the rewritten PDF keeps its text.");
                using var first = new MemoryStream();
                PdfPageOperations.Extract(new MemoryStream(bytes), 1, 1, first);
                Require(DocumentReader.Read(new MemoryStream(first.ToArray()), DocumentFormat.Pdf).Document.Sections.Count == 1, Path.GetFileName(file) + ": the first page is extracted.");
            }

            Console.WriteLine($"Real documents (13b/13c): {files.Count} documents read, written, validated and read back; {pdfs.Count} Word PDFs rewritten and extracted.");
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
