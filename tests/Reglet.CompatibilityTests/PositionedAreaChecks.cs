using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Reglet;

/// <summary>Positioned areas (ADR-0048): items at fixed places in a block of fixed height, in every writer and the HTML reader.</summary>
internal static class PositionedAreaChecks
{
    internal static int Run()
    {
        try
        {
            RejectsInvalidAreas();
            PdfPlacesItemsExactly();
            DocxAndOdtWriteAGroup();
            HtmlWritesAndReadsTheArea();
            HtmlReadsMillimetres();
            Console.WriteLine("Positioned areas: all checks passed.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("Positioned areas: " + exception);
            return 1;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static Length P(double points) => Length.FromPoints(points);

    private static Paragraph Text(string text) => new(new TextRun(text));

    private static DrawingShape Box(string text, double x, double y, double width = 100, double height = 20)
        => new(ShapeKind.TextBox, P(width), P(height), [Text(text)]) { OffsetX = P(x), OffsetY = P(y) };

    internal static PositionedArea Sample() => new(P(400), P(100),
    [
        Box("Alpha", 0, 0),
        Box("Beta", 200, 50),
        new DrawingShape(ShapeKind.Rectangle, P(50), P(10)) { OffsetX = P(0), OffsetY = P(80), Outline = new Color(0, 0, 0), Fill = new Color(232, 238, 244) },
        new DrawingShape(ShapeKind.Line, P(120), P(0)) { OffsetX = P(250), OffsetY = P(95), Outline = new Color(0, 0, 0) },
    ]);

    private static PortableDocument Document(bool withArea = true) => new(new DocumentMetadata(),
        new Section(withArea ? [Text("Before"), Sample(), Text("After")] : [Text("Before"), Text("After")]));

    private static void RejectsInvalidAreas()
    {
        static bool Throws(Action action)
        {
            try
            {
                action();
                return false;
            }
            catch (ArgumentException)
            {
                return true;
            }
        }

        Require(Throws(() => _ = new PositionedArea(P(0), P(10), [])), "a width of zero");
        Require(Throws(() => _ = new PositionedArea(P(10), P(-1), [])), "a negative height");
        Require(Throws(() => _ = new PositionedArea(P(10), P(10), [Box("x", -1, 0)])), "a negative offset");
        Require(Throws(() => _ = new PositionedArea(P(10), P(10), Enumerable.Range(0, PositionedArea.MaxItems + 1).Select(_ => Box("x", 0, 0)))), "too many items");
        Require(new PositionedArea(P(10), P(10), []).Items.Count == 0, "an empty area is allowed");
    }

    /// <summary>The text of the items lands at their offsets (no inset), and the area takes exactly its height.</summary>
    private static void PdfPlacesItemsExactly()
    {
        var with = Positions(Document());
        var without = Positions(Document(withArea: false));
        Require(Math.Abs(with["Alpha"].X - with["Before"].X) < 0.01, $"the first item starts at the area's left edge: {with["Alpha"].X} vs {with["Before"].X}");
        Require(Math.Abs(with["Beta"].X - with["Alpha"].X - 200) < 0.01 && Math.Abs(with["Beta"].Y - with["Alpha"].Y - 50) < 0.01,
            $"the second item is 200 pt right and 50 pt down: {with["Beta"]} vs {with["Alpha"]}");
        Require(Math.Abs(with["After"].Y - without["After"].Y - 100) < 0.01, $"the area takes exactly its height: {with["After"].Y} vs {without["After"].Y}");

        var pdf = Write(Document(), DocumentFormat.Pdf);
        var texts = new PdfDocumentReader().ReadPageTexts(new MemoryStream(pdf));
        Require(texts.Count == 1 && texts[0].Contains("Alpha", StringComparison.Ordinal) && texts[0].Contains("Beta", StringComparison.Ordinal), "the text is in the PDF");
    }

    /// <summary>The left edge and baseline of each word in the paged HTML, which takes them from the PDF.</summary>
    private static Dictionary<string, (double X, double Y)> Positions(PortableDocument document)
    {
        using var output = new MemoryStream();
        new PdfDocumentWriter().WriteHtmlAsync(document, output).GetAwaiter().GetResult();
        var html = Encoding.UTF8.GetString(output.ToArray());
        var positions = new Dictionary<string, (double X, double Y)>(StringComparer.Ordinal);
        foreach (Match match in Regex.Matches(html, "<text[^>]* x=\"([-\\d.]+)\" y=\"([-\\d.]+)\"[^>]*>([^<]+)</text>"))
        {
            positions.TryAdd(match.Groups[3].Value.Trim(), (double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture)));
        }

        foreach (var word in new[] { "Before", "After" })
        {
            Require(positions.ContainsKey(word), $"\"{word}\" in the paged HTML: {string.Join(", ", positions.Keys)}");
        }

        return positions;
    }

    private static void DocxAndOdtWriteAGroup()
    {
        var xml = Part(Write(Document(), DocumentFormat.Docx), "word/document.xml");
        Require(xml.Contains("<wpg:wgp", StringComparison.Ordinal) && xml.Contains("name=\"Area ", StringComparison.Ordinal), "DOCX: a group named as an area");
        Require(Regex.Matches(xml, "<wps:wsp[ >]").Count == 4, "DOCX: four shapes");
        Require(xml.Contains("lIns=\"0\"", StringComparison.Ordinal) && xml.Contains("w:after=\"0\"", StringComparison.Ordinal), "DOCX: no text inset, no space after the area");
        Require(xml.Contains("Alpha", StringComparison.Ordinal) && xml.Contains("Beta", StringComparison.Ordinal), "DOCX: the text");

        var content = Part(Write(Document(), DocumentFormat.Odt), "content.xml");
        Require(content.Contains("<draw:g ", StringComparison.Ordinal) && content.Contains("Beta", StringComparison.Ordinal), "ODT: a group with the text");
    }

    private static void HtmlWritesAndReadsTheArea()
    {
        var html = Encoding.UTF8.GetString(Write(Document(), DocumentFormat.Html));
        Require(html.Contains("<div class=\"area\" style=\"position:relative;width:400pt;height:100pt\">", StringComparison.Ordinal), "HTML: the area: " + html);
        Require(html.Contains("left:200pt;top:50pt;width:100pt;height:20pt", StringComparison.Ordinal), "HTML: the second item at its place");
        Require(html.Contains("border-top:1pt solid #000000", StringComparison.Ordinal), "HTML: the line as a border");

        var read = DocumentReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(html)), DocumentFormat.Html).Document.Sections[0].Blocks;
        var area = read.OfType<PositionedArea>().Single();
        Require(area.Width.Points == 400 && area.Height.Points == 100 && area.Items.Count == 4, $"HTML round trip: {area.Width.Points} x {area.Height.Points}, {area.Items.Count} items");
        var beta = area.Items[1];
        Require(beta.Kind == ShapeKind.TextBox && beta.OffsetX?.Points == 200 && beta.OffsetY?.Points == 50 && beta.Width.Points == 100 && beta.Height.Points == 20
            && ((Paragraph)beta.Content![0]).Inlines.OfType<TextRun>().Single().Text == "Beta", "HTML round trip: the text box keeps place, size and text");
        Require(area.Items[2].Kind == ShapeKind.Rectangle && area.Items[2].Fill == new Color(232, 238, 244) && area.Items[2].Outline == new Color(0, 0, 0),
            "HTML round trip: the rectangle keeps fill and outline");
        Require(area.Items[3].Kind == ShapeKind.Line && area.Items[3].Width.Points == 120, "HTML round trip: the line");
        Require(read.OfType<Paragraph>().Count() == 2, "the paragraphs around the area stay paragraphs");
    }

