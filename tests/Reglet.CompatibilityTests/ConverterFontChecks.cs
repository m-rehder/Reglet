using Reglet;
using Reglet.Converter;

/// <summary>The browser converter loads its fonts only for a document that needs them, and only those it needs.</summary>
internal static class ConverterFontChecks
{
    internal static int Run()
    {
        try
        {
            Loads("Grüße – „wie“ 5 € … \u00A0", "Calibri");
            Loads("\uF0B7 😀", "Calibri");
            Loads("Zażółć gęślą jaźń", "Calibri", "LiberationSans");
            Loads("Привет", "Times New Roman", "LiberationSerif");
            Loads("├── źródło", "Courier New", "LiberationMono");
            Loads("Łódź", "Liberation Sans", "LiberationSans");
            Loads("中文 日本語 한국어 ✓", "Calibri", "LiberationSans", "DroidSansFallback");
            Console.WriteLine("Converter fonts: all checks passed.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("Converter fonts: " + exception);
            return 1;
        }
    }

    /// <summary>The text loads exactly these font families, and with them the PDF has every character.</summary>
    private static void Loads(string text, string family, params string[] expected)
    {
        var document = new PortableDocument(new DocumentMetadata(), new Section(new Paragraph(new TextRun(text))))
        {
            Defaults = DocumentDefaults.Default with { FontFamily = family },
        };
        var loaded = new List<string>();
        var options = PdfFonts.ForAsync(document, file =>
        {
            loaded.Add(file.Split('-', '.')[0]);
            return File.ReadAllBytesAsync(Path.Combine(GoldenPaths.RepositoryRoot, "apps", "Reglet.Converter", "wwwroot", "fonts", file));
        }).GetAwaiter().GetResult();
        Require(loaded.Distinct().SequenceEqual(expected), $"'{text}' loads {string.Join(", ", expected)}, not {string.Join(", ", loaded)}.");

        if (expected.Length > 0)
        {
            using var output = new MemoryStream();
            var result = new PdfDocumentWriter().WriteAsync(document, output, options).GetAwaiter().GetResult();
            Require(result.Warnings.Count == 0, $"The PDF of '{text}' has every character: {string.Join(" | ", result.Warnings.Select(warning => warning.Message))}");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
