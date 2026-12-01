using System.Text;
using Reglet;

/// <summary>HTML as a format (ADR-0032): reader subset, security, writer, round trip, conversion.</summary>
internal static class HtmlChecks
{
    internal static int Run()
    {
        try
        {
            ReadsStructure();
            ReadsEntitiesAndEncodings();
            IsSafe();
            WriterKeepsCssClosed();
            ReadsTables();
            ReadsPageFields();
            WritesAndRoundTrips();
            ConvertsToOtherFormats();
            Console.WriteLine("HTML: all checks passed.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("HTML: " + exception);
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

    private static void WriterKeepsCssClosed()
    {
        // ' and ; were removed from a font name, but browsers decode &#39 and &#59 in the attribute: the name could
        // add any declaration (position:fixed, url() of a foreign server).
        var family = "x&#39&#59background-image:url(https://attacker.example/t)&#59position:fixed&#59x:&#39";
        var document = new PortableDocument(new DocumentMetadata(), new Section(new Paragraph(new TextRun("hello") { FontFamily = family })));
        using var output = new MemoryStream();
        new HtmlDocumentWriter().WriteAsync(document, output).GetAwaiter().GetResult();
        var html = Encoding.UTF8.GetString(output.ToArray());
        var style = html[(html.IndexOf("style=\"", StringComparison.Ordinal) + 7)..];
        style = System.Net.WebUtility.HtmlDecode(style[..style.IndexOf('"')]);
        Require(System.Text.RegularExpressions.Regex.IsMatch(style, "^font-family:'[A-Za-z0-9 ._-]*';$"),
            "HTML: a font name cannot end the CSS string: " + style);
        Require(!html.Contains("&#39&", StringComparison.Ordinal) && !html.Contains("&#59", StringComparison.Ordinal), "HTML: no unterminated character reference in a style: " + html);
    }

    private static ReadResult Read(string html, Encoding? encoding = null)
        => new HtmlDocumentReader().Read(new MemoryStream((encoding ?? new UTF8Encoding(false)).GetBytes(html)));

    private static IReadOnlyList<Block> Blocks(ReadResult result) => result.Document.Sections[0].Blocks;

    private static string Text(Paragraph paragraph) => string.Concat(paragraph.Inlines.OfType<TextRun>().Select(run => run.Text));

    private static void ReadsStructure()
    {
        var result = Read("<html><head><title>Title</title><style>p{color:red}</style></head><body><h1>Head</h1><p>One <b>bold</b> and <i>slanted</i><br>Line<p>Two <a href=\"https://example.org\">Link</a>"
            + "<ul><li>a<ul><li>b</li></ul></li><li>c</ol></body></html>");
        var blocks = Blocks(result);
        Require(result.Document.Metadata.Title == "Title", "title");
        Require(blocks[0] is Heading { Level: HeadingLevel.Level1 }, "heading");
        var first = (Paragraph)blocks[1];
        Require(Text(first) == "One bold and slanted\nLine", "text: " + Text(first));
        Require(first.Inlines.OfType<TextRun>().Any(run => run.Bold == true && run.Text == "bold"), "bold");
        Require(first.Inlines.OfType<TextRun>().Any(run => run.Italic == true), "italic");
        Require(((Paragraph)blocks[2]).Inlines.OfType<Hyperlink>().Single().Target == "https://example.org", "link");
        var list = (ListBlock)blocks[3];
        Require(list.Items.Count == 2 && list.Items[0].Blocks.OfType<ListBlock>().Count() == 1, "nested list");
        Require(!result.Document.Sections[0].Blocks.OfType<Paragraph>().Any(p => Text(p).Contains("color:red", StringComparison.Ordinal)), "style dropped");
        var styled = Blocks(Read("<p style=\"text-align:center\"><span style=\"color:#ff0000;font-size:14pt\">Rot</span></p>"));
        var run = (TextRun)((Paragraph)styled[0]).Inlines[0];
        Require(((Paragraph)styled[0]).Style.Alignment == TextAlignment.Center && run.Color is { Red: 255 } && run.FontSize?.Points == 14, "css subset");
    }

    private static void ReadsEntitiesAndEncodings()
    {
        Require(Text((Paragraph)Blocks(Read("<p>a &amp; b &lt; &#65;&#x42; &auml; &euro; &bogus;</p>"))[0]) == "a & b < AB ä € &bogus;", "entities");
        var latin = Read("<meta charset=\"iso-8859-1\"><p>Crème brûlée</p>", Encoding.Latin1);
        Require(Text((Paragraph)Blocks(latin)[0]) == "Crème brûlée", "latin1");
        var bom = Read("﻿<p>Ü</p>", new UTF8Encoding(true));
        Require(Text((Paragraph)Blocks(bom)[0]) == "Ü", "bom");
        Require(Text((Paragraph)Blocks(Read("<p>a\n   b\t c</p>"))[0]) == "a b c", "whitespace");
    }

    private static void IsSafe()
    {
        var result = Read("<p onclick=\"x()\">T<script>alert(1)</script><a href=\"javascript:alert(1)\">bad</a><img src=\"http://example.org/a.png\" alt=\"Picture\"><iframe src=\"x\"></iframe></p>");
        var paragraph = (Paragraph)Blocks(result)[0];
        Require(!paragraph.Inlines.OfType<Hyperlink>().Any(), "javascript link dropped");
        Require(Text(paragraph).Contains("bad", StringComparison.Ordinal) && Text(paragraph).Contains("Picture", StringComparison.Ordinal), "text kept");
        Require(!Text(paragraph).Contains("alert", StringComparison.Ordinal), "script dropped");
        Require(result.Warnings.Count >= 2, "warnings");
        var deep = Read(string.Concat(Enumerable.Repeat("<div>", 5000)) + "deep");
        Require(Blocks(deep).Count >= 1, "deep nesting survives");
        var image = Blocks(Read("<img src=\"data:image/png;base64," + Convert.ToBase64String(Png()) + "\" alt=\"x\">"));
        Require(image.OfType<ImageBlock>().Count() == 1, "data uri image");
    }

    private static byte[] Png() => Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static void ReadsTables()
    {
        var blocks = Blocks(Read("<table border=1><tr><th>A<th>B<tr><td colspan=2>x</table>"));
        var table = (TableBlock)blocks[0];
        Require(table.Rows.Count == 2 && table.Rows[0].IsHeader && table.Rows[1].Cells[0].ColumnSpan == 2, "table");
        Require(table.Border is { Style: not BorderStyle.None } && table.AutoFit && table.ColumnWidthPercents is null, "border=1 draws a grid, columns by content");

        // As in a browser: no border attribute, no grid; percent widths from the first row, the rest shared.
        var plain = Blocks(Read("<table width=\"100%\"><tr><td style=\"width:50%\">a<td>b<td>c</table><p>after</p>"));
        var widths = (TableBlock)plain[0];
        Require(widths.Border?.Style == BorderStyle.None && !widths.AutoFit && widths.WidthPercent == 100, "plain table: " + widths.Border?.Style);
        Require(widths.ColumnWidthPercents is [50, 25, 25], "first-row percents: " + string.Join(",", widths.ColumnWidthPercents ?? []));
        Require(((Paragraph)plain[1]).Style.SpaceBefore == Typography.ParagraphSpaceAfter, "a paragraph after a table gets space before");

        // Audit 6, nit: a width below 0.1 % is none (a browser keeps the content's width), so the column shares the rest.
        var tiny = (TableBlock)Blocks(Read("<table width=\"100%\"><tr><td width=\"1e-300%\">a<td width=\"50%\">b</table>"))[0];
        Require(tiny.ColumnWidthPercents is [50, 50], "a tiny percent is no width: " + string.Join(",", tiny.ColumnWidthPercents ?? []));

        // col elements win over the cells; a col span repeats its width, a colspan shares it; widths that do not fit are reported and ignored.
        var cols = (TableBlock)Blocks(Read("<table><colgroup><col width=\"20%\"><col span=\"2\" width=\"40%\"></colgroup><tr><td width=\"90%\">a<td>b<td>c</table>"))[0];
        Require(cols.ColumnWidthPercents is [20, 40, 40] && cols.Border?.Style == BorderStyle.None, "col percents: " + string.Join(",", cols.ColumnWidthPercents ?? []));
        var tooWide = Read("<table><tr><td width=\"80%\">a<td width=\"40%\">b<tr><td colspan=\"2\" width=\"10%\">c</table>");
        var shared = (TableBlock)Blocks(Read("<table><tr><td colspan=\"2\" width=\"60%\">a<td>b<tr><td>c<td>d<td>e</table>"))[0];
        Require(shared.ColumnWidthPercents is [30, 30, 40], "colspan shares: " + string.Join(",", shared.ColumnWidthPercents ?? []));

        // A column sized to its longest word keeps the word whole (it was split by rounding: "Pos" | ".").
        using var pdf = new MemoryStream();
        DocumentWriter.WriteAsync(Read("<table><tr><th>Pos.<th>B</table>").Document, pdf, DocumentFormat.Pdf).GetAwaiter().GetResult();
        pdf.Position = 0;
        var text = DocumentReader.ReadPdfPages(pdf)[0];
        Require(text.StartsWith("Pos. B", StringComparison.Ordinal), "an AutoFit column keeps its longest word: " + text);
        Require(((TableBlock)Blocks(tooWide)[0]).ColumnWidthPercents is null && tooWide.Warnings.Count == 1, "widths over 100 % are ignored and reported");
    }

    private static void ReadsPageFields()
    {
        // <span data-field="page|pages"> become page fields; the paragraph takes the font around the first field.
        var html = "<p><span style=\"font-size:8pt\">Seite <span data-field=\"page\">9</span> von <span data-field=\"pages\">9</span></span></p>";
        var paragraph = (Paragraph)Blocks(Read(html))[0];
        Require(paragraph.Inlines is [TextRun { Text: "Seite " }, PageNumberField, TextRun { Text: " von " }, PageCountField],
            "page fields: " + string.Join("|", paragraph.Inlines.Select(inline => inline.GetType().Name)));
        Require(paragraph.Style.FontSize == Length.FromPoints(8), "the field's font size reaches the paragraph");
        Require(Blocks(Read("<p><span data-field=\"other\">x</span></p>"))[0] is Paragraph { Inlines: [TextRun { Text: "x" }] }, "an unknown field stays text");

        // Audit 6, H1: text around the field keeps its own size; only the field takes the paragraph's.
        var big = (Paragraph)Blocks(Read("<p>Seite <span data-field=\"page\" style=\"font-size:30pt\">1</span> von <a href=\"https://example.org\">x</a></p>"))[0];
        Require(big.Style.FontSize == Length.FromPoints(30) && big.Inlines[0] is TextRun { FontSize.Points: 11 }
            && big.Inlines[2] is TextRun { FontSize.Points: 11 } && big.Inlines[3] is Hyperlink { Inlines: [TextRun { FontSize.Points: 11 }] },
            "text around a 30 pt field stays at the default size: " + string.Join("|", big.Inlines.Select(inline => (inline as TextRun)?.FontSize?.Points)));
        var small = (Paragraph)Blocks(Read("<p><span style=\"font-size:8pt\">Seite <span data-field=\"page\">1</span></span> and more text</p>"))[0];
        Require(small.Style.FontSize == Length.FromPoints(8) && small.Inlines[0] is TextRun { FontSize.Points: 8 } && small.Inlines[^1] is TextRun { Text: " and more text", FontSize.Points: 11 },
            "text outside the 8 pt span keeps the default size");

        var document = new PortableDocument(new DocumentMetadata(), new Section(new Block[] { new Paragraph(new TextRun("a")), new PageBreak(), new Paragraph(new TextRun("b")) })
        {
            Footer = new HeaderFooter(paragraph),
        });
        using var pdf = new MemoryStream();
        DocumentWriter.WriteAsync(document, pdf, DocumentFormat.Pdf).GetAwaiter().GetResult();
        pdf.Position = 0;
        var pages = DocumentReader.ReadPdfPages(pdf);
        Require(pages.Count == 2 && pages[1].Contains("Seite 2 von 2", StringComparison.Ordinal), "footer fields in the PDF: " + string.Join(" / ", pages));
    }

    private static PortableDocument Sample()
        => new(new DocumentMetadata { Title = "A & B" }, new Section(new Block[]
        {
            new Heading(HeadingLevel.Level2, new TextRun("Head <1>")),
            new Paragraph(new Inline[] { new TextRun("Bold") { Bold = true }, new TextRun(" and "), new Hyperlink("https://example.org/?a=1&b=2", "Link") }),
            new TableBlock(new[] { new TableRow(new TableCell("x"), new TableCell("y")) { IsHeader = true } }),
            new ImageBlock(Png(), ImageMediaType.Png) { AltText = "Pixel" },
            new Equation(new MathText("x")),
        }));

    private static void WritesAndRoundTrips()
    {
        var stream = new MemoryStream();
        var write = new HtmlDocumentWriter().WriteAsync(Sample(), stream).GetAwaiter().GetResult();
        var html = Encoding.UTF8.GetString(stream.ToArray());
        Require(html.Contains("<title>A &amp; B</title>", StringComparison.Ordinal) && html.Contains("Head &lt;1&gt;", StringComparison.Ordinal), "escaping");
        Require(html.Contains("data:image/png;base64,", StringComparison.Ordinal) && html.Contains("<b>Bold</b>", StringComparison.Ordinal), "content");
        Require(write.Warnings.Any(w => w.Message.Contains("Equation", StringComparison.Ordinal)), "equation reported");
        var back = Blocks(new HtmlDocumentReader().Read(new MemoryStream(stream.ToArray())));
        Require(back[0] is Heading && back.OfType<TableBlock>().Count() == 1 && back.OfType<ImageBlock>().Count() == 1, "round trip");
        Require(((Paragraph)back[1]).Inlines.OfType<Hyperlink>().Single().Target == "https://example.org/?a=1&b=2", "link round trip");
    }

    private static void ConvertsToOtherFormats()
    {
        var html = Encoding.UTF8.GetBytes("<h1>Hello</h1><p>World <b>bold</b></p><ul><li>one</li></ul>");
        foreach (var format in new[] { DocumentFormat.Docx, DocumentFormat.Odt, DocumentFormat.Pdf })
        {
            var read = DocumentReader.Read(new MemoryStream(html), DocumentFormat.Html);
            var output = new MemoryStream();
            DocumentWriter.WriteAsync(read.Document, output, format).GetAwaiter().GetResult();
            Require(output.Length > 200, "convert " + format);
        }

        Require(DocumentReader.Read(new MemoryStream(html), DocumentFormat.Html).Document.Sections[0].Blocks.Count == 3, "facade read");
    }
}
