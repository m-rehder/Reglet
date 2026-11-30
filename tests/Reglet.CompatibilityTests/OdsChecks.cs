using System.Diagnostics;
using System.IO.Compression;
using System.Xml.Linq;
using Reglet;

/// <summary>
/// ADR-0047 step 1: workbooks as ODS. Values, rich text, styles, merged ranges and geometry; the ODF schema; what later
/// steps add is reported; with <c>REGLET_SOFFICE</c> LibreOffice opens the file and saves the same values as XLSX.
/// </summary>
internal static class OdsChecks
{
    private static readonly XNamespace Office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
    private static readonly XNamespace Style = "urn:oasis:names:tc:opendocument:xmlns:style:1.0";
    private static readonly XNamespace Text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
    private static readonly XNamespace Table = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
    private static readonly XNamespace Fo = "urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0";

    internal static int Run()
    {
        try
        {
            WritesValidPackage();
            WritesCellsAndStyles();
            WritesGeometry();
            ReportsLaterSteps();
            WritesDeterministically();
            OpensInLibreOffice();
            Console.WriteLine("Workbooks (ODS): all checks passed.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("Workbooks (ODS): " + exception);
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

    private static Workbook Sample()
    {
        var workbook = new Workbook();
        var sheet = workbook.AddWorksheet("Costs 2026");
        sheet.Cell("A1").Value = "Item";
        sheet.Cell("B1").Value = "  two  spaces\tand a tab";
        sheet.Cell("C1").Value = "line 1\nline 2";
        sheet.Cell("A2").Value = 12.5;
        sheet.Cell("B2").Value = new DateOnly(2026, 11, 30);
        sheet.Cell("C2").Value = new DateTime(2026, 11, 30, 14, 5, 0);
        sheet.Cell("D2").Value = true;
        sheet.Cell("E2").Value = new RichText(new RichTextRun("bold "), new RichTextRun("red", new CellFont { Bold = true, Color = Color.FromHex("C00000"), Name = "Liberation Serif" }));
        sheet.Cell("A1").Style = new CellStyle
        {
            Font = new CellFont { Bold = true, Size = 14 },
            Fill = Color.FromHex("DDEEFF"),
            Border = CellBorders.All(new CellBorderLine(CellBorderStyle.Medium, Color.FromHex("336699"))),
            HorizontalAlignment = CellHorizontalAlignment.Center,
            VerticalAlignment = CellVerticalAlignment.Top,
            WrapText = true,
        };
        sheet.Cell("A3").Style = new CellStyle { Indent = 2 };
        sheet.Cell("A3").Value = "indented";
        sheet.Cell("F6").Value = "far";
        sheet.Merge("A5:C5");
        sheet.Cell("A5").Value = "merged";
        sheet.ColumnWidths[1] = 20;
        sheet.ColumnWidths[2] = 20;
        sheet.RowHeights[1] = 30;
        workbook.AddWorksheet("Second").Cell("A1").Value = 1;
        return workbook;
    }

    private static (byte[] Bytes, WriteResult Result) Write(Workbook workbook, OdsWriteOptions? options = null)
    {
        using var output = new MemoryStream();
        var result = new OdsWorkbookWriter().WriteAsync(workbook, output, options).GetAwaiter().GetResult();
        return (output.ToArray(), result);
    }

    private static XDocument Part(byte[] package, string name)
    {
        using var zip = new ZipArchive(new MemoryStream(package));
        using var stream = zip.GetEntry(name)!.Open();
        return XDocument.Load(stream);
    }

    private static void WritesValidPackage()
    {
        var (bytes, result) = Write(Sample());
        Require(result.Warnings.Count == 0, "no warnings: " + string.Join("; ", result.Warnings));
        using (var zip = new ZipArchive(new MemoryStream(bytes)))
        {
            var first = zip.Entries[0];
            Require(first.FullName == "mimetype" && first.CompressedLength == first.Length, "mimetype first and stored");
        }

        var report = new DocumentValidator().Validate(new MemoryStream(bytes));
        Require(report.Format == "ODS" && report.IsValid, "valid ODF 1.3: " + string.Join("; ", report.Issues));
    }

    private static void WritesCellsAndStyles()
    {
        var content = Part(Write(Sample()).Bytes, "content.xml");
        var sheet = content.Descendants(Table + "table").First();
        Require((string?)sheet.Attribute(Table + "name") == "Costs 2026", "sheet name");
        var rows = sheet.Elements(Table + "table-row").ToList();
        XElement Cell(int row, int column) => Cells(rows[row - 1]).ElementAt(column - 1);

        Require(Cell(1, 2).Element(Text + "p")!.Nodes().Select(node => node is XElement e ? e.Name.LocalName + (string?)e.Attribute(Text + "c") : ((XText)node).Value)
            .SequenceEqual(["s2", "two ", "s", "spaces", "tab", "and a tab"]), "spaces and tabs as text:s and text:tab: " + Cell(1, 2));
        Require(Cell(1, 3).Elements(Text + "p").Select(p => p.Value).SequenceEqual(["line 1", "line 2"]), "a line break is a new paragraph");
        Require((string?)Cell(2, 1).Attribute(Office + "value-type") == "float" && (string?)Cell(2, 1).Attribute(Office + "value") == "12.5", "number");
        Require((string?)Cell(2, 2).Attribute(Office + "date-value") == "2026-11-30" && (string?)Cell(2, 3).Attribute(Office + "date-value") == "2026-11-30T14:05:00", "dates");
        Require((string?)Cell(2, 4).Attribute(Office + "boolean-value") == "true", "boolean");
        var span = Cell(2, 5).Descendants(Text + "span").Single();
        Require(span.Value == "red" && Cell(2, 5).Value == "bold red", "rich text run in a span");

        var styles = content.Descendants(Style + "style").ToDictionary(style => (string)style.Attribute(Style + "name")!);
        var header = styles[(string)Cell(1, 1).Attribute(Table + "style-name")!];
        var cellProperties = header.Element(Style + "table-cell-properties")!;
        Require((string?)cellProperties.Attribute(Fo + "background-color") == "#ddeeff"
            && (string?)cellProperties.Attribute(Fo + "border-top") == "1.75pt solid #336699"
            && (string?)cellProperties.Attribute(Style + "vertical-align") == "top"
            && (string?)cellProperties.Attribute(Fo + "wrap-option") == "wrap", "fill, border, vertical alignment, wrap: " + header);
        Require((string?)header.Element(Style + "paragraph-properties")!.Attribute(Fo + "text-align") == "center", "centred");
        var font = header.Element(Style + "text-properties")!;
        Require((string?)font.Attribute(Fo + "font-weight") == "bold" && (string?)font.Attribute(Fo + "font-size") == "14pt", "font");
        var indented = styles[(string)Cell(3, 1).Attribute(Table + "style-name")!].Element(Style + "paragraph-properties")!;
        Require((string?)indented.Attribute(Fo + "text-align") == "start" && (string?)indented.Attribute(Fo + "margin-left") == "31.5pt", "an indented General cell is left aligned: " + indented);
        var runStyle = styles[(string)span.Attribute(Text + "style-name")!].Element(Style + "text-properties")!;
        Require((string?)runStyle.Attribute(Fo + "color") == "#c00000" && (string?)runStyle.Attribute(Style + "font-name") == "Liberation Serif", "run font");
        Require(content.Descendants(Style + "font-face").Any(face => (string?)face.Attribute(Style + "name") == "Liberation Serif"), "used fonts are declared");
    }

    /// <summary>The cells of a row with repeated cells expanded.</summary>
    private static IEnumerable<XElement> Cells(XElement row)
        => row.Elements().SelectMany(cell => Enumerable.Repeat(cell, (int?)cell.Attribute(Table + "number-columns-repeated") ?? 1));

    private static void WritesGeometry()
    {
        var content = Part(Write(Sample()).Bytes, "content.xml");
        var sheet = content.Descendants(Table + "table").First();
        var columns = sheet.Elements(Table + "table-column").ToList();
        Require(columns.Count == 2 && (int?)columns[0].Attribute(Table + "number-columns-repeated") == 2
            && (int?)columns[1].Attribute(Table + "number-columns-repeated") == 4, "equal columns share one element (A:B wide, C:F default)");
        var styles = content.Descendants(Style + "style").ToDictionary(style => (string)style.Attribute(Style + "name")!);
        Require((string?)styles[(string)columns[0].Attribute(Table + "style-name")!].Element(Style + "table-column-properties")!.Attribute(Style + "column-width") == "114.946pt",
            "20 digits: stored width 20.7109 × 5.55 pt, as LibreOffice reads Excel's widths");
        var rows = sheet.Elements(Table + "table-row").ToList();
        Require((string?)styles[(string)rows[0].Attribute(Table + "style-name")!].Element(Style + "table-row-properties")!.Attribute(Style + "row-height") == "30pt", "row height");
        Require((int?)rows[3].Attribute(Table + "number-rows-repeated") is null && rows.Count == 6, "rows 1-6, no empty run left");

        var merged = Cells(rows[4]).ToList();
        Require((int?)merged[0].Attribute(Table + "number-columns-spanned") == 3 && merged[1].Name == Table + "covered-table-cell"
            && merged[2].Name == Table + "covered-table-cell", "merged range with covered cells");
        Require(Cells(rows[5]).Count() == 6 && Cells(rows[5]).Last().Value == "far", "a far cell is reached with repeated empty cells");

        var empty = new Workbook();
        empty.AddWorksheet("Empty");
        var emptyContent = Part(Write(empty).Bytes, "content.xml");
        Require(emptyContent.Descendants(Table + "table-row").Count() == 1 && emptyContent.Descendants(Table + "table-cell").Count() == 1, "an empty sheet has one row and cell");
        Require(new DocumentValidator().Validate(new MemoryStream(Write(empty).Bytes)).IsValid, "an empty sheet is valid");
    }

    private static void ReportsLaterSteps()
    {
        var workbook = new Workbook();
        var sheet = workbook.AddWorksheet("Later");
        sheet.Cell("A1").Value = 2;
        sheet.Cell("A2").Formula = "A1*2";
        sheet.Cell("A3").Style = new CellStyle { NumberFormat = "0.00" };
        sheet.PageSetup = sheet.PageSetup with { Orientation = PageOrientation.Landscape };
        var warnings = Write(workbook).Result.Warnings.Select(warning => warning.Message).ToList();
        Require(warnings.Count == 3 && warnings.Any(message => message.Contains("formulas", StringComparison.Ordinal))
            && warnings.Any(message => message.Contains("number formats", StringComparison.Ordinal))
            && warnings.Any(message => message.Contains("page setup", StringComparison.Ordinal)), "later steps are reported: " + string.Join("; ", warnings));

        try
        {
            Write(workbook, new OdsWriteOptions { UnsupportedContent = UnsupportedContentBehavior.Fail });
            throw new InvalidOperationException("fail mode did not throw");
        }
        catch (UnsupportedFeatureException)
        {
        }

        try
        {
            Write(new Workbook());
            throw new InvalidOperationException("an empty workbook was written");
        }
        catch (DocumentValidationException)
        {
        }
    }

    private static void WritesDeterministically()
        => Require(Write(Sample()).Bytes.AsSpan().SequenceEqual(Write(Sample()).Bytes), "the same workbook gives the same bytes");

    /// <summary>LibreOffice opens the ODS and saves it as XLSX; the values come back.</summary>
    private static void OpensInLibreOffice()
    {
        var soffice = Environment.GetEnvironmentVariable("REGLET_SOFFICE");
        if (string.IsNullOrEmpty(soffice))
        {
            Console.WriteLine("Workbooks (ODS): LibreOffice check skipped (REGLET_SOFFICE not set).");
            return;
        }

        var work = Directory.CreateTempSubdirectory("reglet-ods-");
        try
        {
            var source = Path.Combine(work.FullName, "sample.ods");
            File.WriteAllBytes(source, Write(Sample()).Bytes);
            using (var process = Process.Start(new ProcessStartInfo(soffice, ["--headless", $"-env:UserInstallation=file://{work.FullName}/profile", "--convert-to", "xlsx", "--outdir", work.FullName, source])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            })!)
            {
                process.WaitForExit(120_000);
            }

            using var xlsx = File.OpenRead(Path.Combine(work.FullName, "sample.xlsx"));
            var back = new XlsxWorkbookReader().Read(xlsx);
            var sheet = back["Costs 2026"];
            Require(sheet.Cell("A1").Value is "Item" && sheet.Cell("B1").Value?.ToString() == "  two  spaces\tand a tab"
                && sheet.Cell("C1").Value?.ToString() == "line 1\nline 2", "texts: " + sheet.Cell("B1").Value);
            Require(sheet.Cell("A2").Value is 12.5 && sheet.Cell("D2").Value is true, "number and boolean");
            Require(sheet.Cell("B2").Value is DateTime date && date == new DateTime(2026, 11, 30), "date: " + sheet.Cell("B2").Value);
            Require(sheet.Cell("E2").Value?.ToString() == "bold red" && sheet.Cell("A1").Style.Font.Bold && sheet.Cell("A1").Style.Fill == Color.FromHex("DDEEFF"), "rich text and style");
            Require(sheet.MergedRanges.Any(range => range.ToString() == "A5:C5") && Math.Abs(sheet.ColumnWidths[1] - 20) < 0.5 && Math.Abs(sheet.RowHeights[1] - 30) < 0.5,
                $"merge and geometry: widths {string.Join(",", sheet.ColumnWidths)} heights {string.Join(",", sheet.RowHeights)}");
            Require(back["Second"].Cell("A1").Value is 1.0, "second sheet");
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }
}
