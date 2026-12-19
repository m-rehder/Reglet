using System.IO.Compression;
using System.Xml.Linq;
using Reglet;

/// <summary>Shapes and text boxes (ADR-0022): the model rules and the DOCX writer, also in a header.</summary>
internal static class DrawingShapeChecks
{
    internal static int Run()
    {
        try
        {
            RejectsInvalidShapes();
            WritesDocx();
            ReadsDocx();
            WritesOdt();
            ReadsOdt();
            RendersPdf();
            KeepsArrowheads();
            KeepsLabels();
            KeepsArrowSizes();
            KeepsTextInsets();
            HoldsTablesAndLists();
            GrowsWithText();
            Console.WriteLine("Drawing shapes: all checks passed.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("Drawing shapes: " + exception);
            return 1;
        }
    }

    private static Length Pt(double value) => Length.FromPoints(value);

    private static DrawingShape Box(string text) => new(
        ShapeKind.TextBox, Pt(200), Pt(60), new Block[] { new Paragraph(new Inline[] { new TextRun(text) }) })
    {
        Fill = Color.FromHex("#EEEEEE"),
        Outline = Color.Black,
        Wrap = ImageWrap.InFront,
        OffsetX = Pt(10),
        OffsetY = Pt(20),
        AltText = "Letterhead",
    };

    private static PortableDocument Document()
        => new(new DocumentMetadata(), new Section(new Block[]
        {
            new DrawingShape(ShapeKind.Rectangle, Pt(100), Pt(50)) { Fill = Color.FromHex("#FF0000"), Rotation = 15 },
            new DrawingShape(ShapeKind.Line, Pt(100), Pt(0)) { Outline = Color.Black, Dash = ShapeDash.Dash, OutlineWidth = Pt(2) },
            new DrawingShape(ShapeKind.Ellipse, Pt(40), Pt(40)) { Outline = Color.Black },
            new DrawingShape(ShapeKind.Freeform, Pt(50), Pt(50), path: new[]
            {
                new ShapePathStep(ShapePathCommand.MoveTo, Pt(0), Pt(0)),
                new ShapePathStep(ShapePathCommand.LineTo, Pt(50), Pt(0)),
                new ShapePathStep(ShapePathCommand.CubicTo, Pt(50), Pt(50), Pt(60), Pt(10), Pt(60), Pt(40)),
                new ShapePathStep(ShapePathCommand.Close, Pt(0), Pt(0)),
            }) { Fill = Color.FromHex("#00FF00") },
            new Paragraph(new Inline[] { new TextRun("Body text") }),
        })
        {
            Header = new HeaderFooter(Box("In the header")),
        });

    private static void RejectsInvalidShapes()
    {
        Throws(() => new DrawingShape(ShapeKind.Rectangle, Pt(0), Pt(10)));
        Throws(() => new DrawingShape(ShapeKind.Line, Pt(0), Pt(0)));
        Throws(() => new DrawingShape(ShapeKind.Rectangle, Pt(-1), Pt(10)));
        Throws(() => new DrawingShape(ShapeKind.TextBox, Pt(10), Pt(10)));
        Throws(() => new DrawingShape(ShapeKind.Rectangle, Pt(10), Pt(10), new Block[] { new PageBreak() }));
        Throws(() => new DrawingShape(ShapeKind.TextBox, Pt(10), Pt(10), new Block[] { new PageBreak() }));
        Throws(() => new DrawingShape(ShapeKind.Freeform, Pt(10), Pt(10), path: new[] { new ShapePathStep(ShapePathCommand.LineTo, Pt(1), Pt(1)) }));
        Throws(() => new DrawingShape(ShapeKind.Rectangle, Pt(10), Pt(10)) { OutlineWidth = Pt(0) });
        Throws(() => new DrawingShape(ShapeKind.Ellipse, Pt(10), Pt(10), new Block[] { new Paragraph(new TextRun("No label")) }));
    }

    private static string Part(byte[] package, string name)
    {
        using var zip = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
        using var reader = new StreamReader((zip.GetEntry(name) ?? throw new InvalidOperationException("Part missing: " + name)).Open());
        return reader.ReadToEnd();
    }

    private static void WritesDocx()
    {
        using var buffer = new MemoryStream();
        new DocxDocumentWriter().WriteAsync(Document(), buffer).GetAwaiter().GetResult();
        var package = buffer.ToArray();
        var body = Part(package, "word/document.xml");
        XDocument.Parse(body);

        Require(body.Contains("prst=\"rect\"") && body.Contains("prst=\"line\"") && body.Contains("prst=\"ellipse\""), "DOCX: preset geometries.");
        Require(body.Contains("rot=\"900000\""), "DOCX: the rotation is in 1/60000 degree.");
        Require(body.Contains("<a:srgbClr val=\"FF0000\""), "DOCX: the fill color.");
        Require(body.Contains("prstDash val=\"dash\"") && body.Contains("w=\"25400\""), "DOCX: dash and outline width (2 pt = 25400 EMU).");
        Require(body.Contains("<a:custGeom") && body.Contains("<a:cubicBezTo") && body.Contains("<a:close"), "DOCX: the freeform is a custom geometry.");
        Require(body.Contains("Body text"), "DOCX: text after the shapes is kept.");

        var header = Part(package, "word/header1.xml");
        XDocument.Parse(header);
        Require(header.Contains("txBox=\"1\"") && header.Contains("<w:txbxContent>") && header.Contains("In the header"), "DOCX: a text box in the header.");
        Require(header.Contains("<wp:anchor") && header.Contains("behindDoc=\"0\"") && header.Contains("descr=\"Letterhead\""), "DOCX: an anchored, described text box.");
        Require(header.Contains("<wp:posOffset>127000</wp:posOffset>"), "DOCX: the offset of 10 pt is 127000 EMU.");
    }

    private static void ReadsDocx()
    {
        using var buffer = new MemoryStream();
        new DocxDocumentWriter().WriteAsync(Document(), buffer).GetAwaiter().GetResult();
        buffer.Position = 0;
        var read = DocumentReader.Read(buffer, DocumentFormat.Docx);
        Require(!read.Warnings.Any(warning => warning.Message.Contains("shape", StringComparison.OrdinalIgnoreCase)), "DOCX read: no shape warning: " + string.Join("|", read.Warnings.Select(warning => warning.Message)));
        var shapes = read.Document.Sections[0].Blocks.OfType<DrawingShape>().ToList();
        Require(shapes.Select(shape => shape.Kind).SequenceEqual(new[] { ShapeKind.Rectangle, ShapeKind.Line, ShapeKind.Ellipse, ShapeKind.Freeform }), "DOCX read: the kinds in order.");
        Require(shapes[0].Fill == Color.FromHex("#FF0000") && shapes[0].Outline is null && Math.Abs(shapes[0].Rotation - 15) < 1e-9, "DOCX read: fill and rotation.");
        Require(shapes[1].Dash == ShapeDash.Dash && shapes[1].OutlineWidth.Points == 2 && shapes[1].Height.Points == 0, "DOCX read: dash, width and a flat line.");
        Require(shapes[3].Path is { Count: 4 } path && path[2].Command == ShapePathCommand.CubicTo && Math.Abs(path[2].X1.Points - 60) < 1e-6 && path[3].Command == ShapePathCommand.Close, "DOCX read: the freeform path.");
        Require(read.Document.Sections[0].Blocks.OfType<Paragraph>().Any(), "DOCX read: the body text follows.");

        var box = (DrawingShape)read.Document.Sections[0].Header!.Blocks.Single();
        Require(box.Kind == ShapeKind.TextBox && box.Wrap == ImageWrap.InFront && box.OffsetX?.Points == 10 && box.OffsetY?.Points == 20 && box.AltText == "Letterhead", "DOCX read: the anchored text box.");
        Require(box.Fill == Color.FromHex("#EEEEEE") && box.Outline == Color.Black, "DOCX read: text box colors.");
        Require(box.Content!.OfType<Paragraph>().Single().Inlines.OfType<TextRun>().Single().Text == "In the header", "DOCX read: the text of the box.");

        // Word's own wrapping: the shape sits in the choice of an alternate content; an unknown geometry is reported.
        var wrapped = RewriteDocumentXml(buffer.ToArray(), xml => xml
            .Replace("<w:drawing>", "<mc:AlternateContent xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\"><mc:Choice Requires=\"wps\"><w:drawing>", StringComparison.Ordinal)
            .Replace("</w:drawing>", "</w:drawing></mc:Choice><mc:Fallback /></mc:AlternateContent>", StringComparison.Ordinal)
            .Replace("prst=\"ellipse\"", "prst=\"star5\"", StringComparison.Ordinal));
        var foreign = DocumentReader.Read(new MemoryStream(wrapped), DocumentFormat.Docx);
        Require(foreign.Document.Sections[0].Blocks.OfType<DrawingShape>().Count() == 3, "DOCX read: shapes in an alternate content are read, the unknown geometry is left out.");
        Require(foreign.Warnings.Any(warning => warning.Message.Contains("star5", StringComparison.Ordinal)), "DOCX read: the unknown geometry is reported.");

        // Theme colors (with a luminance change) and the colors of a shape style.
        var themed = RewriteDocumentXml(buffer.ToArray(), xml => xml
            .Replace("<a:solidFill><a:srgbClr val=\"FF0000\" /></a:solidFill>", "<a:solidFill><a:schemeClr val=\"accent2\"><a:lumMod val=\"50000\" /></a:schemeClr></a:solidFill>", StringComparison.Ordinal)
            .Replace("<a:solidFill><a:srgbClr val=\"00FF00\" /></a:solidFill>", string.Empty, StringComparison.Ordinal)
            .Replace("<wps:bodyPr />", "<wps:style><a:lnRef idx=\"0\"><a:schemeClr val=\"accent1\" /></a:lnRef><a:fillRef idx=\"1\"><a:schemeClr val=\"accent1\"><a:shade val=\"50000\" /></a:schemeClr></a:fillRef></wps:style><wps:bodyPr />", StringComparison.Ordinal));
        var themedRead = DocumentReader.Read(new MemoryStream(themed), DocumentFormat.Docx);
        var themedShapes = themedRead.Document.Sections[0].Blocks.OfType<DrawingShape>().ToList();
        Require(themedShapes[0].Fill is { } darker && Math.Abs(darker.Red - 0x84) <= 1 && Math.Abs(darker.Green - 0x3C) <= 1 && Math.Abs(darker.Blue - 0x0C) <= 1, "DOCX read: a theme color with lumMod (accent2, darker 50%): " + themedShapes[0].Fill);
        Require(themedShapes[3].Fill == Color.FromHex("#223962"), "DOCX read: the fill of the shape style (accent1, shade 50%): " + themedShapes[3].Fill);
        Require(!themedRead.Warnings.Any(warning => warning.Message.Contains("color", StringComparison.OrdinalIgnoreCase)), "DOCX read: theme colors raise no warning.");

        // A second round trip is stable.
        using var again = new MemoryStream();
        new DocxDocumentWriter().WriteAsync(read.Document, again).GetAwaiter().GetResult();
        again.Position = 0;
        Require(DocumentReader.Read(again, DocumentFormat.Docx).Document.Sections[0].Blocks.OfType<DrawingShape>().Count() == 4, "DOCX read: the second round trip keeps the shapes.");
    }

    private static byte[] RewriteDocumentXml(byte[] package, Func<string, string> change)
    {
        using var output = new MemoryStream();
        using (var source = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read))
        using (var target = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in source.Entries)
            {
                using var input = entry.Open();
                using var copy = target.CreateEntry(entry.FullName).Open();
                if (entry.FullName == "word/document.xml")
                {
                    using var reader = new StreamReader(input);
                    using var writer = new StreamWriter(copy);
                    writer.Write(change(reader.ReadToEnd()));
                }
                else
                {
                    input.CopyTo(copy);
                }
            }
        }

