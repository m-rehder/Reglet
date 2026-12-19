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
            ReadsOdtWithDamagedMeta();
            ReadsBodyOutlineLevelAsBodyText();
            WritesOdtContentsEntries();
            KeepsShownDocumentDates();
            ReadsLibreOfficeTemplates();
            ReadsWordBandsAsWordShowsThem();
            KeepsFurtherParagraphsOfListItemsInDocx();
            KeepsPlaceholdersOfFormFields();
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
            ReadsOdtShapeGroups();
            ReadsOdtOutlines();
            ReadsGrowingOdtFrames();
            ReadsEmptyOdtParagraphs();
            ReadsLandscapePages();
            KeepsFormattingWithTabStops();
            Console.WriteLine("Corpus findings: all checks passed.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("Corpus findings: " + exception);
            return 1;
        }
    }

    /// <summary>A paragraph with tab stops and formatting of its own over a named style kept only the named style in ODT.</summary>
    private static void KeepsFormattingWithTabStops()
    {
        static ParagraphStyle Tabs() => new() { TabStops = [new TabStop(Length.FromPoints(100), TabStopAlignment.Right)] };
        Require(Tabs() == Tabs() && Tabs().GetHashCode() == Tabs().GetHashCode() && Tabs() != new ParagraphStyle { TabStops = [] }, "Equal tab stops, equal styles.");

        var document = new PortableDocument(new DocumentMetadata(), new Section(
            new Paragraph(new TextRun("centred")) { Style = Tabs() with { StyleName = "Mine", Alignment = TextAlignment.Center } }))
        {
            Styles = [Tabs() with { StyleName = "Mine" }],
        };
        var docx = DocumentReader.Read(new MemoryStream(Write(document, DocumentFormat.Docx)), DocumentFormat.Docx).Document;
        var odt = DocumentReader.Read(new MemoryStream(Write(docx, DocumentFormat.Odt)), DocumentFormat.Odt).Document;
        Require(((Paragraph)odt.Sections[0].Blocks[0]).Style.Alignment == TextAlignment.Center, "The alignment is kept.");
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

        // PDF/A allows no DeviceCMYK with its sRGB output intent: the picture becomes RGB as the page is drawn.
        var cmyk = File.ReadAllBytes(Path.Combine(GoldenPaths.RepositoryRoot, "tests", "Reglet.CompatibilityTests", "fixtures", "jpeg", "cmyk.jpg"));
        (byte[] Pdf, WriteResult Result) Written(byte[] jpeg, PdfWriteOptions options)
        {
            using var output = new MemoryStream();
            var result = new PdfDocumentWriter().WriteAsync(new PortableDocument(new DocumentMetadata(), new Section(new ImageBlock(jpeg, ImageMediaType.Jpeg))), output, options).GetAwaiter().GetResult();
            return (output.ToArray(), result);
        }

        string Png(byte[] pdf) => Convert.ToBase64String(PdfRasterizer.RenderPage(new MemoryStream(pdf), 1, new PdfRasterOptions { Resolution = 72 }).Png);
        var pdfA = Written(cmyk, new PdfWriteOptions { PdfA = PdfAConformance.PdfA2b });
        var text = Encoding.Latin1.GetString(pdfA.Pdf);
        Require(!text.Contains("/DeviceCMYK", StringComparison.Ordinal) && text.Contains("/Width 61 /Height 45 /ColorSpace /DeviceRGB", StringComparison.Ordinal)
            && pdfA.Result.Warnings.Count == 0 && Png(pdfA.Pdf) == Png(Written(cmyk, new PdfWriteOptions()).Pdf), "A CMYK JPEG in PDF/A is drawn as without PDF/A.");

        // A JPEG of two components, or a CMYK one in PDF/A that cannot be decoded, leaves its place empty and is reported.
        byte[] two = [0xFF, 0xD8, 0xFF, 0xC0, 0, 14, 8, 0, 4, 0, 4, 2, 1, 0x11, 0, 2, 0x11, 0, 0xFF, 0xD9];
        foreach (var (jpeg, options) in new[] { (two, new PdfWriteOptions()), (Jpeg(false), new PdfWriteOptions { PdfA = PdfAConformance.PdfA2b }) })
        {
            var left = Written(jpeg, options);
            Require(left.Result.Warnings.Any(warning => warning.Message.StartsWith("PDF: a JPEG image is left out", StringComparison.Ordinal))
                && Encoding.Latin1.GetString(left.Pdf).Contains("/Subtype /Form /BBox [0 0 1 1]", StringComparison.Ordinal), "A JPEG that cannot be written is left out.");
            try
            {
                Written(jpeg, new PdfWriteOptions { PdfA = options.PdfA, UnsupportedContent = UnsupportedContentBehavior.Fail });
                throw new InvalidOperationException("Fail refuses a JPEG that cannot be written.");
            }
            catch (UnsupportedFeatureException)
            {
            }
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
        var read = Odt("<text:p>x" + Shape + Note + "</text:p>");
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

    private static void ReadsOdtShapeGroups()
    {
        static bool Near(double? value, double points) => Math.Abs((value ?? 0) - points) < 0.1;
        static bool At(DrawingShape shape, double x, double y) => Near(shape.OffsetX?.Points, x) && Near(shape.OffsetY?.Points, y);
        const string Members = "<draw:custom-shape draw:style-name=\"s\" svg:x=\"30pt\" svg:y=\"50pt\" svg:width=\"90pt\" svg:height=\"40pt\"><text:p>one</text:p>"
            + "<draw:enhanced-geometry draw:type=\"rectangle\" draw:enhanced-path=\"M 0 0\"/></draw:custom-shape>"
            + "<draw:g><draw:line svg:x1=\"10pt\" svg:y1=\"90pt\" svg:x2=\"40pt\" svg:y2=\"20pt\"/>"
            + "<draw:rect svg:width=\"20pt\" svg:height=\"10pt\" draw:transform=\"rotate (-1.5707963) translate (110pt 60pt)\"/></draw:g>";
        static string Group(string anchor) => "<text:p>x</text:p><text:p><draw:g draw:style-name=\"g\" text:anchor-type=\"" + anchor + "\"><svg:title>alt</svg:title>" + Members + "</draw:g></text:p>";

        // The area is the box around the members (10 to 120 pt, 20 to 90 pt); the nested group is flattened.
        static bool Holds(PositionedArea area) => Near(area.Width.Points, 110) && Near(area.Height.Points, 70) && area.AltText == "alt"
            && area.Items is [{ Kind: ShapeKind.TextBox, Content: [Paragraph { Inlines: [TextRun { Text: "one" }] }] } one, { Kind: ShapeKind.Freeform } line, { Kind: ShapeKind.Rectangle } turned]
            && At(one, 20, 30) && one.Fill?.ToString() == "#FF0000" && At(line, 0, 0) && At(turned, 85, 45) && Near(turned.Rotation, 90);
        Require(Odt(Group("as-char")).Document.Sections[0].Blocks is [Paragraph, PositionedArea { Wrap: ImageWrap.None } inline] && Holds(inline), "A group in the line of ODT.");
        var read = Odt(Group("paragraph"));
        Require(read.Document.Sections[0].Blocks is [Paragraph, PositionedArea { Wrap: ImageWrap.InFront, HorizontalRelativeTo: HorizontalAnchor.Page } floating]
            && Holds(floating) && Near(floating.OffsetX?.Points, 10) && Near(floating.OffsetY?.Points, 20) && read.Warnings.Count == 0, "A floating group of ODT.");

        // The same group through every format that has groups, and a control and a picture in an area.
        var area = read.Document.Sections[0].Blocks[1];
        var picture = new Paragraph([new InlineImage(new ImageBlock(TestImages.RgbPng(4, 4, 255, 0, 0), ImageMediaType.Png))]);
        var mixed = new PositionedArea(Length.FromPoints(100), Length.FromPoints(50),
        [
            new DrawingShape(ShapeKind.TextBox, Length.FromPoints(40), Length.FromPoints(20), [new FormField(FormFieldKind.Text, "name")]),
            new DrawingShape(ShapeKind.TextBox, Length.FromPoints(40), Length.FromPoints(20), [picture]) { OffsetX = Length.FromPoints(60), OffsetY = Length.FromPoints(30) },
        ]);
        foreach (var format in new[] { DocumentFormat.Docx, DocumentFormat.Odt })
        {
            var package = Write(Lists(new Paragraph(new TextRun("x")), area, mixed), format);
            Valid(package, "An ODT group as " + format);
            var again = DocumentReader.Read(new MemoryStream(package), format).Document.Sections[0].Blocks.OfType<PositionedArea>().ToList();
            Require(again.Count == 2 && Holds(again[0]) && again[1].Items.Count == 2, "An ODT group through " + format);
        }
    }

    private static void ReadsOdtOutlines()
    {
        static DrawingShape Shape(string element) => Odt("<text:p>" + element + "</text:p>").Document.Sections[0].Blocks.OfType<DrawingShape>().Single();
        static DrawingShape Custom(string path, string more = "", string equations = "")
            => Shape("<draw:custom-shape draw:style-name=\"s\" svg:width=\"100pt\" svg:height=\"50pt\"><draw:enhanced-geometry svg:viewBox=\"0 0 200 100\" " + more + " draw:enhanced-path=\"" + path + "\">" + equations + "</draw:enhanced-geometry></draw:custom-shape>");
        static string Steps(DrawingShape shape) => string.Join(' ', shape.Path!.Select(step => step.Command switch
        {
            ShapePathCommand.Close => "Z",
            ShapePathCommand.CubicTo => FormattableString.Invariant($"C{step.X1.Points:0},{step.Y1.Points:0},{step.X2.Points:0},{step.Y2.Points:0},{step.X.Points:0},{step.Y.Points:0}"),
            _ => FormattableString.Invariant($"{step.Command.ToString()[0]}{step.X.Points:0},{step.Y.Points:0}"),
        }));
        static void Same(string actual, string expected) => Require(actual == expected, "An outline of ODT: " + actual);

        const string Equations = "<draw:equation draw:name=\"a\" draw:formula=\"$0 *2+-(right-190)\"/><draw:equation draw:name=\"b\" draw:formula=\"if(?a -50,min(?a ,80),0)/2\"/>";
        Same(Steps(Custom("M ?a 0 L right ?b left bottom Z N", "draw:modifiers=\"40\"", Equations)), "M35,0 L100,18 L0,50 Z");
        Same(Steps(Custom("M 0 0 L 40 20 N", "draw:mirror-horizontal=\"true\"")), "M100,0 L80,10");
        Same(Steps(Custom("M 0 100 X 100 0 N")), "M0,50 C28,50,50,28,50,0");
        Same(Steps(Custom("U 100 50 100 50 0 90 N")), "M100,25 C100,39,78,50,50,50");
        Same(Steps(Custom("V 0 0 200 100 200 50 100 100 N")), "M100,25 C100,39,78,50,50,50");
        Require(Custom("M 0 0 L 40 20 N").Fill is not null && Custom("M 0 0 L 40 20 F N").Fill is null, "An outline that is not filled.");
        Same(Steps(Shape("<draw:path svg:width=\"10pt\" svg:height=\"10pt\" svg:viewBox=\"0 0 10 10\" svg:d=\"m1 1l2 0h1v2c0 1 1 2 2 2s1-1 1-2z\"/>")), "M1,1 L3,1 L4,1 L4,3 C4,4,5,5,6,5 C7,5,7,4,7,3 Z");
        Same(Steps(Shape("<draw:polygon svg:width=\"10pt\" svg:height=\"10pt\" svg:viewBox=\"0 0 100 100\" draw:points=\"0,0 100,0 50,100\"/>")), "M0,0 L10,0 L5,10 Z");

        // The way of a connector counts in hundredths of a millimetre from its start (1 pt = 35.28).
        var connector = Odt("<text:p><draw:connector text:anchor-type=\"paragraph\" svg:x1=\"100pt\" svg:y1=\"50pt\" svg:x2=\"60pt\" svg:y2=\"90pt\" svg:d=\"M3528 1764v706h-1411v705\"/></text:p>").Document.Sections[0].Blocks.OfType<DrawingShape>().Single();
        Same(Steps(connector), "M40,0 L40,20 L0,20 L0,40");
        Require(Math.Abs(connector.OffsetX!.Value.Points - 60) < 0.1 && Math.Abs(connector.OffsetY!.Value.Points - 50) < 0.1, "The place of a connector.");

        // An equation that refers to itself and a path with an unknown command are reported, not followed.
        foreach (var (path, formula) in new[] { ("M ?a 0 L 1 1 N", "?a +1"), ("M 0 0 G 1 1 1 1 N", "1"), ("M ?a 0 L 1 1 N", new string('(', 100_000)) })
        {
            var read = Odt("<text:p>x<draw:custom-shape svg:width=\"100pt\" svg:height=\"50pt\"><draw:enhanced-geometry svg:viewBox=\"0 0 200 100\" draw:enhanced-path=\"" + path + "\"><draw:equation draw:name=\"a\" draw:formula=\"" + formula + "\"/></draw:enhanced-geometry></draw:custom-shape></text:p>");
            Require(read.Document.Sections[0].Blocks is [Paragraph] && read.Warnings.Any(warning => warning.Message.Contains("outline of a shape", StringComparison.Ordinal)), "An outline that cannot be read is reported.");
        }
    }

    private static void ReadsGrowingOdtFrames()
    {
        // A frame of LibreOffice states its least height; a table in it stays a table.
        var words = string.Join(' ', Enumerable.Repeat("word", 40));
        var read = Odt("<text:p>x<draw:frame svg:width=\"100pt\"><draw:text-box fo:min-height=\"20pt\"><text:p>" + words + "</text:p>"
            + "<table:table><table:table-column/><table:table-row><table:table-cell><text:p>cell</text:p></table:table-cell></table:table-row></table:table>"
            + "</draw:text-box></draw:frame></text:p><text:p>y<draw:frame><draw:text-box fo:min-height=\"90pt\" fo:min-width=\"1pt\"><text:p>short</text:p></draw:text-box></draw:frame></text:p>");
        // The least height stays the height; the box grows with its text (it was an estimate of the grown height).
        Require(read.Document.Sections[0].Blocks is [Paragraph, DrawingShape { Kind: ShapeKind.TextBox, GrowsWithText: true, Width.Points: > 99.9 and < 100.1, Height.Points: > 19.9 and < 20.1, Content: [Paragraph, TableBlock { Rows: [{ Cells: [{ Blocks: [Paragraph { Inlines: [TextRun { Text: "cell" }] }] }] }] }] },
            Paragraph, DrawingShape { GrowsWithText: true, Width.Points: > 25 and < 60, Height.Points: > 89.9 and < 90.1 }], "A frame that grows with its text.");
        var zero = Odt("<text:p>x<draw:frame svg:width=\"100pt\"><draw:text-box fo:min-height=\"0cm\"><text:p>grows from nothing</text:p></draw:text-box></draw:frame></text:p>");
        Require(zero.Document.Sections[0].Blocks.OfType<DrawingShape>().SingleOrDefault() is { GrowsWithText: true, Height.Points: > 0 },
            "A frame with a least height of zero is read: " + string.Join("; ", zero.Warnings.Select(warning => warning.Message)));
        Require(!read.Warnings.Any(warning => warning.Message.Contains("inside a text box", StringComparison.Ordinal)), "A table in a frame is no longer reported.");

        // A frame in a list item in a frame (LibreOffice's letter template tdf131621): the inner frame gives its paragraphs,
        // so every format keeps the address; RTF dropped it, as a text box holds no box.
        var nested = Odt("<text:p>x<draw:frame svg:width=\"100pt\" svg:height=\"80pt\"><draw:text-box><text:list><text:list-item>"
            + "<text:p><draw:frame svg:width=\"60pt\" svg:height=\"20pt\"><draw:text-box><text:p>Detmolder Str.</text:p></draw:text-box></draw:frame></text:p>"
            + "</text:list-item></text:list></draw:text-box></draw:frame></text:p>").Document;
        Require(nested.Sections[0].Blocks.OfType<DrawingShape>().Single().Content is [ListBlock { Items: [{ Blocks: [Paragraph { Inlines: [TextRun { Text: "Detmolder Str." }] }] }] }],
            "A frame in a list item of a frame gives its paragraphs.");
        foreach (var format in new[] { DocumentFormat.Docx, DocumentFormat.Odt, DocumentFormat.Rtf })
        {
            var back = DocumentReader.Read(new MemoryStream(Write(nested, format)), format).Document;
            Require(System.Text.Encoding.UTF8.GetString(Write(back, DocumentFormat.Text)).Contains("Detmolder Str.", StringComparison.Ordinal), format + " keeps the text of a list in a box.");
        }

        var refused = false;
        try
        {
            _ = new DrawingShape(ShapeKind.TextBox, Length.FromPoints(10), Length.FromPoints(10),
                [new ListBlock("N", [new ListItem(new DrawingShape(ShapeKind.TextBox, Length.FromPoints(5), Length.FromPoints(5), [new Paragraph(new TextRun("in"))]))])]);
        }
        catch (ArgumentException)
        {
            refused = true;
        }

        Require(refused, "A text box holds no box, not even in a list item.");

        // The border and the background of a frame; the colours of a shape among the defaults.
        var frame = Odt("<text:p><draw:frame draw:style-name=\"f\" svg:width=\"50pt\" svg:height=\"50pt\"><draw:text-box><text:p>x</text:p></draw:text-box></draw:frame></text:p>").Document.Sections[0].Blocks.OfType<DrawingShape>().Single();
        Require(frame.Fill?.ToString() == "#00FF00" && frame.Outline?.ToString() == "#0000FF" && frame.OutlineWidth.Points == 2 && frame.Dash == ShapeDash.Dash, "The border of a frame.");
        var plain = Odt("<text:p><draw:rect svg:width=\"50pt\" svg:height=\"50pt\"/></text:p>", "<style:default-style style:family=\"graphic\"><style:graphic-properties draw:fill-color=\"#123456\" svg:stroke-color=\"#654321\"/></style:default-style>").Document.Sections[0].Blocks.OfType<DrawingShape>().Single();
        Require(plain.Fill?.ToString() == "#123456" && plain.Outline?.ToString() == "#654321", "The default colours of a shape.");

        // Shapes in a table cell and turned shapes in a group are drawn in the PDF.
        var pdf = (DrawingShape shape, bool inCell) => Write(Lists(inCell ? new TableBlock([new TableRow([new TableCell([shape])])]) : new PositionedArea(Length.FromPoints(90), Length.FromPoints(90), [shape])), DocumentFormat.Pdf).Length;
        static DrawingShape Box(double rotation) => new(ShapeKind.TextBox, Length.FromPoints(50), Length.FromPoints(20), [new Paragraph(new TextRun("turned"))]) { Rotation = rotation, Outline = Color.Black };
        Require(pdf(Box(0), true) > pdf(new DrawingShape(ShapeKind.Rectangle, Length.FromPoints(50), Length.FromPoints(20)), true) && pdf(Box(30), false) > pdf(Box(0), false), "Shapes in cells and turned shapes in groups.");

        // The picture of a frame with a caption stands above its text, also after a write.
        var caption = new DrawingShape(ShapeKind.TextBox, Length.FromPoints(90), Length.FromPoints(60),
            [new Paragraph([new InlineImage(new ImageBlock(TestImages.RgbPng(4, 4, 255, 0, 0), ImageMediaType.Png)), new TextRun("Figure")])]);
        Require(DocumentReader.Read(new MemoryStream(Write(Lists(caption), DocumentFormat.Odt)), DocumentFormat.Odt).Document.Sections[0].Blocks.OfType<DrawingShape>().Single().Content
            is [Paragraph { Inlines: [InlineImage] }, Paragraph { Inlines: [TextRun { Text: "Figure" }] }], "A picture with a caption.");
    }

    private static void ReadsEmptyOdtParagraphs()
    {
        // An empty paragraph is a line, as from DOCX; one that only holds a drawing that is not mapped and the bare one of an empty cell are not.
        static string Cell(string content) => "<table:table-cell>" + content + "</table:table-cell>";
        var blocks = Odt("<text:p>a</text:p><text:p/><text:p text:style-name=\"Standard\"><text:soft-page-break/></text:p><text:p><draw:caption/></text:p><table:table><table:table-column table:number-columns-repeated=\"3\"/><table:table-row>"
            + Cell("<text:p/>") + Cell("<text:p text:style-name=\"Standard\"/>") + Cell("<text:p>b</text:p><text:p/>") + "</table:table-row></table:table>").Document.Sections[0].Blocks;
        Require(blocks is [Paragraph, Paragraph { Inlines.Count: 0 }, Paragraph { Inlines.Count: 0 }, TableBlock table]
            && table.Rows[0].Cells.Select(cell => cell.Blocks.Count).SequenceEqual([0, 1, 2]), "Empty paragraphs of ODT.");
        foreach (var format in new[] { DocumentFormat.Docx, DocumentFormat.Odt })
        {
            var again = DocumentReader.Read(new MemoryStream(Write(Lists([.. blocks]), format)), format).Document.Sections[0].Blocks;
            Require(again.Count == 4 && again.Take(3).All(block => block is Paragraph), "Empty paragraphs through " + format);
            // An empty numbered paragraph has its number, as in Word.
            var list = Lists(new ListBlock("N", [new ListItem(new Paragraph(new TextRun("x"))), new ListItem(new Paragraph(Array.Empty<Inline>()))]));
            Require(Text(DocumentReader.Read(new MemoryStream(Write(list, format)), format).Document) == Text(list), "An empty item through " + format);
        }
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

    private static void KeepsPlaceholdersOfFormFields()
    {
        // Word's placeholder ("[555.555.5555]" in Microsoft's fax template) is what an empty field shows; it was dropped
        // when reading, so every other format showed an empty field.
        var field = new FormField(FormFieldKind.Text, "Phone") { Placeholder = "[555.555.5555]" };
        var document = new PortableDocument(new DocumentMetadata(), new Section(field));
        foreach (var format in new[] { DocumentFormat.Docx, DocumentFormat.Html })
        {
            var back = DocumentReader.Read(new MemoryStream(Write(document, format)), format).Document;
            var read = back.Sections.SelectMany(section => section.Blocks).OfType<FormField>().Single();
            Require(read is { Placeholder: "[555.555.5555]", Value: null }, $"{format} keeps the placeholder of a form field, not as a value: {read.Placeholder} / {read.Value}");
        }

        // Reglet's own stand-in for an empty field (its name) is no placeholder.
        var plain = new PortableDocument(new DocumentMetadata(), new Section(new FormField(FormFieldKind.Text, "Phone")));
        Require(DocumentReader.Read(new MemoryStream(Write(plain, DocumentFormat.Docx)), DocumentFormat.Docx).Document.Sections[0].Blocks.OfType<FormField>().Single().Placeholder is null,
            "DOCX: the name written for an empty field is not read as its placeholder.");

        // The PDF draws it grey in the empty field; ODT has no place for it and says so.
        string Png(PortableDocument source) => Convert.ToBase64String(PdfRasterizer.RenderPage(new MemoryStream(Write(source, DocumentFormat.Pdf)), 1, new PdfRasterOptions { Resolution = 72 }).Png);
        Require(Png(document) != Png(plain), "PDF: the empty field shows its placeholder.");
        using var odt = new MemoryStream();
        var result = new OdtDocumentWriter().WriteAsync(document, odt).GetAwaiter().GetResult();
        Require(result.Warnings.Any(warning => warning.Message.Contains("placeholder", StringComparison.Ordinal)), "ODT reports that the placeholder is not written.");
    }

    private static void KeepsFurtherParagraphsOfListItemsInDocx()
    {
        // A further paragraph of a list item has no number and the item's text indent (Word's own way, and Reglet's); it
        // was read as a paragraph after the list, so the item lost it and the list was split.
        var document = Lists(new ListBlock("N", [new ListItem([new Paragraph(new TextRun("One")), new Paragraph(new TextRun("More"))]), new ListItem(new Paragraph(new TextRun("Two")))]), new Paragraph(new TextRun("After")));
        var read = DocumentReader.Read(new MemoryStream(Write(document, DocumentFormat.Docx)), DocumentFormat.Docx).Document;
        Require(read.Sections[0].Blocks is [ListBlock { Items: [{ Blocks: [Paragraph, Paragraph { Inlines: [TextRun { Text: "More" }], Style.LeftIndent: null }] }, { Blocks: [Paragraph] }] }, Paragraph],
            "DOCX: a further paragraph of a list item stays in the item.");

        // A paragraph after the list with an indent of its own stays outside.
        var indented = Lists(new ListBlock("N", [new ListItem(new Paragraph(new TextRun("One")))]), new Paragraph(new TextRun("Quote")) { Style = new ParagraphStyle { LeftIndent = Length.FromPoints(72) } });
        Require(DocumentReader.Read(new MemoryStream(Write(indented, DocumentFormat.Docx)), DocumentFormat.Docx).Document.Sections[0].Blocks is [ListBlock, Paragraph],
            "DOCX: an indented paragraph after a list is not taken into it.");
    }

    private static void ReadsWordBandsAsWordShowsThem()
    {
        // A Word template (fixtures/word-documents, OGL): every section names an even header, but the settings do not turn
        // on even pages, so Word shows the default header on all pages; the middle section names no header and shows the
        // one before it. LibreOffice showed an empty header on every second page of what Reglet wrote, and none in it.
        var path = Path.Combine(GoldenPaths.RepositoryRoot, "tests", "Reglet.CompatibilityTests", "fixtures", "word-documents", "impact-assessment-template-2023-reforms.docx");
        var sections = DocumentReader.Read(path).Document.Sections;
        string Text(HeaderFooter? band) => string.Concat(band?.Blocks.OfType<Paragraph>().SelectMany(paragraph => paragraph.Inlines).OfType<TextRun>().Select(run => run.Text) ?? []);
        Require(sections.Count == 3 && sections.All(section => section.EvenHeader is null && section.EvenFooter is null),
            "Without w:evenAndOddHeaders no section has even-page bands.");
        Require(Text(sections[1].Header).Contains("final stage impact assessment", StringComparison.Ordinal),
            "A section without band references shows the bands of the section before it: " + Text(sections[1].Header));
    }

    private static void ReadsLibreOfficeTemplates()
    {
        // Phase 13c, LibreOffice's own templates: a template of styles only has no content.xml (it was refused) ...
        using var package = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(package, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            void Entry(string name, string text)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }

            Entry("mimetype", "application/vnd.oasis.opendocument.text-template");
            Entry("styles.xml", "<office:document-styles xmlns:office='urn:oasis:names:tc:opendocument:xmlns:office:1.0' office:version='1.3'/>");
        }

        var empty = DocumentReader.Read(new MemoryStream(package.ToArray()), DocumentFormat.Odt);
        Require(empty.Document.Sections.Count == 1 && empty.Warnings.Any(warning => warning.Message.Contains("no content.xml", StringComparison.Ordinal)),
            "A template of styles only is read as an empty document, with a warning.");

        // ... and a placeholder LibreOffice writes into DOCX (a temporary control showing its placeholder) became an
        // empty form field before the paragraph; it is its text in the line, as text:placeholder is in ODT.
        var paragraph = (Paragraph)Docx("<w:p><w:r><w:t xml:space='preserve'>To </w:t></w:r><w:sdt><w:sdtPr><w:temporary/><w:showingPlcHdr/><w:text/></w:sdtPr>"
            + "<w:sdtContent><w:r><w:t>Recipient's name</w:t></w:r></w:sdtContent></w:sdt></w:p>").Sections[0].Blocks.Single();
        Require(string.Concat(paragraph.Inlines.OfType<TextRun>().Select(run => run.Text)) == "To Recipient's name",
            "A LibreOffice placeholder is read as text in its line.");

        // The plain text shows the value of a document variable, as the PDF does.
        var document = new PortableDocument(new DocumentMetadata { Variables = new Dictionary<string, string> { ["Kind"] = "Important!" } },
            new Section(new Paragraph(new DocVariableField("Kind"))));
        Require(System.Text.Encoding.UTF8.GetString(Write(document, DocumentFormat.Text)).Contains("Important!", StringComparison.Ordinal),
            "The plain text shows the value of a document variable.");
        var contents = new PortableDocument(new DocumentMetadata(), new Section(new Paragraph(new Inline[] { new TextRun("Chapter\t"), new PageRefField("_Toc1") { Result = "7" } })));
        Require(System.Text.Encoding.UTF8.GetString(Write(contents, DocumentFormat.Text)).Contains("Chapter\t7", StringComparison.Ordinal),
            "The plain text shows the page number a page reference shows (Word's contents).");

        // Older templates declare svg: and fo: with the W3C namespaces; their frames had no place and were dropped.
        var frame = "<draw:frame text:anchor-type='page' svg:x='2cm' svg:y='5cm' svg:width='10cm'><draw:text-box fo:min-height='1cm'><text:p>Important!</text:p></draw:text-box></draw:frame>";
        var w3c = Odt(frame);
        var aliased = DocumentReader.Read(new MemoryStream(Package(
            ("styles.xml", "<office:document-styles xmlns:office='urn:oasis:names:tc:opendocument:xmlns:office:1.0'/>"),
            ("content.xml", "<office:document-content xmlns:office='urn:oasis:names:tc:opendocument:xmlns:office:1.0' xmlns:text='urn:oasis:names:tc:opendocument:xmlns:text:1.0'"
                + " xmlns:draw='urn:oasis:names:tc:opendocument:xmlns:drawing:1.0' xmlns:svg='http://www.w3.org/2000/svg' xmlns:fo='http://www.w3.org/1999/XSL/Format'>"
                + "<office:body><office:text>" + frame + "</office:text></office:body></office:document-content>"))), DocumentFormat.Odt).Document;
        Require(aliased.Sections[0].Blocks.OfType<DrawingShape>().SingleOrDefault() is { OffsetX.Points: > 56 and < 57, Width.Points: > 283 and < 284 },
            "A frame in the W3C svg namespace is read with its place: " + string.Join(", ", aliased.Sections[0].Blocks.Select(block => block.GetType().Name)));
        Require(w3c.Document.Sections[0].Blocks.OfType<DrawingShape>().Count() == 1, "The same frame in the ODF namespaces.");
    }

    private static void KeepsShownDocumentDates()
    {
        // A creation or save date, and a locked date, were read as today's date: the date they show was dropped.
        static string Field(string code, string shown, bool locked = false)
            => $"<w:r><w:fldChar w:fldCharType='begin'{(locked ? " w:fldLock='1'" : "")}/></w:r><w:r><w:instrText>{code}</w:instrText></w:r>"
                + $"<w:r><w:fldChar w:fldCharType='separate'/></w:r><w:r><w:t>{shown}</w:t></w:r><w:r><w:fldChar w:fldCharType='end'/></w:r>";
        var inlines = ((Paragraph)Docx("<w:p>" + Field("CREATEDATE \\@ \"dd.MM.yy\"", "01.02.20") + Field("DATE \\@ \"dd.MM.yy\"", "05.01.19", locked: true)
            + Field("DATE \\@ \"dd.MM.yy\"", "07.03.21") + "</w:p>").Sections[0].Blocks[0]).Inlines;
        Require(inlines is [Reglet.Field { Result: "01.02.20" }, Reglet.Field { Result: "05.01.19" }, DateField],
            "Document dates and locked dates keep the date they show, DATE stays today's: " + string.Join(", ", inlines.Select(inline => inline is Reglet.Field field ? field.Instruction + "=" + field.Result : inline.GetType().Name)));
    }

    private static void WritesOdtContentsEntries()
    {
        // The ODT writer built the entries from the Heading blocks and dropped the stored ones: contents over headings in
        // styles of their own came back empty, and numbers and page numbers of the entries were lost.
        var document = new PortableDocument(new DocumentMetadata(), new Section(new Block[]
        {
            new TableOfContents { Title = "Contents", Entries = [new Paragraph(new TextRun("1\tChapter in its own style\t5")), new Paragraph(new TextRun("2\tSecond\t9"))] },
            new Paragraph(new TextRun("Chapter in its own style")),
        }));
        var back = DocumentReader.Read(new MemoryStream(Write(document, DocumentFormat.Odt)), DocumentFormat.Odt).Document;
        var entries = back.Sections[0].Blocks.OfType<TableOfContents>().Single().Entries ?? [];
        Require(entries.Select(entry => string.Concat(entry.Inlines.OfType<TextRun>().Select(run => run.Text))).SequenceEqual(["1\tChapter in its own style\t5", "2\tSecond\t9"]),
            "ODT keeps the stored entries of a table of contents: " + string.Join(" | ", entries.Select(entry => string.Concat(entry.Inlines.OfType<TextRun>().Select(run => run.Text)))));
    }

    private static void ReadsBodyOutlineLevelAsBodyText()
    {
        // Word's "TOC Heading" is based on "heading 1" but states outline level 9 (body text): read as a heading, an ODT
        // table of contents listed the title of the contents itself (39 of 78 ODT round-trip differences were contents).
        var styles = $"<w:styles xmlns:w='{W}'>"
            + "<w:style w:type='paragraph' w:styleId='Heading1'><w:name w:val='heading 1'/><w:pPr><w:outlineLvl w:val='0'/></w:pPr></w:style>"
            + "<w:style w:type='paragraph' w:styleId='TOCHeading'><w:name w:val='TOC Heading'/><w:basedOn w:val='Heading1'/><w:pPr><w:outlineLvl w:val='9'/></w:pPr></w:style>"
            + "</w:styles>";
        var body = Body("<w:p><w:pPr><w:pStyle w:val='TOCHeading'/></w:pPr><w:r><w:t>Contents</w:t></w:r></w:p>"
            + "<w:p><w:pPr><w:pStyle w:val='Heading1'/></w:pPr><w:r><w:t>Chapter</w:t></w:r></w:p>"
            + "<w:p><w:pPr><w:pStyle w:val='Heading1'/><w:outlineLvl w:val='9'/></w:pPr><w:r><w:t>Plain</w:t></w:r></w:p>"
            + "<w:p><w:pPr><w:outlineLvl w:val='1'/></w:pPr><w:r><w:t>Direct</w:t></w:r></w:p>");
        var rels = "<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'>"
            + "<Relationship Id='rS' Type='http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles' Target='styles.xml'/></Relationships>";
        var blocks = DocumentReader.Read(new MemoryStream(Package(("word/document.xml", body), ("word/styles.xml", styles), ("word/_rels/document.xml.rels", rels))), DocumentFormat.Docx)
            .Document.Sections[0].Blocks;
        Require(blocks is [Paragraph, Heading { Level: HeadingLevel.Level1 }, Paragraph, Heading { Level: HeadingLevel.Level2 }],
            "Outline level 9 is body text, also against the base style, and a paragraph's own level comes first: " + string.Join(", ", blocks.Select(block => block is Heading heading ? "H" + (int)heading.Level : block.GetType().Name)));
    }

    private static void ReadsOdtWithDamagedMeta()
    {
        // LibreOffice's tdf112122.odt: a meta.xml cut off after its first tag refused the whole document.
        using var changed = new MemoryStream(Write(Lists(Item("kept", 1)), DocumentFormat.Odt));
        using (var zip = new ZipArchive(changed, ZipArchiveMode.Update, leaveOpen: true))
        {
            zip.GetEntry("meta.xml")!.Delete();
            using var writer = new StreamWriter(zip.CreateEntry("meta.xml").Open());
            writer.Write("<office:document-meta");
        }

        var read = DocumentReader.Read(new MemoryStream(changed.ToArray()), DocumentFormat.Odt);
        Require(System.Text.Encoding.UTF8.GetString(Write(read.Document, DocumentFormat.Text)).Contains("kept", StringComparison.Ordinal), "An ODT with a damaged meta.xml is read.");
        Require(read.Warnings.Any(warning => warning.Message.Contains("meta.xml", StringComparison.Ordinal)), "The damaged meta.xml is reported.");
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

    private static ReadResult Odt(string body, string defaults = "")
    {
        const string Styles = "<office:automatic-styles><style:style style:name=\"g\" style:family=\"graphic\"><style:graphic-properties style:wrap=\"run-through\" style:run-through=\"foreground\" style:horizontal-pos=\"from-left\" style:horizontal-rel=\"page\"/></style:style>"
            + "<style:style style:name=\"s\" style:family=\"graphic\"><style:graphic-properties draw:fill=\"solid\" draw:fill-color=\"#ff0000\"/></style:style>"
            + "<style:style style:name=\"f\" style:family=\"graphic\"><style:graphic-properties fo:border=\"2pt dashed #0000ff\" fo:background-color=\"#00ff00\"/></style:style></office:automatic-styles>";
        return DocumentReader.Read(new MemoryStream(Package(("styles.xml", "<office:document-styles xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:style=\"urn:oasis:names:tc:opendocument:xmlns:style:1.0\""
            + " xmlns:draw=\"urn:oasis:names:tc:opendocument:xmlns:drawing:1.0\" xmlns:svg=\"urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0\"><office:styles>" + defaults + "</office:styles></office:document-styles>"), ("content.xml", "<office:document-content xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\""
            + " xmlns:draw=\"urn:oasis:names:tc:opendocument:xmlns:drawing:1.0\" xmlns:svg=\"urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0\" xmlns:style=\"urn:oasis:names:tc:opendocument:xmlns:style:1.0\" xmlns:table=\"urn:oasis:names:tc:opendocument:xmlns:table:1.0\" xmlns:fo=\"urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0\">"
            + Styles + "<office:body><office:text>" + body + "</office:text></office:body></office:document-content>"))), DocumentFormat.Odt);
    }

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
