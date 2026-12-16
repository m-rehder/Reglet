using System.Globalization;
using System.IO.Compression;
using System.Text;
using Reglet;

/// <summary>Faults found with real Word files (Apache POI, Open-XML-SDK): each one in its smallest form.</summary>
internal static class CorpusFindingChecks
{
    private const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    internal static int Run()
    {
        try
        {
            ReadsRowsAndCellsInContentControls();
            ReadsOrphanMergesAndSurplusGridColumns();
            ReadsStrictDocuments();
            ReadsVmlTextBoxes();
            WritesOdtListsAtTheirLevel();
            ReadsOdtListHeaders();
            WritesValidOdtNamesBandsAndFields();
            WritesOdtTableBreaksWithSpans();
            WritesCmykJpeg();
            WritesPlainTextOfCellsAndBoxes();
            WritesPicturesInTextBoxes();
            WritesNumberedHeadings();
            WritesOdtColumnBreaksAndProperties();
            WritesTabDefaultsAndMergedTables();
            KeepsOdtPartsWithoutMediaType();
            ReadsOdtTextInShapesAndNoteLists();
            ReadsShapeGroups();
            ReadsLandscapePages();
            Console.WriteLine("Corpus findings: all checks passed.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("Corpus findings: " + exception);
            return 1;
        }
    }

    private static string P(string text) => $"<w:p><w:r><w:t>{text}</w:t></w:r></w:p>";

    private static string Cell(string text, string properties = "") => $"<w:tc><w:tcPr>{properties}</w:tcPr>{P(text)}</w:tc>";

    private static string Control(string content) => $"<w:sdt><w:sdtPr/><w:sdtContent>{content}</w:sdtContent></w:sdt>";

    private static void ReadsRowsAndCellsInContentControls()
    {
        var read = Docx("<w:tbl><w:tblGrid><w:gridCol w:w='2000'/><w:gridCol w:w='2000'/></w:tblGrid>"
            + $"<w:tr>{Cell("a")}{Control(Cell("b"))}</w:tr>"
            + Control($"<w:tr>{Cell("c")}<w:customXml>{Cell("d")}</w:customXml></w:tr>")
            + "</w:tbl>");
        var table = (TableBlock)read.Sections[0].Blocks[0];
        Require(table.Rows.Count == 2 && table.Rows.All(row => row.Cells.Count == 2), "Rows and cells in content controls.");
        Require(Text(read) == "a\tb\nc\td\n", "The text of wrapped cells: " + Text(read));
    }

    private static void ReadsOrphanMergesAndSurplusGridColumns()
    {
        // A continued merge with nothing above it keeps its cell; a real one is still covered.
        var read = Docx("<w:tbl><w:tblGrid><w:gridCol w:w='2000'/><w:gridCol w:w='2000'/><w:gridCol w:w='900'/></w:tblGrid>"
            + $"<w:tr>{Cell("a", "<w:vMerge/>")}{Cell("b", "<w:vMerge w:val='restart'/>")}</w:tr>"
            + $"<w:tr>{Cell("", "<w:vMerge/>")}{Cell("", "<w:vMerge/>")}</w:tr></w:tbl>");
        var table = (TableBlock)read.Sections[0].Blocks[0];
        Require(table.Rows[0].Cells.Count == 2 && table.Rows[0].Cells.All(cell => cell.RowSpan == 2) && table.Rows[1].Cells.Count == 0, "Merges.");
        Require(table.ColumnWidths is { Count: 2 }, "A grid column without cells is left out.");
        foreach (var format in new[] { DocumentFormat.Odt, DocumentFormat.Rtf, DocumentFormat.Pdf })
        {
            Require(Write(read, format).Length > 0, "Written as " + format);
        }
    }

    private static void ReadsStrictDocuments()
    {
        var package = Package(
            ("word/document.xml", "<w:document xmlns:w='http://purl.oclc.org/ooxml/wordprocessingml/main' w:conformance='strict'><w:body>"
                + "<w:p><w:pPr><w:ind w:start='36pt'/><w:jc w:val='end'/></w:pPr><w:r><w:rPr><w:sz w:val='14pt'/></w:rPr><w:t>Strict</w:t></w:r></w:p>"
                + "<w:tbl><w:tblPr><w:tblW w:w='50%' w:type='pct'/></w:tblPr><w:tblGrid><w:gridCol w:w='100pt'/></w:tblGrid><w:tr>" + Cell("x") + "</w:tr></w:tbl>"
                + "</w:body></w:document>"));
        var read = DocumentReader.Read(new MemoryStream(package), DocumentFormat.Docx).Document;
        var paragraph = (Paragraph)read.Sections[0].Blocks[0];
        var table = (TableBlock)read.Sections[0].Blocks[1];
        Require(paragraph.Style.LeftIndent?.Points == 36 && paragraph.Style.Alignment == TextAlignment.Right, "Strict paragraph measures.");
        Require(paragraph.Inlines.OfType<TextRun>().Single().FontSize?.Points == 14, "A strict font size counts half points.");
        Require(table.WidthPercent == 50 && table.ColumnWidths?[0].Points == 100, "Strict table measures.");
        Require(!Entry(Write(read, DocumentFormat.Docx), "word/document.xml").Contains("purl.oclc.org", StringComparison.Ordinal), "Written as transitional.");
    }

    private static void ReadsVmlTextBoxes()
    {
        static string Box(string attributes) => "<w:p><w:r><w:pict xmlns:v='urn:schemas-microsoft-com:vml' xmlns:w10='urn:schemas-microsoft-com:office:word'>"
            + $"<v:shape {attributes}><v:textbox><w:txbxContent>{P("In the box")}</w:txbxContent></v:textbox><w10:wrap type='square'/></v:shape></w:pict></w:r></w:p>";
        var box = Docx(Box("style='position:absolute;margin-left:10pt;margin-top:1in;width:200pt;height:50pt;mso-position-horizontal-relative:page' fillcolor='#9bbb59 [3206]' stroked='f'"))
            .Sections[0].Blocks.OfType<DrawingShape>().Single();
        Require(box.Kind == ShapeKind.TextBox && box.Width.Points == 200 && box.Height.Points == 50 && box.Wrap == ImageWrap.Square, "VML size and wrapping.");
        Require(box.OffsetX?.Points == 10 && box.OffsetY?.Points == 72 && box.HorizontalRelativeTo == HorizontalAnchor.Page, "VML position.");
        Require(box.Fill == Color.FromHex("#9BBB59") && box.Outline is null && box.Content is [Paragraph], "VML look and content.");

        // In a table cell Word places it against the cell.
        var cell = Docx("<w:tbl><w:tr><w:tc>" + Box("style='position:absolute;width:9pt;height:9pt;mso-position-horizontal-relative:page;mso-position-vertical-relative:page'") + "</w:tc></w:tr></w:tbl>");
        var inCell = ((TableBlock)cell.Sections[0].Blocks[0]).Rows[0].Cells[0].Blocks.OfType<DrawingShape>().Single();
        Require(inCell.HorizontalRelativeTo == HorizontalAnchor.Column && inCell.VerticalRelativeTo == VerticalAnchor.Paragraph, "VML in a cell.");

        // Without a usable size it is reported as before, not guessed.
        var odd = DocumentReader.Read(new MemoryStream(Package(("word/document.xml", Body(Box("style='width:x;height:'"))))), DocumentFormat.Docx);
        Require(odd.Warnings.Count > 0 && !odd.Document.Sections[0].Blocks.OfType<DrawingShape>().Any(), "A box without a size is reported.");
    }

    private static PortableDocument Lists(params Block[] blocks)
    {
        var levels = new[] { "%1", "%1.%2", "%1.%2.%3" }.Select(label => new NumberingLevel { Kind = ListKind.Number, Label = label }).ToList();
        return new PortableDocument(new DocumentMetadata(), new Section(blocks)) { Numbering = [new NumberingDefinition("N", levels)] };
    }

    private static ListBlock Item(string text, int level) => new("N", [new ListItem(new Paragraph(new TextRun(text)))]) { NestingLevel = level };

    private static void WritesOdtListsAtTheirLevel()
    {
        // Word's headings number like this: every paragraph a list of its own at its level.
        var document = Lists(Item("a", 1), Item("b", 2), Item("c", 2), Item("d", 3), Item("e", 1), Item("f", 2));
        const string Expected = "1\ta\n\t1.1\tb\n\t1.2\tc\n\t\t1.2.1\td\n2\te\n\t2.1\tf\n";
        Require(Text(document) == Expected, "The numbers of the model: " + Text(document));
        var odt = Write(document, DocumentFormat.Odt);
        var read = DocumentReader.Read(new MemoryStream(odt), DocumentFormat.Odt).Document;
        Require(Text(read) == Expected, "The numbers after ODT: " + Text(read));
        Require(read.Sections[0].Blocks.Cast<ListBlock>().Select(list => list.NestingLevel).SequenceEqual([1, 2, 2, 3, 1, 2]), "The levels after ODT.");
        Valid(odt, "ODT lists");

        // A numbered level whose label shows no number (old Word lists with "*").
        var star = new PortableDocument(new DocumentMetadata(), new Section(Item("a", 1)))
        {
            Numbering = [new NumberingDefinition("N", [new NumberingLevel { Kind = ListKind.Number, Label = "*" }])],
        };
        Require(Text(DocumentReader.Read(new MemoryStream(Write(star, DocumentFormat.Odt)), DocumentFormat.Odt).Document) == "*\ta\n", "A label without a number.");
    }

    private static void ReadsOdtListHeaders()
    {
        const string Namespaces = "xmlns:office='urn:oasis:names:tc:opendocument:xmlns:office:1.0' xmlns:text='urn:oasis:names:tc:opendocument:xmlns:text:1.0'";
        var package = Package(("content.xml", $"<office:document-content {Namespaces}><office:body><office:text><text:list>"
            + "<text:list-header><text:p>No number</text:p></text:list-header><text:list-item><text:p>One</text:p></text:list-item>"
            + "</text:list></office:text></office:body></office:document-content>"));
        var blocks = DocumentReader.Read(new MemoryStream(package), DocumentFormat.Odt).Document.Sections[0].Blocks;
        Require(blocks is [Paragraph, ListBlock { Items.Count: 1 }], "The paragraphs of a list header are read without a number.");
    }

    private static void WritesValidOdtNamesBandsAndFields()
    {
        var style = new ParagraphStyle { StyleName = "1 st" };
        var section = new Section(
        [
            new Paragraph(new TextRun("Styled") { CharacterStyleName = "1Char" }) { Style = style },
            new Paragraph([new Bookmark("Target"), new TextRun("t"), new BookmarkEnd("Target"), new Field("REF Target", "two words")]),
        ])
        {
            FirstHeader = new HeaderFooter(new Paragraph(new TextRun("First"))),
            EvenFooter = new HeaderFooter(new Paragraph(new TextRun("Even"))),
        };
        var odt = Write(
            new PortableDocument(new DocumentMetadata(), section) { Styles = [style], CharacterStyles = [new CharacterStyle("1Char") { Bold = true }] },
            DocumentFormat.Odt);
        Valid(odt, "ODT names, bands and fields");
        Require(Entry(odt, "styles.xml").Contains("style:name=\"_31_Char\" style:display-name=\"1Char\"", StringComparison.Ordinal), "The display name is the name itself.");
        var read = DocumentReader.Read(new MemoryStream(odt), DocumentFormat.Odt).Document.Sections[0];
        Require(Entry(odt, "styles.xml").Contains("<style:header style:display=\"false\">", StringComparison.Ordinal), "LibreOffice needs the general band.");
        Require(read.Header is null && read.FirstHeader is not null && read.Footer is null && read.EvenFooter is not null, "The empty general band is not read.");
        Require(((Paragraph)read.Blocks[0]).Inlines.OfType<TextRun>().First().CharacterStyleName == "_31_Char", "The style reference survives.");
    }

    private static void WritesOdtTableBreaksWithSpans()
    {
        // The table after a page break carries a style of its own, whose width counted cells instead of columns.
        var table = new TableBlock([new TableRow([new TableCell("a") { ColumnSpan = 2 }, new TableCell("b")])])
        {
            ColumnWidths = [Length.FromPoints(50), Length.FromPoints(60), Length.FromPoints(70)],
        };
        Valid(Write(new PortableDocument(new DocumentMetadata(), new Section([new Paragraph(new TextRun("x")), new PageBreak(), table])), DocumentFormat.Odt), "ODT table after a break");
    }

    private static void WritesCmykJpeg()
    {
        // The size header of a four-component JPEG is enough: the PDF takes the data as it is.
        byte[] Jpeg(bool adobe) =>
        [
            0xFF, 0xD8, .. adobe ? new byte[] { 0xFF, 0xEE, 0, 14, (byte)'A', (byte)'d', (byte)'o', (byte)'b', (byte)'e', 0, 100, 0, 0, 0, 0, 2 } : [],
            0xFF, 0xC0, 0, 20, 8, 0, 4, 0, 4, 4, 1, 0x11, 0, 2, 0x11, 0, 3, 0x11, 0, 4, 0x11, 0, 0xFF, 0xD9,
        ];
        PortableDocument Document(bool adobe) => new(new DocumentMetadata(), new Section(new ImageBlock(Jpeg(adobe), ImageMediaType.Jpeg)));
        string Pdf(bool adobe) => Encoding.Latin1.GetString(Write(Document(adobe), DocumentFormat.Pdf));
        Require(Pdf(false).Contains("/DeviceCMYK /BitsPerComponent", StringComparison.Ordinal), "A CMYK JPEG.");
        Require(Pdf(true).Contains("/DeviceCMYK /Decode [1 0 1 0 1 0 1 0]", StringComparison.Ordinal), "Adobe's CMYK is inverted.");
        try
        {
            new PdfDocumentWriter().WriteAsync(Document(false), new MemoryStream(), new PdfWriteOptions { PdfA = PdfAConformance.PdfA2b }).GetAwaiter().GetResult();
            throw new InvalidOperationException("CMYK in PDF/A with an sRGB output intent must be refused.");
        }
        catch (UnsupportedFeatureException)
        {
        }
    }

    private static void WritesPlainTextOfCellsAndBoxes()
    {
        var inner = new TableBlock([new TableRow([new TableCell("in"), new TableCell("ner")])]);
        var cell = new TableCell([new Paragraph(new TextRun("cell")), Item("one", 1), inner]);
        var document = Lists(
            new TableBlock([new TableRow([cell, new TableCell("next")])]),
            new DrawingShape(ShapeKind.TextBox, Length.FromPoints(90), Length.FromPoints(30), [new Paragraph(new TextRun("box"))]),
            new FormField(FormFieldKind.Text, "name") { Value = "value" },
            new Paragraph([new TextRun("see "), new Field("REF x", "result")]));
        Require(Text(document) == "cell 1 one in ner\tnext\nbox\nvalue\nsee result\n", "Plain text: " + Text(document));
    }

    private static void WritesPicturesInTextBoxes()
    {
        var picture = new ImageBlock(TestImages.RgbPng(4, 4, 255, 0, 0), ImageMediaType.Png);
        var box = new DrawingShape(ShapeKind.TextBox, Length.FromPoints(90), Length.FromPoints(60), [new Paragraph([new TextRun("x"), new InlineImage(picture)])]);
        foreach (var format in new[] { DocumentFormat.Docx, DocumentFormat.Odt })
        {
            Valid(Write(Lists(box), format), "A picture in a text box as " + format);
            // The same for a picture in the text of a note.
            var note = new Footnote(new Paragraph([new TextRun("n"), new InlineImage(picture)]));
            Valid(Write(Lists(new Paragraph([new TextRun("x"), note])), format), "A picture in a note as " + format);
        }
    }

    private static void WritesNumberedHeadings()
    {
        // A heading as the first block of an item carries the number (it had none, and an empty numbered paragraph followed).
        var document = Lists(new ListBlock("N", [new ListItem(new Heading(HeadingLevel.Level1, new TextRun("One"))), new ListItem(new Heading(HeadingLevel.Level1, new TextRun("Two")))]));
        var docx = Write(document, DocumentFormat.Docx);
        Require(Text(DocumentReader.Read(new MemoryStream(docx), DocumentFormat.Docx).Document) == "1\tOne\n2\tTwo\n", "Numbered headings in DOCX.");
        var xml = Entry(docx, "word/document.xml");
        Require(xml.Split("<w:numPr>").Length == 3 && xml.Split("<w:p>").Length == 3, "No empty numbered paragraph.");
        Require(Text(DocumentReader.Read(new MemoryStream(Write(document, DocumentFormat.Rtf)), DocumentFormat.Rtf).Document) == "1\tOne\n2\tTwo\n", "Numbered headings in RTF.");
    }

    private static void WritesOdtColumnBreaksAndProperties()
    {
        var section = new Section([new Paragraph(new TextRun("a")), new ColumnBreak(), new Paragraph([new DocPropertyField("Project")])]) { TextColumns = 2 };
        var odt = Write(
            new PortableDocument(new DocumentMetadata { CustomProperties = new Dictionary<string, string> { ["Project"] = "R" } }, section), DocumentFormat.Odt);
        Valid(odt, "ODT column break and property field");
        var blocks = DocumentReader.Read(new MemoryStream(odt), DocumentFormat.Odt).Document.Sections[0].Blocks;
        Require(blocks is [Paragraph, ColumnBreak, Paragraph { Inlines: [DocPropertyField { Name: "Project" }] }], "Column break and property field after ODT.");
    }

    private static void WritesTabDefaultsAndMergedTables()
    {
        // Tab stops among the document defaults are child elements; attributes written after them failed.
        var defaults = DocumentDefaults.Default with { ParagraphStyle = new ParagraphStyle { TabStops = [new TabStop(Length.FromPoints(90))] } };
        Valid(Write(new PortableDocument(new DocumentMetadata(), new Section(new Paragraph(new TextRun("x")))) { Defaults = defaults }, DocumentFormat.Odt), "ODT tab defaults");

        // A column only rows below a merged cell reach, and a grid that is too short and too wide.
        var read = Docx("<w:tbl><w:tblGrid><w:gridCol w:w='20000'/></w:tblGrid>"
            + $"<w:tr>{Cell("a", "<w:vMerge w:val='restart'/>")}{Cell("b")}</w:tr><w:tr>{Cell("", "<w:vMerge/>")}{Cell("c")}{Cell("d")}</w:tr></w:tbl>");
        Require(((TableBlock)read.Sections[0].Blocks[0]).ColumnWidths is { Count: 3 }, "Every column has a width.");
        Require(Write(read, DocumentFormat.Odt).Length > 0 && Write(read, DocumentFormat.Pdf).Length > 0, "Written with them.");
    }

    private static void ReadsOdtTextInShapesAndNoteLists()
    {
        const string Shape = "<draw:rect svg:width=\"90pt\" svg:height=\"60pt\"><text:p>in shape</text:p></draw:rect>";
        const string Note = "<text:note text:note-class=\"footnote\"><text:note-citation>1</text:note-citation><text:note-body><text:list><text:list-item><text:p>in list</text:p></text:list-item></text:list></text:note-body></text:note>";
        var content = "<office:document-content xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\""
            + " xmlns:draw=\"urn:oasis:names:tc:opendocument:xmlns:drawing:1.0\" xmlns:svg=\"urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0\">"
            + "<office:body><office:text><text:p>x" + Shape + Note + "</text:p></office:text></office:body></office:document-content>";
        using var package = new MemoryStream();
        using (var zip = new ZipArchive(package, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry("content.xml").Open());
            writer.Write(content);
        }

        var read = DocumentReader.Read(new MemoryStream(package.ToArray()), DocumentFormat.Odt);
        var blocks = read.Document.Sections[0].Blocks;
        Require(blocks.OfType<DrawingShape>().Single() is { Kind: ShapeKind.TextBox, Content: [Paragraph { Inlines: [TextRun { Text: "in shape" }] }] }, "The text of a rectangle.");
        var note = blocks.OfType<Paragraph>().SelectMany(paragraph => paragraph.Inlines).OfType<Footnote>().Single();
        Require(note.Blocks is [Paragraph { Inlines: [TextRun { Text: "in list" }] }], "The text of a list in a note.");
        Require(read.Warnings.Any(warning => warning.Message.Contains("list or table in a note", StringComparison.Ordinal)), "The list in the note is reported.");
    }

    private static void ReadsShapeGroups()
    {
        // The group is drawn at half its own coordinates; the nested group moves and doubles its member again.
        const string Wsp = "<wps:wsp><wps:spPr><a:xfrm><a:off x='{0}' y='{1}'/><a:ext cx='1270000' cy='635000'/></a:xfrm><a:prstGeom prst='rect'/></wps:spPr><wps:txbx><w:txbxContent><w:p><w:r><w:t>{2}</w:t></w:r></w:p></w:txbxContent></wps:txbx></wps:wsp>";
        static string Shape(int x, int y, string text) => Wsp.Replace("{0}", x.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("{1}", y.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("{2}", text, StringComparison.Ordinal);
        var group = "<a:graphic><a:graphicData uri='http://schemas.microsoft.com/office/word/2010/wordprocessingGroup'><wpg:wgp><wpg:cNvGrpSpPr/>"
            + "<wpg:grpSpPr><a:xfrm><a:off x='0' y='0'/><a:ext cx='2540000' cy='2540000'/><a:chOff x='1270000' y='0'/><a:chExt cx='5080000' cy='5080000'/></a:xfrm></wpg:grpSpPr>"
            + Shape(2540000, 1270000, "one")
            + "<wpg:grpSp><wpg:grpSpPr><a:xfrm><a:off x='1270000' y='2540000'/><a:ext cx='2540000' cy='1270000'/><a:chOff x='0' y='0'/><a:chExt cx='1270000' cy='635000'/></a:xfrm></wpg:grpSpPr>"
            + Shape(0, 0, "two") + "</wpg:grpSp></wpg:wgp></a:graphicData></a:graphic>";
        const string Extent = "<wp:extent cx='2540000' cy='2540000'/>";
        static string Drawing(string inner) => "<w:p><w:r><w:drawing xmlns:a='http://schemas.openxmlformats.org/drawingml/2006/main' xmlns:wp='http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing'"
            + " xmlns:wps='http://schemas.microsoft.com/office/word/2010/wordprocessingShape' xmlns:wpg='http://schemas.microsoft.com/office/word/2010/wordprocessingGroup'>" + inner + "</w:drawing></w:r></w:p>";
        static bool At(DrawingShape shape, double x, double y, double width, double height, string text)
            => Near(shape.OffsetX, x) && Near(shape.OffsetY, y) && Near(shape.Width, width) && Near(shape.Height, height)
                && shape.Content is [Paragraph { Inlines: [TextRun run] }] && run.Text == text;
        static bool Near(Length? length, double points) => Math.Abs((length?.Points ?? 0) - points) < 0.01;

        var inline = Docx(Drawing("<wp:inline>" + Extent + group + "</wp:inline>"));
        Require(inline.Sections[0].Blocks is [PositionedArea { Items: [var one, var two], Width.Points: > 199.9 and < 200.1 }]
            && At(one, 50, 50, 50, 25, "one") && At(two, 0, 100, 100, 50, "two"), "A group in the line is a positioned area.");
        foreach (var format in new[] { DocumentFormat.Docx, DocumentFormat.Odt })
        {
            Valid(Write(Lists(inline.Sections[0].Blocks[0]), format), "A shape group as " + format);
        }

        var floating = Docx(Drawing("<wp:anchor behindDoc='0'><wp:positionH relativeFrom='page'><wp:posOffset>127000</wp:posOffset></wp:positionH><wp:positionV relativeFrom='margin'><wp:align>bottom</wp:align></wp:positionV>"
            + Extent + "<wp:wrapNone/>" + group + "</wp:anchor>"));
        static bool Floats(PortableDocument document) => document.Sections[0].Blocks[0] is PositionedArea
            {
                Wrap: ImageWrap.InFront, HorizontalRelativeTo: HorizontalAnchor.Page, VerticalRelativeTo: VerticalAnchor.Margin,
                VerticalAlignment: VerticalFloatAlignment.Bottom, Items: [{ Wrap: ImageWrap.None } first, var second],
            } area && Near(area.OffsetX, 10) && At(first, 50, 50, 50, 25, "one") && At(second, 0, 100, 100, 50, "two");
        Require(Floats(floating), "A floating group is a floating area.");
        var written = Lists(floating.Sections[0].Blocks[0], new Paragraph(new TextRun("x")));
        var docx = Write(written, DocumentFormat.Docx);
        Valid(docx, "A floating area as DOCX");
        Require(Floats(DocumentReader.Read(new MemoryStream(docx), DocumentFormat.Docx).Document), "A floating area comes back from DOCX.");
        var odt = Write(written, DocumentFormat.Odt);
        Valid(odt, "A floating area as ODT");
        var content = Entry(odt, "content.xml");
        Require(content.Contains("style:vertical-pos=\"bottom\"", StringComparison.Ordinal) && content.Contains("text:anchor-type=\"paragraph\"", StringComparison.Ordinal), "A floating area in ODT.");

        // Lines that are not broken in Word need a wider box; centred text grows to both sides, up to the group's edge.
        static string Unwrapped(string text, string alignment) => Shape(2540000, 1270000, text).Replace("</wps:wsp>", "<wps:bodyPr wrap='none'/></wps:wsp>", StringComparison.Ordinal)
            .Replace("<w:p>", $"<w:p><w:pPr><w:jc w:val='{alignment}'/></w:pPr>", StringComparison.Ordinal);
        foreach (var (alignment, center) in new[] { ("left", false), ("center", true) })
        {
            var box = ((PositionedArea)Docx(Drawing("<wp:inline>" + Extent + group.Replace(Shape(2540000, 1270000, "one"), Unwrapped("10,000,000", alignment), StringComparison.Ordinal) + "</wp:inline>")).Sections[0].Blocks[0]).Items[0];
            Require(box.Width.Points >= 75 && (center ? Near(Length.FromPoints(box.OffsetX!.Value.Points + (box.Width.Points / 2)), 75) : Near(box.OffsetX, 50)), "An unbroken line fits, " + alignment);
        }

        // Word 2007 and older.
        const string VmlGroup = "<w:p><w:r><w:pict xmlns:v='urn:schemas-microsoft-com:vml'><v:group style='position:absolute;margin-left:10pt;margin-top:20pt;width:200pt;height:100pt' coordorigin='100,0' coordsize='400,200'>"
            + "<v:rect style='position:absolute;left:200;top:100;width:100;height:50'><v:textbox><w:txbxContent><w:p><w:r><w:t>old</w:t></w:r></w:p></w:txbxContent></v:textbox></v:rect></v:group></w:pict></w:r></w:p>";
        Require(Docx(VmlGroup).Sections[0].Blocks is [PositionedArea { Wrap: ImageWrap.InFront, Items: [var old] } vml]
            && Near(vml.OffsetX, 10) && Near(vml.OffsetY, 20) && At(old, 50, 50, 50, 25, "old"), "A VML group.");
    }

    private static void ReadsLandscapePages()
    {
        // The page lies in the file as it is printed; the model keeps it upright with an orientation.
        var landscape = Docx("<w:p/><w:sectPr><w:pgSz w:w='16838' w:h='11906' w:orient='landscape'/></w:sectPr>");
        foreach (var format in new[] { DocumentFormat.Docx, DocumentFormat.Odt, DocumentFormat.Rtf })
        {
            var section = DocumentReader.Read(
                new MemoryStream(Write(new PortableDocument(new DocumentMetadata(), landscape.Sections[0]), format)), format).Document.Sections[0];
            Require(section.Orientation == PageOrientation.Landscape && Math.Abs(section.PageSize.Height.Points - 841.9) < 0.1 && Math.Abs(section.PageSize.Width.Points - 595.3) < 0.1, "Landscape through " + format);
        }

        Require(System.Text.Encoding.Latin1.GetString(Write(landscape, DocumentFormat.Pdf)).Contains("/MediaBox [0 0 841.9 595.3", StringComparison.Ordinal), "A landscape PDF page.");
    }

    private static void KeepsOdtPartsWithoutMediaType()
    {
        using var buffer = new MemoryStream(Write(Lists(Item("a", 1)), DocumentFormat.Odt));
        using var changed = new MemoryStream();
        buffer.CopyTo(changed);
        using (var zip = new ZipArchive(changed, ZipArchiveMode.Update, leaveOpen: true))
        {
            using (var part = zip.CreateEntry("extra.bin").Open())
            {
                part.WriteByte(1);
            }

            var manifest = Entry(buffer.ToArray(), "META-INF/manifest.xml")
                .Replace("</manifest:manifest>", "<manifest:file-entry manifest:full-path=\"extra.bin\" manifest:media-type=\"\"/></manifest:manifest>", StringComparison.Ordinal);
            zip.GetEntry("META-INF/manifest.xml")!.Delete();
            using var writer = new StreamWriter(zip.CreateEntry("META-INF/manifest.xml").Open());
            writer.Write(manifest);
        }

        var read = DocumentReader.Read(new MemoryStream(changed.ToArray()), DocumentFormat.Odt).Document;
        Require(Entry(Write(read, DocumentFormat.Odt), "extra.bin").Length == 1, "A part without a media type is kept.");
    }

    private static string Body(string body) => $"<w:document xmlns:w='{W}'><w:body>{body}</w:body></w:document>";

    private static PortableDocument Docx(string body) => DocumentReader.Read(new MemoryStream(Package(("word/document.xml", Body(body)))), DocumentFormat.Docx).Document;

    private static byte[] Package(params (string Name, string Xml)[] parts)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, xml) in parts)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(xml);
            }
        }

        return buffer.ToArray();
    }

    private static string Entry(byte[] package, string name)
    {
        using var archive = new ZipArchive(new MemoryStream(package));
        using var reader = new StreamReader(archive.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    private static byte[] Write(PortableDocument document, DocumentFormat format)
    {
        using var output = new MemoryStream();
        DocumentWriter.WriteAsync(document, output, format).GetAwaiter().GetResult();
        return output.ToArray();
    }

    private static string Text(PortableDocument document) => Encoding.UTF8.GetString(Write(document, DocumentFormat.Text));

    private static void Valid(byte[] package, string what)
    {
        var errors = new DocumentValidator().Validate(new MemoryStream(package)).Errors.ToList();
        Require(errors.Count == 0, what + ": " + string.Join("; ", errors.Take(3)));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