    private static void HtmlReadsMillimetres()
    {
        const string Html = """
            <html><body>
            <div style="position:relative;width:170mm;height:30mm">
              <p style="position:absolute;left:10mm;top:5mm;width:50mm;height:6mm">Window address</p>
              <div style="position:absolute;left:100mm;top:0;width:60mm;height:20mm;border:0.5pt solid #333333"><p>Invoice</p><p><b>Number</b></p></div>
            </div>
            <p style="margin-left:1cm">Indented by a centimetre</p>
            </body></html>
            """;
        var result = DocumentReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(Html)), DocumentFormat.Html);
        var blocks = result.Document.Sections[0].Blocks;
        var area = blocks.OfType<PositionedArea>().Single();
        static bool Near(double value, double millimetres) => Math.Abs(value - millimetres * 72 / 25.4) < 0.01;
        Require(Near(area.Width.Points, 170) && Near(area.Height.Points, 30), "the area's size in mm");
        Require(Near(area.Items[0].OffsetX!.Value.Points, 10) && Near(area.Items[0].OffsetY!.Value.Points, 5) && Near(area.Items[0].Width.Points, 50), "the item's place in mm");
        Require(area.Items[1].Content!.Count == 2 && area.Items[1].OutlineWidth.Points == 0.5 && area.Items[1].Outline == new Color(0x33, 0x33, 0x33),
            "a box with two paragraphs and a border");
        Require(Near(blocks.OfType<Paragraph>().Single().Style.LeftIndent?.Points ?? 0, 10), "cm works outside areas too: " + blocks.OfType<Paragraph>().Single().Style.LeftIndent);
    }

    private static byte[] Write(PortableDocument document, DocumentFormat format)
    {
        using var output = new MemoryStream();
        DocumentWriter.WriteAsync(document, output, format).GetAwaiter().GetResult();
        return output.ToArray();
    }

    private static string Part(byte[] package, string name)
    {
        using var zip = new ZipArchive(new MemoryStream(package));
        using var reader = new StreamReader(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }
}