        return output.ToArray();
    }

    private static void WritesOdt()
    {
        using var buffer = new MemoryStream();
        var result = new OdtDocumentWriter().WriteAsync(Document(), buffer).GetAwaiter().GetResult();
        Require(!result.HasWarnings, "ODT: no warning: " + string.Join("|", result.Warnings.Select(warning => warning.Message)));
        var package = buffer.ToArray();
        if (Environment.GetEnvironmentVariable("PD_SHAPES_ODT") is { Length: > 0 } output)
        {
            File.WriteAllBytes(output, package);
        }

        Require(DocumentReader.Read(new MemoryStream(package), DocumentFormat.Odt).Document.Sections.Count > 0, "ODT: a document with shapes can be read back.");
        var content = Part(package, "content.xml");
        XDocument.Parse(content);
        Require(content.Contains("<draw:rect ") && content.Contains("<draw:line ") && content.Contains("<draw:ellipse ") && content.Contains("<draw:path "), "ODT: the basic draw elements.");
        Require(content.Contains("draw:transform=\"rotate (-0.2618)"), "ODT: the rotation of 15 degrees clockwise is -0.2618 rad.");
        Require(content.Contains("svg:d=\"M 0 0 L 500 0 C 600 100 600 400 500 500 Z\""), "ODT: the freeform path in tenths of a point.");
        Require(content.Contains("draw:fill-color=\"#FF0000\"") && content.Contains("draw:stroke=\"dash\"") && content.Contains("svg:stroke-width=\"0.071cm\""), "ODT: fill, dash and outline width (2 pt).");
        Require(content.Contains(">Body<"), "ODT: text after the shapes is kept.");

        var styles = Part(package, "styles.xml");
        XDocument.Parse(styles);
        Require(styles.Contains("<draw:stroke-dash ") && styles.Contains("<draw:frame ") && styles.Contains("<draw:text-box>") && styles.Contains("header</text:p>"), "ODT: a text box in the header and the dash styles.");
        Require(styles.Contains("svg:x=\"0.353cm\"") && styles.Contains("text:anchor-type=\"paragraph\""), "ODT: an anchored text box with its offset (10 pt = 0.353 cm).");
    }

    private static void ReadsOdt()
    {
        var anchored = new DrawingShape(ShapeKind.Rectangle, Pt(150), Pt(40)) { Fill = Color.FromHex("#FF0000"), Rotation = 30, Wrap = ImageWrap.InFront, OffsetX = Pt(100), OffsetY = Pt(60) };
        var document = new PortableDocument(new DocumentMetadata(), new Section(Document().Sections[0].Blocks.Append(anchored).ToList())
        {
            Header = Document().Sections[0].Header,
        });
        using var buffer = new MemoryStream();
        new OdtDocumentWriter().WriteAsync(document, buffer).GetAwaiter().GetResult();
        buffer.Position = 0;
        var read = DocumentReader.Read(buffer, DocumentFormat.Odt);
        Require(!read.Warnings.Any(warning => warning.Message.Contains("drawing object", StringComparison.OrdinalIgnoreCase) || warning.Message.Contains("shape", StringComparison.OrdinalIgnoreCase)),
            "ODT read: no shape warning: " + string.Join("|", read.Warnings.Select(warning => warning.Message)));
        var shapes = read.Document.Sections[0].Blocks.OfType<DrawingShape>().ToList();
        Require(shapes.Select(shape => shape.Kind).SequenceEqual(new[] { ShapeKind.Rectangle, ShapeKind.Line, ShapeKind.Ellipse, ShapeKind.Freeform, ShapeKind.Rectangle }), "ODT read: the kinds in order.");
        Require(shapes[0].Fill == Color.FromHex("#FF0000") && shapes[0].Outline is null && Math.Abs(shapes[0].Rotation - 15) < 0.01, "ODT read: fill and rotation.");
        Require(shapes[1].Dash == ShapeDash.Dash && Math.Abs(shapes[1].OutlineWidth.Points - 2) < 0.05 && shapes[1].Height.Points == 0, "ODT read: dash, width and a flat line.");
        Require(shapes[3].Path is { Count: 4 } path && path[2].Command == ShapePathCommand.CubicTo && Math.Abs(path[2].X1.Points - 60) < 0.05 && path[3].Command == ShapePathCommand.Close, "ODT read: the freeform path.");
        Require(Math.Abs(shapes[4].Rotation - 30) < 0.01 && shapes[4].Wrap == ImageWrap.InFront
            && Math.Abs(shapes[4].OffsetX!.Value.Points - 100) < 0.1 && Math.Abs(shapes[4].OffsetY!.Value.Points - 60) < 0.1, "ODT read: an anchored, rotated shape keeps its place.");

        var box = (DrawingShape)read.Document.Sections[0].Header!.Blocks.Single();
        Require(box.Kind == ShapeKind.TextBox && box.Wrap == ImageWrap.InFront && Math.Abs(box.OffsetX!.Value.Points - 10) < 0.05 && box.AltText == "Letterhead", "ODT read: the anchored text box.");
        Require(box.Fill == Color.FromHex("#EEEEEE") && box.Outline == Color.Black, "ODT read: text box colors.");
        Require(box.Content!.OfType<Paragraph>().Single().Inlines.OfType<TextRun>().Select(run => run.Text).Aggregate(string.Concat).Replace('\u00A0', ' ') == "In the header", "ODT read: the text of the box.");
    }

    private static void RendersPdf()
    {
        var body = new List<Block>
        {
            new DrawingShape(ShapeKind.Rectangle, Pt(100), Pt(50)) { Fill = Color.FromHex("#FF0000"), Outline = Color.Black, Rotation = 15 },
            new DrawingShape(ShapeKind.Line, Pt(100), Pt(0)) { Outline = Color.Black, Dash = ShapeDash.Dash },
            new DrawingShape(ShapeKind.Ellipse, Pt(40), Pt(40)) { Outline = Color.Black },
            new DrawingShape(ShapeKind.Freeform, Pt(50), Pt(50), path: new[]
            {
                new ShapePathStep(ShapePathCommand.MoveTo, Pt(0), Pt(0)),
                new ShapePathStep(ShapePathCommand.CubicTo, Pt(50), Pt(50), Pt(60), Pt(10), Pt(60), Pt(40)),
                new ShapePathStep(ShapePathCommand.Close, Pt(0), Pt(0)),
            }) { Fill = Color.FromHex("#00FF00") },
            new DrawingShape(ShapeKind.TextBox, Pt(220), Pt(60), new Block[]
            {
                new Paragraph(new Inline[] { new TextRun("Inline box text") }),
                new Heading(HeadingLevel.Level1, new TextRun("Not an outline entry")),
            }) { Outline = Color.Black },
            new Paragraph(new Inline[] { new TextRun("Body text") }),
            new Heading(HeadingLevel.Level1, new TextRun("Real heading")),
        };
        var document = new PortableDocument(new DocumentMetadata(), new Section(body)
        {
            Header = new HeaderFooter(Box("In the header")),
        });
        using var buffer = new MemoryStream();
        var result = new PdfDocumentWriter().WriteAsync(document, buffer).GetAwaiter().GetResult();
        Require(!result.HasWarnings, "PDF: no warning: " + string.Join("|", result.Warnings.Select(warning => warning.Message)));
        if (Environment.GetEnvironmentVariable("PD_SHAPES_OUT") is { Length: > 0 } output)
        {
            File.WriteAllBytes(output, buffer.ToArray());
        }
        var text = string.Join("\n", DocumentReader.ReadPdfPages(new MemoryStream(buffer.ToArray())));
        Require(text.Contains("In the header", StringComparison.Ordinal), "PDF: a text box in the header.");
        Require(text.Contains("Inline box text", StringComparison.Ordinal) && text.Contains("Body text", StringComparison.Ordinal), "PDF: the text of an inline text box and the body: " + text);
    }

    /// <summary>Arrowheads of lines and open paths: DOCX (a:headEnd, a:tailEnd), ODT (markers) and the PDF.</summary>
    private static void KeepsArrowheads()
    {
        var line = new DrawingShape(ShapeKind.Line, Pt(100), Pt(50)) { Outline = Color.Black, StartArrow = ShapeArrow.Oval, EndArrow = ShapeArrow.Triangle };
        var rising = new DrawingShape(ShapeKind.Freeform, Pt(100), Pt(50), path: new[]
        {
            new ShapePathStep(ShapePathCommand.MoveTo, Pt(0), Pt(50)),
            new ShapePathStep(ShapePathCommand.LineTo, Pt(100), Pt(0)),
        }) { Outline = Color.Black, StartArrow = ShapeArrow.Open, EndArrow = ShapeArrow.Stealth };
        var flat = new DrawingShape(ShapeKind.Line, Pt(80), Pt(0)) { Outline = Color.Black, OutlineWidth = Pt(3), EndArrow = ShapeArrow.Diamond };
        var document = new PortableDocument(new DocumentMetadata(), new Section(new Block[] { line, rising, flat, new Paragraph(new TextRun("After")) }));
        static (ShapeArrow, ShapeArrow)[] Arrows(PortableDocument read)
            => read.Sections[0].Blocks.OfType<DrawingShape>().Select(shape => (shape.StartArrow, shape.EndArrow)).ToArray();
        var expected = new[] { (ShapeArrow.Oval, ShapeArrow.Triangle), (ShapeArrow.Open, ShapeArrow.Stealth), (ShapeArrow.None, ShapeArrow.Diamond) };
        Throws(() => _ = new DrawingShape(ShapeKind.Line, Pt(10), Pt(0)) { EndArrow = (ShapeArrow)42 });

        var docx = Write(document, new DocxDocumentWriter());
        var documentXml = Entry(docx, "word/document.xml");
        Require(documentXml.Contains("<a:headEnd type=\"oval\" />", StringComparison.Ordinal) && documentXml.Contains("<a:tailEnd type=\"triangle\" />", StringComparison.Ordinal),
            "DOCX: the arrowheads are written");
        Require(Arrows(DocumentReader.Read(new MemoryStream(docx), DocumentFormat.Docx).Document).SequenceEqual(expected), "DOCX: the arrowheads read back");
        // A line flipped horizontally runs from its right end: its head is at the model's end.
        var flipped = Rezip(docx, "word/document.xml", xml => xml.Replace("<a:xfrm>", "<a:xfrm flipH=\"1\" flipV=\"1\">", StringComparison.Ordinal));
        Require(Arrows(DocumentReader.Read(new MemoryStream(flipped), DocumentFormat.Docx).Document)[0] == (ShapeArrow.Triangle, ShapeArrow.Oval), "DOCX: a flipped line swaps its ends");

        var odt = Write(document, new OdtDocumentWriter());
        Require(Entry(odt, "styles.xml").Contains("draw:name=\"Arrow\"", StringComparison.Ordinal) && Entry(odt, "content.xml").Contains("draw:marker-end=\"Arrow\"", StringComparison.Ordinal),
            "ODT: the markers are written");
        Require(Arrows(DocumentReader.Read(new MemoryStream(odt), DocumentFormat.Odt).Document).SequenceEqual(expected), "ODT: the arrowheads read back");
        var reversed = Rezip(odt, "content.xml", xml => System.Text.RegularExpressions.Regex.Replace(
            xml, "svg:x1=\"([^\"]*)\" svg:y1=\"([^\"]*)\" svg:x2=\"([^\"]*)\" svg:y2=\"([^\"]*)\"", "svg:x1=\"$3\" svg:y1=\"$4\" svg:x2=\"$1\" svg:y2=\"$2\""));
        Require(Arrows(DocumentReader.Read(new MemoryStream(reversed), DocumentFormat.Odt).Document)[0] == (ShapeArrow.Triangle, ShapeArrow.Oval), "ODT: a line drawn backwards swaps its ends");

        var pdf = Write(document, new PdfDocumentWriter());
        var plain = Write(new PortableDocument(new DocumentMetadata(), new Section(new Block[]
        {
            new DrawingShape(ShapeKind.Line, Pt(100), Pt(50)) { Outline = Color.Black },
            new DrawingShape(ShapeKind.Freeform, Pt(100), Pt(50), path: rising.Path) { Outline = Color.Black },
            new DrawingShape(ShapeKind.Line, Pt(80), Pt(0)) { Outline = Color.Black, OutlineWidth = Pt(3) },
            new Paragraph(new TextRun("After")),
        })), new PdfDocumentWriter());
        var content = PdfStreams.Decompress(pdf);
        var without = PdfStreams.Decompress(plain);
        // Filled heads (oval, triangle, stealth, diamond) and the open one stroked.
        static int Ops(string stream, string op) => stream.Split('\n').Count(line => line.Trim() == op || line.EndsWith(" " + op, StringComparison.Ordinal));
        Require(Ops(content, "f") - Ops(without, "f") == 4 && Ops(content, "S") - Ops(without, "S") == 1,
            "PDF: four filled heads and an open one: " + content);
    }

    /// <summary>
    /// Arrowhead sizes (Word's w and len), the line cut back under a filled head in the PDF, and the arrows of a VML line.
    /// </summary>
    private static void KeepsArrowSizes()
    {
        var sized = new DrawingShape(ShapeKind.Line, Pt(100), Pt(0))
        {
            Outline = Color.Black, OutlineWidth = Pt(2),
            StartArrow = ShapeArrow.Triangle, StartArrowWidth = ShapeArrowSize.Large, StartArrowLength = ShapeArrowSize.Small,
            EndArrow = ShapeArrow.Stealth, EndArrowWidth = ShapeArrowSize.Small, EndArrowLength = ShapeArrowSize.Small,
        };
        var document = new PortableDocument(new DocumentMetadata(), new Section(new Block[] { sized }));
        static string Sizes(DrawingShape shape) => $"{shape.StartArrowWidth}/{shape.StartArrowLength} {shape.EndArrowWidth}/{shape.EndArrowLength}";

        var docx = Write(document, new DocxDocumentWriter());
        var body = Entry(docx, "word/document.xml");
        Require(body.Contains("<a:headEnd type=\"triangle\" w=\"lg\" len=\"sm\" />", StringComparison.Ordinal), "DOCX: the sizes are written: " + body);
        var fromDocx = DocumentReader.Read(new MemoryStream(docx), DocumentFormat.Docx).Document.Sections[0].Blocks.OfType<DrawingShape>().Single();
        Require(Sizes(fromDocx) == "Large/Small Small/Small", "DOCX: the sizes read back: " + Sizes(fromDocx));

        // ODT has the width of a marker only; the length follows it, and a length of its own is reported.
        using (var odtBuffer = new MemoryStream())
        {
            var result = new OdtDocumentWriter().WriteAsync(document, odtBuffer).GetAwaiter().GetResult();
            Require(result.Warnings.Any(warning => warning.Message.Contains("length of an arrowhead", StringComparison.Ordinal)), "ODT: a length of its own is reported");
            var fromOdt = DocumentReader.Read(new MemoryStream(odtBuffer.ToArray()), DocumentFormat.Odt).Document.Sections[0].Blocks.OfType<DrawingShape>().Single();
            Require(Sizes(fromOdt) == "Large/Large Small/Small", "ODT: the widths read back: " + Sizes(fromOdt));
        }

        // In the PDF a filled head covers the end of the line: the line stops short of the tips.
        var stream = PdfStreams.Decompress(Write(document, new PdfDocumentWriter()));
        var stroke = System.Text.RegularExpressions.Regex.Match(stream, @"([\d.]+) ([\d.]+) m\n([\d.]+) ([\d.]+) l\nS");
        var (x1, x2) = (double.Parse(stroke.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), double.Parse(stroke.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture));
        // Both heads are small along the line: 2 x 2 pt (more than the least 0.2 cm x 2/3); a triangle cuts 0.8 of it, a stealth 0.5.
        Require(Math.Abs(x1 - (72 + 0.8 * 4)) < 0.05 && Math.Abs(x2 - (172 - 0.5 * 4)) < 0.05, $"PDF: the line ends under the heads: {x1} {x2}\n{stream}");

        // A VML line (Word 2007 and older): its ends, outline and arrows, drawn backwards so that its ends swap.
        var vml = Rezip(Write(new PortableDocument(new DocumentMetadata(), new Section(new Block[] { new Paragraph(new TextRun("VMLLINE")) })), new DocxDocumentWriter()),
            "word/document.xml", xml => System.Text.RegularExpressions.Regex.Replace(xml, @"<w:r>(?:(?!<w:r>).)*?VMLLINE</w:t></w:r>",
                "<w:r><w:pict><v:line xmlns:v=\"urn:schemas-microsoft-com:vml\" from=\"120pt,10pt\" to=\"20pt,10pt\" strokecolor=\"#FF0000\" strokeweight=\"1.5pt\">"
                + "<v:stroke dashstyle=\"dash\" startarrow=\"block\" startarrowwidth=\"wide\" endarrow=\"oval\" endarrowlength=\"short\"/></v:line></w:pict></w:r>"));
        var vmlRead = DocumentReader.Read(new MemoryStream(vml), DocumentFormat.Docx);
        var vmlLine = vmlRead.Document.Sections[0].Blocks.OfType<DrawingShape>().Single();
        Require(vmlLine is { Kind: ShapeKind.Line, Dash: ShapeDash.Dash, StartArrow: ShapeArrow.Oval, EndArrow: ShapeArrow.Triangle, EndArrowWidth: ShapeArrowSize.Large, StartArrowLength: ShapeArrowSize.Small }
                && vmlLine.Width.Points == 100 && vmlLine.Height.Points == 0 && vmlLine.Outline == Color.FromHex("#FF0000") && vmlLine.OutlineWidth.Points == 1.5,
            $"DOCX: the VML line: {vmlLine.Kind} {vmlLine.Width.Points}x{vmlLine.Height.Points} {vmlLine.StartArrow}/{vmlLine.EndArrow} {Sizes(vmlLine)} {vmlLine.Dash}; "
            + string.Join("|", vmlRead.Warnings.Select(warning => warning.Message)));
    }

    /// <summary>The label of a line or an open path (the text of an ODT connector): DOCX, ODT and the PDF.</summary>
    private static void KeepsLabels()
    {
        var document = new PortableDocument(new DocumentMetadata(), new Section(new Block[]
        {
            new DrawingShape(ShapeKind.Line, Pt(0), Pt(40), new Block[] { new Paragraph(new TextRun("Yes")) }) { Outline = Color.Black, EndArrow = ShapeArrow.Triangle },
            new DrawingShape(ShapeKind.Freeform, Pt(60), Pt(30), new Block[] { new Paragraph(new TextRun("No")) }, new[]
            {
                new ShapePathStep(ShapePathCommand.MoveTo, Pt(0), Pt(0)),
                new ShapePathStep(ShapePathCommand.LineTo, Pt(60), Pt(0)),
                new ShapePathStep(ShapePathCommand.LineTo, Pt(60), Pt(30)),
            }) { Outline = Color.Black },
            new Paragraph(new TextRun("After")),
        }));
        static string[] Labels(PortableDocument read) => read.Sections[0].Blocks.OfType<DrawingShape>()
            .Select(shape => $"{shape.Kind}:{string.Concat(shape.Content?.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<TextRun>()).Select(run => run.Text) ?? [])}").ToArray();
        string[] expected = ["Line:Yes", "Freeform:No"];
        foreach (var (writer, format) in new (IDocumentWriter, DocumentFormat)[] { (new DocxDocumentWriter(), DocumentFormat.Docx), (new OdtDocumentWriter(), DocumentFormat.Odt) })
        {
            var read = DocumentReader.Read(new MemoryStream(Write(document, writer)), format);
            Require(Labels(read.Document).SequenceEqual(expected), $"{format}: the labels read back: " + string.Join("|", Labels(read.Document)));
            Require(!read.Warnings.Any(), $"{format}: no warning: " + string.Join("|", read.Warnings.Select(warning => warning.Message)));
        }

        const string Long = "A label that is much longer than the line it belongs to";
        var labelled = new PortableDocument(new DocumentMetadata(), new Section(new Block[]
        {
            document.Sections[0].Blocks[0], document.Sections[0].Blocks[1],
            new DrawingShape(ShapeKind.Line, Pt(0), Pt(30), new Block[] { new Paragraph(new TextRun(Long)) }) { Outline = Color.Black },
        }));
        var text = string.Join("\n", DocumentReader.ReadPdfPages(new MemoryStream(Write(labelled, new PdfDocumentWriter()))));
        Require(text.Contains("Yes", StringComparison.Ordinal) && text.Contains("No", StringComparison.Ordinal) && text.Contains(Long, StringComparison.Ordinal),
            "PDF: the labels are drawn whole: " + text);

        // Alignment and offset, as LibreOffice's text area: kept by ODT, reported by DOCX, applied by the PDF and HTML.
        DrawingShape Placed(HorizontalFloatAlignment across, VerticalFloatAlignment down, double dx, double dy) => new(
            ShapeKind.Line, Pt(100), Pt(0), new Block[] { new Paragraph(new TextRun("Lbl")) })
        {
            Outline = Color.Black, LabelHorizontalAlignment = across, LabelVerticalAlignment = down, LabelOffsetX = Pt(dx), LabelOffsetY = Pt(dy),
        };
        var placed = Placed(HorizontalFloatAlignment.Left, VerticalFloatAlignment.Bottom, -3, 2.5);
        var placedDocument = new PortableDocument(new DocumentMetadata(), new Section(new Block[] { placed }));
        var odt = DocumentReader.Read(new MemoryStream(Write(placedDocument, new OdtDocumentWriter())), DocumentFormat.Odt).Document.Sections[0].Blocks.OfType<DrawingShape>().Single();
        Require((odt.LabelHorizontalAlignment, odt.LabelVerticalAlignment) == (HorizontalFloatAlignment.Left, VerticalFloatAlignment.Bottom)
            && Math.Abs(odt.LabelOffsetX.Points + 3) < 0.05 && Math.Abs(odt.LabelOffsetY.Points - 2.5) < 0.05,
            $"ODT: the label placement reads back: {odt.LabelHorizontalAlignment} {odt.LabelVerticalAlignment} {odt.LabelOffsetX.Points} {odt.LabelOffsetY.Points}");
        using (var docx = new MemoryStream())
        {
            var result = new DocxDocumentWriter().WriteAsync(placedDocument, docx).GetAwaiter().GetResult();
            Require(result.Warnings.Any(warning => warning.Message.Contains("label", StringComparison.Ordinal)), "DOCX: the label placement is reported");
        }

        // In the PDF the label starts at the left end of the line (plus 2 pt padding, minus the offset) or ends at its right end.
        double LabelX(DrawingShape shape)
        {
            var stream = PdfStreams.Decompress(Write(new PortableDocument(new DocumentMetadata(), new Section(new Block[] { shape })), new PdfDocumentWriter()));
            var match = System.Text.RegularExpressions.Regex.Matches(stream[..stream.IndexOf("(Lbl) Tj", StringComparison.Ordinal)], @"([\d.]+) [\d.]+ Td")[^1];
            return double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        }

        var leftX = LabelX(Placed(HorizontalFloatAlignment.Left, VerticalFloatAlignment.Center, 0, 0));
        var movedX = LabelX(placed);
        var rightX = LabelX(Placed(HorizontalFloatAlignment.Right, VerticalFloatAlignment.Center, 0, 0));
        Require(Math.Abs(leftX - 74) < 0.5 && Math.Abs(movedX - 71) < 0.5 && rightX > 140 && rightX < 172, $"PDF: the label placement: {leftX} {movedX} {rightX}");

        // In HTML the label of the bent path stands on the middle of its box, not clipped by it.
        var bent = (DrawingShape)document.Sections[0].Blocks[1];
        var area = new PositionedArea(Pt(100), Pt(50), new[] { new DrawingShape(ShapeKind.Freeform, bent.Width, bent.Height, bent.Content, bent.Path) { Outline = Color.Black, OffsetX = Pt(10), OffsetY = Pt(5) } });
        var html = System.Text.Encoding.UTF8.GetString(Write(new PortableDocument(new DocumentMetadata(), new Section(new Block[] { area })), new HtmlDocumentWriter()));
        var placedHtml = System.Text.Encoding.UTF8.GetString(Write(new PortableDocument(new DocumentMetadata(), new Section(new Block[]
        {
            new PositionedArea(Pt(120), Pt(20), new[] { new DrawingShape(ShapeKind.Line, Pt(100), Pt(0), placed.Content) { Outline = Color.Black, OffsetX = Pt(10), OffsetY = Pt(10), LabelHorizontalAlignment = HorizontalFloatAlignment.Right, LabelOffsetY = Pt(-5) } }),
        })), new HtmlDocumentWriter()));
        Require(placedHtml.Contains("translate(-100%,-50%);white-space:nowrap;left:110pt;top:5pt", StringComparison.Ordinal), "HTML: the label placement: " + placedHtml);
        Require(html.Contains("left:40pt;top:20pt", StringComparison.Ordinal) && html.Contains(">No<", StringComparison.Ordinal), "HTML: the label on the middle of the box: " + html);
    }

    private static void KeepsTextInsets()
    {
        // Phase 13c: the room between the edge of a text box and its text. Without it every format took its own default,
        // and LibreOffice cut off the text of a narrow ODT frame written to DOCX (Word's 0.1 in a side instead of none).
        var insets = new PageMargins(Pt(1), Pt(2), Pt(3), Pt(4));
        var document = new PortableDocument(new DocumentMetadata(), new Section(new Block[] { WithInsets(Box("Inset"), insets) }));
        foreach (var format in new[] { DocumentFormat.Docx, DocumentFormat.Odt, DocumentFormat.Rtf })
        {
            using var buffer = new MemoryStream();
            DocumentWriter.WriteAsync(document, buffer, format).GetAwaiter().GetResult();
            var back = DocumentReader.Read(new MemoryStream(buffer.ToArray()), format).Document.Sections[0].Blocks.OfType<DrawingShape>().Single();
            Require(back.TextInsets is { } read && Near(read.Top, 1) && Near(read.Right, 2) && Near(read.Bottom, 3) && Near(read.Left, 4),
                $"{format} keeps the insets of a text box: {back.TextInsets?.Top.Points} {back.TextInsets?.Right.Points} {back.TextInsets?.Bottom.Points} {back.TextInsets?.Left.Points}");
        }

        // What the source means without a value: Word's defaults in DOCX, none for an ODT frame.
        using var plain = new MemoryStream();
        DocumentWriter.WriteAsync(new PortableDocument(new DocumentMetadata(), new Section(new Block[] { Box("Plain") })), plain, DocumentFormat.Docx).GetAwaiter().GetResult();
        var docx = DocumentReader.Read(new MemoryStream(plain.ToArray()), DocumentFormat.Docx).Document.Sections[0].Blocks.OfType<DrawingShape>().Single().TextInsets;
        Require(docx is { } word && Near(word.Left, 7.2) && Near(word.Top, 3.6), "DOCX without insets: Word's defaults.");
        var odt = Rezip(Write(new PortableDocument(new DocumentMetadata(), new Section(new Block[] { Box("Frame") })), new OdtDocumentWriter()), "styles.xml", xml => xml);
        // The default room is written per side: LibreOffice ignores the fo:padding shorthand on a frame it reads as a drawing
        // shape, so the text touched the outline.
        Require(Entry(odt, "content.xml") is var content && content.Contains("fo:padding-left=\"0.14cm\"", StringComparison.Ordinal)
            && !content.Contains("fo:padding=", StringComparison.Ordinal), "ODT writes the default room of a box per side.");
        odt = Rezip(odt, "content.xml", xml => System.Text.RegularExpressions.Regex.Replace(xml, "fo:padding-(left|right|top|bottom)=\"0.14cm\"", string.Empty));
        var frame = DocumentReader.Read(new MemoryStream(odt), DocumentFormat.Odt).Document.Sections[0].Blocks.OfType<DrawingShape>().Single().TextInsets;
        Require(frame is { } none && Near(none.Left, 0) && Near(none.Top, 0), "An ODT frame without padding has none.");

        // The PDF lays the text out inside the insets.
        var pdf = System.Text.Encoding.Latin1.GetString(Write(document, new PdfDocumentWriter()));
        Require(pdf.Length > 0, "The PDF is written.");
    }

    private static void HoldsTablesAndLists()
    {
        // A text box holds lists and tables (Word's own templates such as EquityLetter.dotx and LibreOffice's business cards
        // put tables in boxes); they were read as their paragraphs, so the table was flattened.
        var table = new TableBlock(new[]
        {
            new TableRow(new TableCell("Name"), new TableCell("Ada")),
            new TableRow(new TableCell("Phone"), new TableCell("123")),
        });
        var list = new ListBlock("B", [new ListItem(new Paragraph(new TextRun("First"))), new ListItem(new Paragraph(new TextRun("Second")))]);
        var box = new DrawingShape(ShapeKind.TextBox, Pt(200), Pt(120), new Block[] { new Paragraph(new TextRun("Card")), table, list })
        {
            Wrap = ImageWrap.Square,
            Outline = new Color(200, 0, 0),
        };
        var document = new PortableDocument(new DocumentMetadata(), new Section(new Block[] { box, new Paragraph(new TextRun("After")) }))
        {
            Numbering = [new NumberingDefinition("B", [new NumberingLevel { Kind = ListKind.Bullet }])],
        };
        foreach (var format in new[] { DocumentFormat.Docx, DocumentFormat.Odt, DocumentFormat.Rtf, DocumentFormat.Html })
        {
            // HTML writes boxes in a positioned area only.
            var source = format != DocumentFormat.Html ? document : document with
            {
                Sections = [new Section(new Block[] { new PositionedArea(Pt(220), Pt(140), [new DrawingShape(ShapeKind.TextBox, Pt(200), Pt(120), box.Content)]) })],
            };
            using var buffer = new MemoryStream();
            DocumentWriter.WriteAsync(source, buffer, format).GetAwaiter().GetResult();
            var bytes = buffer.ToArray();
            if (format != DocumentFormat.Html)
            {
                var errors = format == DocumentFormat.Docx ? DocxPackageValidator.Validate(bytes) : format == DocumentFormat.Odt ? OdtPackageValidator.Validate(bytes) : [];
                Require(errors.Count == 0, $"{format}: a box with a table is valid: {string.Join("; ", errors)}");
            }

            var read = DocumentReader.Read(new MemoryStream(bytes), format);
            var back = read.Document.Sections.SelectMany(section => section.Blocks).OfType<DrawingShape>().FirstOrDefault()
                ?? read.Document.Sections.SelectMany(section => section.Blocks).OfType<PositionedArea>().SelectMany(area => area.Items).OfType<DrawingShape>().FirstOrDefault();
            Require(back?.Content is { } content
                && content.OfType<TableBlock>().SingleOrDefault() is { Rows.Count: 2 } kept && kept.Rows[1].Cells.Count == 2
                && content.OfType<ListBlock>().SingleOrDefault() is { Items.Count: 2 },
                $"{format} keeps the table and the list of a text box: {string.Join(", ", back?.Content?.Select(block => block.GetType().Name) ?? [])}");
            if (format == DocumentFormat.Odt)
            {
                // A Writer text frame (parent "Frame"): LibreOffice reads any other frame as a drawing shape and drops the
                // table. Its outline is the frame's border; the column styles are laid out across the box and declared.
                var xml = Entry(bytes, "content.xml");
                Require(Entry(bytes, "styles.xml").Contains("style:name=\"Frame\"", StringComparison.Ordinal)
                    && xml.Contains("style:parent-style-name=\"Frame\"", StringComparison.Ordinal)
                    && xml.Contains("fo:border=\"0.035cm solid #C80000\"", StringComparison.Ordinal), "ODT: the box is a text frame with its outline as border.");
                var used = System.Text.RegularExpressions.Regex.Matches(xml, "table:style-name=\"(co[^\"]+)\"").Select(match => match.Groups[1].Value).Distinct();
                Require(used.All(name => xml.Contains("style:name=\"" + name + "\"", StringComparison.Ordinal)), "ODT: the column styles of a table in a box are declared.");
                Require(back!.Outline == new Color(200, 0, 0), "ODT: the outline of the frame is read back.");
            }
        }

        // The PDF lays the table out inside the box.
        var pdf = DocumentReader.Read(new MemoryStream(Write(document, new PdfDocumentWriter())), DocumentFormat.Pdf).Document;
        var text = System.Text.Encoding.UTF8.GetString(Write(pdf, new TextDocumentWriter()));
        Require(text.Contains("Phone", StringComparison.Ordinal) && text.Contains("Second", StringComparison.Ordinal), "The PDF draws the table and the list of the box: " + text);
        var refused = false;
        try
        {
            _ = new DrawingShape(ShapeKind.Line, Pt(100), Pt(0), new Block[] { table });
        }
        catch (ArgumentException)
        {
            refused = true;
        }

        Require(refused, "A label holds no table.");
    }

    private static DrawingShape WithInsets(DrawingShape box, PageMargins insets, bool grows = false) => new(box.Kind, box.Width, box.Height, box.Content)
    {
        Fill = box.Fill, Outline = box.Outline, Wrap = box.Wrap, OffsetX = box.OffsetX, OffsetY = box.OffsetY, AltText = box.AltText, TextInsets = insets,
        GrowsWithText = grows,
    };

    private static void GrowsWithText()
    {
        // Phase 13c: a box that grows with its text (ODT fo:min-height, DOCX a:spAutoFit) was written with a fixed height,
        // and LibreOffice cut off its last lines.
        var tall = new DrawingShape(ShapeKind.TextBox, Pt(100), Pt(10), Enumerable.Range(1, 6).Select(n => (Block)new Paragraph(new TextRun("Line " + n))).ToArray());
        var box = WithInsets(tall, new PageMargins(Pt(0)), grows: true);
        var document = new PortableDocument(new DocumentMetadata(), new Section(new Block[] { box }));
        foreach (var format in new[] { DocumentFormat.Docx, DocumentFormat.Odt, DocumentFormat.Rtf })
        {
            using var buffer = new MemoryStream();
            DocumentWriter.WriteAsync(document, buffer, format).GetAwaiter().GetResult();
            var back = DocumentReader.Read(new MemoryStream(buffer.ToArray()), format).Document.Sections[0].Blocks.OfType<DrawingShape>().Single();
            Require(back.GrowsWithText && Near(back.Height, 10), $"{format} keeps a box that grows with its text and its least height: {back.GrowsWithText} {back.Height.Points}");
        }

        // The PDF draws all six lines; clipped at 10 pt it showed one (the text is in the page either way, so the picture tells).
        string Png(bool grows) => Convert.ToBase64String(PdfRasterizer.RenderPage(new MemoryStream(Write(new PortableDocument(new DocumentMetadata(),
            new Section(new Block[] { WithInsets(tall, new PageMargins(Pt(0)), grows) })), new PdfDocumentWriter())), 1, new PdfRasterOptions { Resolution = 72 }).Png);
        Require(Png(grows: true) != Png(grows: false), "The PDF draws more of a box that grows with its text.");
    }

    private static bool Near(Length length, double points) => Math.Abs(length.Points - points) < 0.05;

    private static byte[] Write(PortableDocument document, IDocumentWriter writer)
    {
        using var buffer = new MemoryStream();
        writer.WriteAsync(document, buffer).GetAwaiter().GetResult();
        return buffer.ToArray();
    }

    private static string Entry(byte[] package, string name)
    {
        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(package));
        using var reader = new StreamReader(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    private static byte[] Rezip(byte[] package, string name, Func<string, string> change)
    {
        using var output = new MemoryStream();
        using (var source = new System.IO.Compression.ZipArchive(new MemoryStream(package)))
        using (var target = new System.IO.Compression.ZipArchive(output, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in source.Entries)
            {
                using var input = entry.Open();
                using var copy = new MemoryStream();
                input.CopyTo(copy);
                var bytes = entry.FullName == name ? System.Text.Encoding.UTF8.GetBytes(change(System.Text.Encoding.UTF8.GetString(copy.ToArray()))) : copy.ToArray();
                using var stream = target.CreateEntry(entry.FullName, entry.FullName == "mimetype" ? System.IO.Compression.CompressionLevel.NoCompression : System.IO.Compression.CompressionLevel.Optimal).Open();
                stream.Write(bytes);
            }
        }

        return output.ToArray();
    }

    private static void Throws(Action action)
    {
        try
        {
            action();
        }
        catch (ArgumentException)
        {
            return;
        }

        throw new InvalidOperationException("Expected an ArgumentException.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
