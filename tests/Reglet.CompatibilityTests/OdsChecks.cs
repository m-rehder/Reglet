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
            TranslatesFormulas();
            TranslatesNumberFormats();
            WritesImagesAndPageSetup();
            ReadsWhatItWrites();
            ReadsTolerantly();
            ResistsHostileFiles();
            WritesEdgeCases();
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
        var second = workbook.AddWorksheet("Second");
        second.Cell("A1").Value = 1;
        foreach (var (reference, formula) in Formulas)
        {
            second.Cell(reference).Formula = formula;
        }

        return workbook;
    }

    /// <summary>Formulas of the sample's second sheet and the value LibreOffice calculates for each.</summary>
    private static readonly (string Reference, string Formula)[] Formulas =
    [
        ("B1", "A1*2"), ("C1", "SUM(A1:B1)"), ("D1", "'Costs 2026'!A2+1"), ("E1", "IF(A1>0,\"pos\",\"neg\")"),
        ("F1", "CONCAT(\"a\",\"b\")"), ("G1", "AND(TRUE,NOT(FALSE))"), ("H1", "ROUND(2.345,2)"),
        ("I1", "_xlfn.TEXTJOIN(\"-\",TRUE,\"x\",\"y\")"), ("J1", "SUM($A$1:B1)*(1+1)"),
    ];

    private static readonly object[] FormulaValues = [2.0, 3.0, 13.5, "pos", "ab", true, 2.35, "x-y", 6.0];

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
        sheet.Cell("A2").Formula = "Total*2";
        sheet.Cell("A3").Style = new CellStyle { NumberFormat = "##0.0E+0" };
        sheet.Cell("A3").Value = 12345;
        var warnings = Write(workbook).Result.Warnings.Select(warning => warning.Message).ToList();
        Require(warnings.Count == 2 && warnings.Any(message => message.Contains("'Later'!A2 uses the name 'Total'", StringComparison.Ordinal))
            && warnings.Any(message => message.Contains("\"##0.0E+0\" uses engineering notation", StringComparison.Ordinal)), "what ODS cannot show is reported: " + string.Join("; ", warnings));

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

    private static void TranslatesFormulas()
    {
        foreach (var (excel, open) in new[]
        {
            ("A1*2", "of:=[.A1]*2"),
            ("SUM($A$1:B$2,7)", "of:=SUM([.$A$1:.B$2];7)"),
            ("'My sheet'!A1+Data!B2:C3", "of:=['My sheet'.A1]+['Data'.B2:.C3]"),
            ("'It''s'!A1", "of:=['It''s'.A1]"),
            ("SUM(A:C)+SUM(2:3)", "of:=SUM([.A:.C])+SUM([.2:.3])"),
            ("IF(A1>=1,\"a,b\"\"c\",FALSE)", "of:=IF([.A1]>=1;\"a,b\"\"c\";FALSE())"),
            ("LOG10(100)+(1+2)*3", "of:=LOG10(100)+(1+2)*3"),
            ("_xlfn.CONCAT(\"a\",T.DIST(1,5,TRUE))", "of:=COM.MICROSOFT.CONCAT(\"a\";COM.MICROSOFT.T.DIST(1;5;TRUE()))"),
            ("IFERROR(1/0,#N/A)&\"x\"", "of:=IFERROR(1/0;#N/A)&\"x\""),
            ("-A1%^2<>1.5E+3", "of:=-[.A1]%^2<>1.5E+3"),
            ("FORMULATEXT(A1)&SKEW.P(1,2)", "of:=FORMULA([.A1])&SKEWP(1;2)"),
            ("F.DIST(1,2,3,TRUE)+FDIST(1,2,3)+NORMSDIST(1)", "of:=FDIST(1;2;3;TRUE())+LEGACY.FDIST(1;2;3)+LEGACY.NORMSDIST(1)"),
            ("CEILING(1.5,1)+HSTACK(1)", "of:=COM.MICROSOFT.CEILING(1.5;1)+COM.MICROSOFT.HSTACK(1)"),
        })
        {
            var (translated, problem) = OdsFormula.ToOpenFormula(excel);
            Require(translated == open, $"{excel} → {translated ?? problem}, expected {open}");
            var (back, backProblem) = OdsFormula.ToExcel(open);
            var expected = excel.Replace("_xlfn.", string.Empty, StringComparison.Ordinal).Replace("Data!", "Data!", StringComparison.Ordinal);
            Require(back == expected, $"{open} → {back ?? backProblem}, expected {expected}");
        }

        foreach (var (excel, problem) in new[]
        {
            ("Total*2", "the name 'Total'"), ("SUM((A1,B1))", "union"), ("{1,2}", "array"), ("Table1[Col]", "name"),
            ("[Book.xlsx]Sheet!A1", "structured"), ("SUM(A1", "unbalanced"), ("\"open", "unterminated"),
            ("", "empty"), (" ", "empty"), ("IF(A1;1;2)", "semicolon"), ("SUM(A1#)", "spill"), ("XFE1+1", "the name 'XFE1'"), ("A1048577", "the name"),
        })
        {
            Require(OdsFormula.ToOpenFormula(excel) is (null, { } found) && found.Contains(problem, StringComparison.Ordinal), $"{excel} is refused for {problem}: {OdsFormula.ToOpenFormula(excel)}");
        }

        Require(OdsFormula.ToExcel("of:=[$'Other'.A1:.B2]+['x'.A1:'y'.B2]") is (null, _), "a 3-D reference is refused");
        Require(OdsFormula.ToExcel("of:=['A1'.A1]") is ("'A1'!A1", null), "a sheet named like a cell stays quoted");
        Require(OdsFormula.ToExcel("of:=_xlfn.regextest(\"a\";\"b\")") is ("REGEXTEST(\"a\",\"b\")", null), "a function LibreOffice keeps with Excel's prefix reads without it");
        // Audit 6, F6: ODF's own CEILING and FLOOR are Excel's CEILING.MATH and FLOOR.MATH (as LibreOffice saves them).
        Require(OdsFormula.ToExcel("of:=CEILING(2.3)+FLOOR(-2.5;2)+COM.MICROSOFT.CEILING(1;1)") is ("CEILING.MATH(2.3)+FLOOR.MATH(-2.5,2)+CEILING(1,1)", null),
            "ODF CEILING/FLOOR: " + OdsFormula.ToExcel("of:=CEILING(2.3)+FLOOR(-2.5;2)+COM.MICROSOFT.CEILING(1;1)"));
        // Audit 6, F7: references to other files and to deleted sheets are not made local.
        Require(OdsFormula.ToExcel("of:=['file:///x.ods'#$Sheet1.A1]") is (null, _), "a reference to another file is not translated");
        Require(OdsFormula.ToExcel("of:=[$#REF!.A1]") is (null, _), "a reference to a deleted sheet is not translated");
        Require(OdsFormula.ToExcel("of:=['a#b'.A1]") is ("'a#b'!A1", null), "a sheet name with # in quotes stays");
        // Audit 6, nits: beyond the sheet, sheets named like R1C1 cells or booleans, and a sheet only on an area's second part.
        Require(OdsFormula.ToExcel("of:=[.XFE1]") is (null, _), "a column beyond XFD is no cell");
        Require(OdsFormula.ToExcel("of:=['R1C1'.A1]+['TRUE'.B2]+['RC'.C3]") is ("'R1C1'!A1+'TRUE'!B2+'RC'!C3", null),
            "sheets named like R1C1 cells or booleans are quoted: " + OdsFormula.ToExcel("of:=['R1C1'.A1]+['TRUE'.B2]+['RC'.C3]"));
        Require(OdsFormula.ToExcel("of:=[.A1:$Sheet1.B2]") is (null, _), "a sheet only on the second part is not translated");
        Require(OdsFormula.ToExcel("of:=[$Sheet1.A1:.B2]") is ("Sheet1!A1:B2", null), "a sheet only on the first part is the area's sheet");
        Require(OdsFormula.ToExcel("of:=[$'Other'.A1:.B2]") is ("Other!A1:B2", null), "an absolute sheet and a repeated area part");
    }

    /// <summary>LibreOffice reads images and the page setup and saves them back as XLSX.</summary>
    private static void KeepsImagesAndPageSetupInLibreOffice(string soffice, string work)
    {
        var source = Path.Combine(work, "pages.ods");
        File.WriteAllBytes(source, Write(Pages()).Bytes);
        using (var process = Process.Start(new ProcessStartInfo(soffice, ["--headless", $"-env:UserInstallation=file://{work}/profile", "--convert-to", "xlsx", "--outdir", work, source])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!)
        {
            process.WaitForExit(120_000);
        }

        using var xlsx = File.OpenRead(Path.Combine(work, "pages.xlsx"));
        var sheet = new XlsxWorkbookReader().Read(xlsx)["My Sheet"];
        var setup = sheet.PageSetup;
        Require(setup.Orientation == PageOrientation.Landscape && setup.PaperSize == SheetPaperSize.Letter && setup.FitToPagesWide == 1 && setup.FitToPagesTall == 0,
            $"page: {setup.Orientation} {setup.PaperSize} fit {setup.FitToPagesWide}×{setup.FitToPagesTall}");
        Require(Math.Abs(setup.Margins.Left.Points - Length.FromCentimeters(4).Points) < 0.5 && Math.Abs(setup.Margins.Top.Points - Length.FromCentimeters(1).Points) < 0.5, "margins");
        Require(setup.PrintArea == "A1:D20" && setup.RepeatRows == (2, 3), $"print area {setup.PrintArea}, rows {setup.RepeatRows}");
        var image = sheet.Images.FirstOrDefault(image => image.Row == 2 && image.Column == 3);
        Require(sheet.Images.Count == 2 && image is not null && image.AlternativeText == "Logo" && Math.Abs((image.WidthPixels ?? 0) - 80) <= 1,
            $"images: {string.Join(", ", sheet.Images.Select(i => $"{i.Row}/{i.Column} {i.WidthPixels}x{i.HeightPixels} {i.AlternativeText}"))}");
    }

    /// <summary>
    /// Every format code on every value: LibreOffice reads the ODF styles and saves them as XLSX codes, and those codes
    /// show each value as the original code does (Excel's text in German).
    /// </summary>
    private static void ShowsFormatsAsLibreOfficeReadsThem(string soffice, string work)
    {
        var workbook = new Workbook();
        var sheet = workbook.AddWorksheet("Formats");
        for (var row = 0; row < FormatCodes.Length; row++)
        {
            for (var column = 0; column < FormatValues.Length; column++)
            {
                var cell = sheet.Cell(row + 1, column + 1);
                cell.Value = FormatCodes[row].Contains('@', StringComparison.Ordinal) ? "text" : FormatValues[column];
                cell.Style = new CellStyle { NumberFormat = FormatCodes[row] };
            }
        }

        var source = Path.Combine(work, "formats.ods");
        File.WriteAllBytes(source, Write(workbook).Bytes);
        using (var process = Process.Start(new ProcessStartInfo(soffice, ["--headless", $"-env:UserInstallation=file://{work}/profile", "--convert-to", "xlsx", "--outdir", work, source])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!)
        {
            process.WaitForExit(120_000);
        }

        using var xlsx = File.OpenRead(Path.Combine(work, "formats.xlsx"));
        var back = new XlsxWorkbookReader().Read(xlsx)["Formats"];
        var german = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
        var mismatches = new List<string>();
        for (var row = 0; row < FormatCodes.Length; row++)
        {
            for (var column = 0; column < FormatValues.Length; column++)
            {
                var original = sheet.Cell(row + 1, column + 1);
                var read = back.Cell(row + 1, column + 1);
                var expected = original.GetFormattedText(german);
                // Saving XLSX, LibreOffice writes a date's '.' as Excel's '/' (the reader's date separator); in the ODS it
                // shows the dot (checked in its PDF: 15.3.2023, Mittwoch, 15. März 2023).
                var readCode = CellFormatter.IsDateFormat(FormatCodes[row]) && FormatCodes[row].Contains('.', StringComparison.Ordinal)
                    ? read.Style.NumberFormat?.Replace('/', '.')
                    : read.Style.NumberFormat;
                var actual = CellFormatter.Format(original.Value, readCode, german);
                if (expected != actual)
                {
                    mismatches.Add($"{FormatCodes[row]} (LibreOffice: {read.Style.NumberFormat}) on {original.Value}: '{actual}', expected '{expected}'");
                }
            }
        }

        Require(mismatches.Count == 0, "LibreOffice shows formats differently:\n" + string.Join("\n", mismatches));
    }

    /// <summary>Format codes and values: the code read back from its ODF styles shows every value as the original does.</summary>
    private static readonly string[] FormatCodes =
    [
        "0", "0.00", "#,##0", "#,##0.00", "#,##0.00;[Red]-#,##0.00", "#,##0.00;(#,##0.00);\"-\"", "0%", "0.0%", "0.00E+00",
        "# ?/?", "?/?", "# ?/8", "000-00-0000", "#,##0,", "[$€-407] #,##0.00", "#,##0.00 [$€-407]",
        "[>=100]\"big \"0;[<0]\"neg \"0;\"small \"0", "d.m.yyyy", "dd.mm.yyyy hh:mm", "dddd, d. mmmm yyyy", "mmm yy",
        "h:mm AM/PM", "[h]:mm:ss", "mm:ss.0", "@", "\"Nr. \"@", "General", "0.0#", "#.00", "0.00\" kg\"", "yyyy-mm-dd",
        // Audit 6, F1–F4 and F8.
        "0 ?/16", "# ?/100", "[$-409]#,##0.00", "0 %", "0.00%\" off\"", "(###) ###-####", "[<=9999999]###-####;(###) ###-####", "[Red][h]:mm",
    ];

    private static readonly double[] FormatValues = [1234.567, -1234.567, 0, 0.125, 45000.75, 1.5, 123456789];

    private static void TranslatesNumberFormats()
    {
        var german = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
        foreach (var code in FormatCodes)
        {
            var (styles, problem) = OdsNumberFormat.ToDataStyles(code, "N9");
            Require(styles is not null && problem is null, $"{code}: {problem}");
            var byName = styles!.ToDictionary(style => (string)style.Attribute(XName.Get("name", Style.NamespaceName))!);
            var back = OdsNumberFormat.ToExcel(styles![^1], name => byName.GetValueOrDefault(name));
            Require(back is not null, $"{code} reads back");
            foreach (var value in FormatValues)
            {
                object input = code.Contains('@', StringComparison.Ordinal) ? "text" : value;
                var expected = CellFormatter.Format(input, code, german);
                var actual = CellFormatter.Format(input, back, german);
                Require(expected == actual, $"{code} → {back}: {value} shows '{actual}', expected '{expected}'");
            }
        }

        // Audit 6: the code read back is the original (or the same code in other words).
        foreach (var (code, expected) in new[]
        {
            ("0 ?/16", "0 ?/16"), ("# ?/100", "# ?/100"), ("[$-409]#,##0.00", "#,##0.00"), ("0 %", "0 %"), ("0.00%\" off\"", "0.00%\" off\""),
            ("(###) ###-####", "(#) ###-####"), ("##-##", "#-##"), ("[Red][h]:mm", "[Red][h]:mm"),
        })
        {
            var (styles, problem) = OdsNumberFormat.ToDataStyles(code, "N9");
            var byName = styles?.ToDictionary(style => (string)style.Attribute(XName.Get("name", Style.NamespaceName))!);
            var back = styles is null ? problem : OdsNumberFormat.ToExcel(styles[^1], name => byName!.GetValueOrDefault(name));
            Require(back == expected, $"{code} reads back as {back}, expected {expected}");
        }

        Require(OdsNumberFormat.ToDataStyles("[$-409]#,##0.00", "N9").Styles?[^1].Name.LocalName == "number-style", "a locale tag alone is no currency");

        // Audit 6, nits: tags and slashes in quotes are text; a trailing point stays; what ODF cannot show is reported.
        Require(OdsNumberFormat.ToDataStyles("\"[Red]\"0", "N9").Styles?[^1].Element(Style + "text-properties") is null, "a colour in quotes is text");
        Require(OdsNumberFormat.ToDataStyles("\"[$X-407]\"0.00", "N9").Styles?[^1].Name.LocalName == "number-style", "a currency tag in quotes is text");
        foreach (var code in new[] { "0\\/0", "#\"/\"#" })
        {
            var (styles, problem) = OdsNumberFormat.ToDataStyles(code, "N9");
            Require(styles is not null && problem is null, $"{code}: {problem}");
            var byName = styles!.ToDictionary(style => (string)style.Attribute(XName.Get("name", Style.NamespaceName))!);
            var back = OdsNumberFormat.ToExcel(styles![^1], name => byName.GetValueOrDefault(name));
            foreach (var value in FormatValues)
            {
                Require(CellFormatter.Format(value, back, german) == CellFormatter.Format(value, code, german),
                    $"{code} → {back}: {value} shows '{CellFormatter.Format(value, back, german)}', expected '{CellFormatter.Format(value, code, german)}'");
            }
        }

        Require(CellFormatter.Format(1234.0, "0\\/0", german) == "123/4", "an escaped slash is no fraction: " + CellFormatter.Format(1234.0, "0\\/0", german));
        foreach (var (code, problem) in new[] { ("00.00.00", "second decimal point"), ("0.", "decimal point without decimals"), ("0/0", "padded with zeros"), ("# 0/00", "padded with zeros") })
        {
            Require(OdsNumberFormat.ToDataStyles(code, "N9").Problem?.Contains(problem, StringComparison.Ordinal) == true, $"{code} reports {problem}");
        }

        foreach (var (code, problem) in new[] { ("##0.0E+0", "engineering"), ("[Color12]0", "indexed colour"), ("0;-0;0;@", "text section") })
        {
            Require(OdsNumberFormat.ToDataStyles(code, "N9").Problem?.Contains(problem, StringComparison.Ordinal) == true, $"{code} reports {problem}");
        }
    }

    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAYAAAD0In+KAAAAEUlEQVR4nGP4z8DwHwQZGBgAJPIF+08CpZgAAAAASUVORK5CYII=");

    private static Workbook Pages()
    {
        var workbook = new Workbook();
        var sheet = workbook.AddWorksheet("My Sheet");
        for (var row = 1; row <= 5; row++)
        {
            sheet.Cell(row, 1).Value = row;
        }

        sheet.Images.Add(new WorksheetImage(Png, 2, 3) { WidthPixels = 80, HeightPixels = 40, AlternativeText = "Logo" });
        sheet.Images.Add(new WorksheetImage(Png, 7, 1));
        sheet.PageSetup = sheet.PageSetup with
        {
            Orientation = PageOrientation.Landscape,
            PaperSize = SheetPaperSize.Letter,
            FitToPagesWide = 1,
            FitToPagesTall = 0,
            Margins = new PageMargins(Length.FromCentimeters(1), Length.FromCentimeters(2), Length.FromCentimeters(3), Length.FromCentimeters(4)),
            PrintArea = "A1:D20",
            RepeatRows = (2, 3),
        };
        workbook.AddWorksheet("Plain").Cell("A1").Value = "x";
        return workbook;
    }

    private static void WritesImagesAndPageSetup()
    {
        var (bytes, result) = Write(Pages());
        Require(result.Warnings.Count == 0, "no warnings: " + string.Join("; ", result.Warnings));
        var report = new DocumentValidator().Validate(new MemoryStream(bytes));
        Require(report.IsValid, "valid ODF 1.3: " + string.Join("; ", report.Issues));

        var content = Part(bytes, "content.xml");
        XNamespace draw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
        XNamespace xlink = "http://www.w3.org/1999/xlink";
        var table = content.Descendants(Table + "table").First();
        Require((string?)table.Attribute(Table + "print-ranges") == "'My Sheet'.A1:'My Sheet'.D20", "print range");
        var header = table.Element(Table + "table-header-rows");
        Require(header is not null && header.Elements(Table + "table-row").Count() == 2
            && header.Elements(Table + "table-row").First().Elements().First().Attribute(Office + "value")?.Value == "2", "rows 2-3 repeated");
        var frames = content.Descendants(draw + "frame").ToList();
        Require(frames.Count == 2 && (string?)frames[0].Attribute(XName.Get("width", "urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0")) == "60pt"
            && frames[0].Element(XName.Get("desc", "urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0"))?.Value == "Logo"
            && (string?)frames[1].Element(draw + "image")!.Attribute(xlink + "href") == "Pictures/image1.png", "frames (equal data share one picture): " + frames.Count);
        using (var zip = new ZipArchive(new MemoryStream(bytes)))
        {
            Require(zip.GetEntry("Pictures/image1.png") is not null && Part(bytes, "META-INF/manifest.xml").ToString().Contains("Pictures/image1.png", StringComparison.Ordinal), "picture and manifest");
        }

        var styles = Part(bytes, "styles.xml");
        var layouts = styles.Descendants(Style + "page-layout-properties").ToList();
        Require(layouts.Count == 2, "a layout per distinct page setup: " + layouts.Count);
        Require((string?)layouts[0].Attribute(Fo + "page-width") == "792pt" && (string?)layouts[0].Attribute(Style + "print-orientation") == "landscape"
            && (string?)layouts[0].Attribute(Style + "scale-to-X") == "1" && layouts[0].Attribute(Style + "scale-to-Y") is null
            && (string?)layouts[0].Attribute(Fo + "margin-left") == "113.386pt", "Letter landscape, one page wide, margins: " + layouts[0]);
        Require((string?)layouts[1].Attribute(Fo + "page-width") == "595.276pt" && (string?)layouts[1].Attribute(Fo + "margin-top") == "54pt", "A4 with Excel's margins");
    }

    private static Workbook Read(byte[] bytes) => new OdsWorkbookReader().Read(new MemoryStream(bytes));

    /// <summary>Two workbooks hold the same: cells (value, formula, style), merges, widths, heights, images and page setup.</summary>
    private static void RequireSame(Workbook expected, Workbook actual, string what, bool exactFormulas = true)
    {
        Require(expected.Worksheets.Select(sheet => sheet.Name).SequenceEqual(actual.Worksheets.Select(sheet => sheet.Name)), $"{what}: sheet names");
        var german = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
        foreach (var sheet in expected.Worksheets)
        {
            var other = actual[sheet.Name];
            foreach (var cell in sheet.Cells)
            {
                var read = other.Cell(cell.Row, cell.Column);
                var where = $"{what}: '{sheet.Name}'!{cell.Reference}";
                Require(cell.Formula is null ? read.Formula is null : (!exactFormulas || read.Formula == cell.Formula.Replace("_xlfn.", string.Empty, StringComparison.Ordinal)),
                    $"{where} formula {read.Formula}, expected {cell.Formula}");
                if (cell.Formula is null)
                {
                    var same = cell.Value switch
                    {
                        RichText rich => read.Value is RichText back && back.ToString() == rich.ToString()
                            && back.Runs.Select(run => run.Font ?? CellFont.Default).SequenceEqual(rich.Runs.Select(run => run.Font ?? CellFont.Default)),
                        DateOnly date => read.Value is DateTime back && back == date.ToDateTime(TimeOnly.MinValue),
                        _ => Equals(cell.Value, read.Value),
                    };
                    Require(same, $"{where} value '{read.Value}' ({read.Value?.GetType().Name}), expected '{cell.Value}'");
                }

                var style = cell.Style with { NumberFormat = null };
                if (style.Indent > 0 && style.HorizontalAlignment == CellHorizontalAlignment.General)
                {
                    style = style with { HorizontalAlignment = CellHorizontalAlignment.Left };
                }

                Require(read.Style with { NumberFormat = null } == style, $"{where} style {read.Style}, expected {style}");
                Require(cell.Formula is not null || cell.GetFormattedText(german) == read.GetFormattedText(german),
                    $"{where} shows '{read.GetFormattedText(german)}' ({read.Style.NumberFormat}), expected '{cell.GetFormattedText(german)}' ({cell.Style.NumberFormat})");
            }

            Require(sheet.MergedRanges.SequenceEqual(other.MergedRanges), $"{what}: merges of '{sheet.Name}'");
            Require(sheet.ColumnWidths.All(entry => other.ColumnWidths.TryGetValue(entry.Key, out var width) && Math.Abs(width - entry.Value) < 0.02),
                $"{what}: widths {string.Join(",", other.ColumnWidths)}");
            Require(sheet.RowHeights.All(entry => other.RowHeights.TryGetValue(entry.Key, out var height) && Math.Abs(height - entry.Value) < 0.01), $"{what}: heights");
            Require(sheet.Images.Count == other.Images.Count && sheet.Images.Zip(other.Images).All(pair => pair.First.Row == pair.Second.Row
                && pair.First.Column == pair.Second.Column && pair.First.AlternativeText == pair.Second.AlternativeText
                && (pair.First.WidthPixels ?? pair.First.Info.PixelWidth) == pair.Second.WidthPixels && pair.First.Data.Span.SequenceEqual(pair.Second.Data.Span)),
                $"{what}: images of '{sheet.Name}'");
            var setup = other.PageSetup;
            Require(setup.Orientation == sheet.PageSetup.Orientation && setup.PaperSize == sheet.PageSetup.PaperSize
                && setup.PrintArea == sheet.PageSetup.PrintArea && setup.RepeatRows == sheet.PageSetup.RepeatRows
                && (setup.FitToPagesWide, setup.FitToPagesTall) == (sheet.PageSetup.FitToPagesWide is null && sheet.PageSetup.FitToPagesTall is null
                    ? ((int?, int?))(null, null) : (sheet.PageSetup.FitToPagesWide ?? 1, sheet.PageSetup.FitToPagesTall ?? 1))
                && Math.Abs(setup.Margins.Left.Points - sheet.PageSetup.Margins.Left.Points) < 0.01, $"{what}: page setup of '{sheet.Name}': {setup}");
        }
    }

    private static Workbook Everything()
    {
        var workbook = Sample();
        var formats = workbook.AddWorksheet("Formats");
        for (var row = 0; row < FormatCodes.Length; row++)
        {
            for (var column = 0; column < 3; column++)
            {
                var cell = formats.Cell(row + 1, column + 1);
                cell.Value = FormatCodes[row].Contains('@', StringComparison.Ordinal) ? "text" : FormatValues[column];
                cell.Style = new CellStyle { NumberFormat = FormatCodes[row] };
            }
        }

        var pages = Pages();
        var page = workbook.AddWorksheet("My Sheet");
        foreach (var cell in pages["My Sheet"].Cells)
        {
            page.Cell(cell.Row, cell.Column).Value = cell.Value;
        }

        foreach (var image in pages["My Sheet"].Images)
        {
            page.Images.Add(image);
        }

        page.PageSetup = pages["My Sheet"].PageSetup;
        return workbook;
    }

    private static void ReadsWhatItWrites()
    {
        var workbook = Everything();
        RequireSame(workbook, Read(Write(workbook).Bytes), "round trip");
    }

    private static void ReadsTolerantly()
    {
        // Rows and cells repeated to the sheet's end (as LibreOffice writes them) are not expanded into cells.
        const string content = """
            <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0" xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0" xmlns:style="urn:oasis:names:tc:opendocument:xmlns:style:1.0" xmlns:fo="urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0">
            <office:automatic-styles><style:style style:name="ce1" style:family="table-cell"><style:table-cell-properties fo:background-color="#ff0000"/></style:style></office:automatic-styles>
            <office:body><office:spreadsheet><table:table table:name="T"><table:table-column table:number-columns-repeated="16384"/>
            <table:table-row><table:table-cell office:value-type="float" office:value="1"/><table:table-cell table:number-columns-repeated="16383"/></table:table-row>
            <table:table-row table:number-rows-repeated="3"><table:table-cell office:value-type="string"><text:p>  a <text:span>b</text:span>  c<text:s text:c="2"/>d</text:p><text:p>x</text:p></table:table-cell><table:table-cell table:style-name="ce1" table:number-columns-repeated="16383"/></table:table-row>
            <table:table-row table:number-rows-repeated="1048572"><table:table-cell table:number-columns-repeated="16384"/></table:table-row>
            </table:table></office:spreadsheet></office:body></office:document-content>
            """;
        var sheet = Read(Package(content))["T"];
        Require(sheet.Cells.Count(cell => cell.Value is not null) == 4 && sheet.Cell("A1").Value is 1.0, "values: " + sheet.Cells.Count());
        Require(sheet.Cell("A2").Value is "a b c  d\nx" && sheet.Cell("A4").Value is "a b c  d\nx", "whitespace and repeated rows: '" + sheet.Cell("A2").Value + "'");
        Require(!sheet.Cells.Any(cell => cell.Column > 1), "a styled cell repeated to the sheet's end is not expanded: " + sheet.Cells.Count());

        try
        {
            new OdsWorkbookReader().Read(new MemoryStream([1, 2, 3]));
            throw new InvalidOperationException("garbage was read");
        }
        catch (DocumentValidationException)
        {
        }
    }

    /// <summary>An ODS package of this <c>content.xml</c>.</summary>
    private static byte[] Package(string content)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("mimetype").Open()))
            {
                writer.Write("application/vnd.oasis.opendocument.spreadsheet");
            }

            using (var writer = new StreamWriter(zip.CreateEntry("content.xml").Open()))
            {
                writer.Write(content);
            }
        }

        return buffer.ToArray();
    }

    /// <summary>An ODS package with one table "T" of these rows (and columns) and these automatic styles.</summary>
    private static byte[] Sheet(string rows, string styles = "")
        => Package($"""
            <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0" xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0" xmlns:style="urn:oasis:names:tc:opendocument:xmlns:style:1.0" xmlns:number="urn:oasis:names:tc:opendocument:xmlns:datastyle:1.0" xmlns:of="urn:oasis:names:tc:opendocument:xmlns:of:1.2">
            <office:automatic-styles>{styles}</office:automatic-styles>
            <office:body><office:spreadsheet><table:table table:name="T">{rows}</table:table></office:spreadsheet></office:body></office:document-content>
            """);

    /// <summary>Small hostile files (audit 6, R1–R4) are refused or read within bounds, quickly and with little memory.</summary>
    private static void ResistsHostileFiles()
    {
        void Refused(byte[] file, string what)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                Read(file);
                throw new InvalidOperationException($"{what}: was read");
            }
            catch (DocumentValidationException)
            {
            }

            Require(watch.Elapsed < TimeSpan.FromSeconds(5), $"{what}: took {watch.Elapsed}");
        }

        Workbook Bounded(byte[] file, string what)
        {
            var watch = Stopwatch.StartNew();
            var read = Read(file);
            Require(watch.Elapsed < TimeSpan.FromSeconds(5), $"{what}: took {watch.Elapsed}");
            return read;
        }

        // R1: a content row repeated to the sheet's end, each with a value repeated to the last column (1.7e10 cells).
        Refused(Sheet("""<table:table-row table:number-rows-repeated="1048576"><table:table-cell office:value-type="float" office:value="1" table:number-columns-repeated="16384"/></table:table-row>"""), "repeated rows and cells");
        // A formatted column A, as LibreOffice writes it: one row with a styled cell repeated to the sheet's end. Such rows
        // are not expanded into cells (as a styled cell repeated to the last column is not), so the budget does not refuse it.
        var column = Bounded(Sheet("""
            <table:table-row><table:table-cell office:value-type="float" office:value="1"/></table:table-row>
            <table:table-row table:number-rows-repeated="1048575"><table:table-cell table:style-name="ce1"/><table:table-cell table:number-columns-repeated="16383"/></table:table-row>
            """, """<style:style style:name="ce1" style:family="table-cell"><style:table-cell-properties xmlns:fo="urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0" fo:background-color="#ff0000"/></style:style>"""),
            "a formatted column")["T"];
        Require(column.Cell("A1").Value is 1.0 && column.Cells.Count() == 1, $"a styled row repeated to the sheet's end is not expanded: {column.Cells.Count()} cells");
        // R1: repeat counts that would overflow the row and column counters do not wrap around to row 1.
        var wrapped = Bounded(Sheet("""
            <table:table-column table:number-columns-repeated="2147483647"/><table:table-column table:number-columns-repeated="2147483647"/>
            <table:table-row><table:table-cell office:value-type="string"><text:p>first</text:p></table:table-cell></table:table-row>
            <table:table-row table:number-rows-repeated="2147483647"><table:table-cell/></table:table-row>
            <table:table-row table:number-rows-repeated="2147483647"><table:table-cell/></table:table-row>
            <table:table-row><table:table-cell office:value-type="string"><text:p>OVERWRITTEN</text:p></table:table-cell></table:table-row>
            """), "overflowing repeat counts")["T"];
        Require(wrapped.Cell("A1").Value is "first" && wrapped.Cells.Count() == 1, $"the row counter does not wrap: {wrapped.Cell("A1").Value}");
        // R2: a digit count of a billion in a number style.
        var digits = Bounded(Sheet("""<table:table-row><table:table-cell table:style-name="ce1" office:value-type="float" office:value="1"/></table:table-row>""",
            """<number:number-style style:name="N1"><number:number number:min-integer-digits="1000000000" number:decimal-places="1000000000" number:grouping="true"/></number:number-style><style:style style:name="ce1" style:family="table-cell" style:data-style-name="N1"/>"""),
            "a billion digits")["T"];
        Require(digits.Cell("A1").Style.NumberFormat is { Length: < 200 }, $"digit counts are bounded: {digits.Cell("A1").Style.NumberFormat?.Length}");
        // R3: spaces of 400 × 10 million characters in one cell.
        Refused(Sheet("<table:table-row><table:table-cell office:value-type=\"string\"><text:p>" + string.Concat(Enumerable.Repeat("""<text:s text:c="10000000"/>""", 400)) + "</text:p></table:table-cell></table:table-row>"), "4 billion spaces");
        // Audit 6, nits: NaN and infinities drop the value, not the file (as for XLSX); lengths that overflow are no lengths.
        var odd = Bounded(Sheet("""
            <table:table-column table:style-name="co1"/>
            <table:table-row><table:table-cell office:value-type="float" office:value="NaN"/><table:table-cell office:value-type="float" office:value="1e999"/><table:table-cell office:value-type="float" office:value="2"/></table:table-row>
            """, """<style:style style:name="co1" style:family="table-column"><style:table-column-properties style:column-width="1e308cm"/></style:style>"""),
            "odd numbers")["T"];
        Require(odd.Cell("A1").Value is null && odd.Cell("B1").Value is null && odd.Cell("C1").Value is 2.0, "NaN and infinity are no values, the others stay");
        Require(!odd.ColumnWidths.TryGetValue(1, out var oddWidth) || (double.IsFinite(oddWidth) && oddWidth <= 255), $"an overflowing width is no width: {oddWidth}");

        // R4: a formula with 200 000 _xlfn. prefixes.
        var prefixes = Bounded(Sheet("<table:table-row><table:table-cell table:formula=\"of:=" + string.Concat(Enumerable.Repeat("_xlfn.", 200_000)) + "SUM(1)\" office:value-type=\"float\" office:value=\"1\"/></table:table-row>"), "200 000 prefixes")["T"];
        Require(prefixes.Cell("A1").Formula == "SUM(1)", $"prefixes: {prefixes.Cell("A1").Formula?[..Math.Min(40, prefixes.Cell("A1").Formula!.Length)]}");
    }

    /// <summary>Audit 6, W1–W3: geometry is checked as for XLSX, one image may be placed twice, large merges stay small.</summary>
    private static void WritesEdgeCases()
    {
        void Valid(byte[] bytes, string what)
        {
            var report = new DocumentValidator().Validate(new MemoryStream(bytes));
            Require(report.IsValid, $"{what}: " + string.Join("; ", report.Issues.Take(3)));
        }

        // W1: widths and heights outside what Excel and LibreOffice accept are refused, as by the XLSX writer.
        foreach (var (what, change) in new (string, Action<Worksheet>)[]
        {
            ("width -3", sheet => sheet.ColumnWidths[1] = -3), ("width NaN", sheet => sheet.ColumnWidths[1] = double.NaN),
            ("width 256", sheet => sheet.ColumnWidths[1] = 256), ("column 0", sheet => sheet.ColumnWidths[0] = 10),
            ("column 16385", sheet => sheet.ColumnWidths[16385] = 10), ("height -5", sheet => sheet.RowHeights[1] = -5),
            ("height NaN", sheet => sheet.RowHeights[1] = double.NaN), ("height 410", sheet => sheet.RowHeights[1] = 410),
            ("row 0", sheet => sheet.RowHeights[0] = 10), ("row 1048577", sheet => sheet.RowHeights[1_048_577] = 10),
        })
        {
            var workbook = new Workbook();
            change(workbook.AddWorksheet("S"));
            try
            {
                Write(workbook);
                throw new InvalidOperationException($"{what} was written");
            }
            catch (DocumentValidationException)
            {
            }
        }

        // W1: a height of 0 hides the row, as in Excel; ODF needs a positive height, so the row is collapsed.
        var hidden = new Workbook();
        var hiddenSheet = hidden.AddWorksheet("S");
        hiddenSheet.Cell("A1").Value = 1d;
        hiddenSheet.Cell("A3").Value = 3d;
        hiddenSheet.RowHeights[2] = 0;
        hiddenSheet.ColumnWidths[2] = 0;
        var hiddenBytes = Write(hidden).Bytes;
        Valid(hiddenBytes, "a hidden row");
        Require(Read(hiddenBytes)["S"].RowHeights.TryGetValue(2, out var hiddenHeight) && hiddenHeight == 0, "a hidden row reads back with height 0");

        // Audit 6, nit: a font name with an apostrophe stays one CSS string.
        var apostrophe = new Workbook();
        apostrophe.AddWorksheet("S").Cell("A1").Style = new CellStyle { Font = new CellFont { Name = "Jane's Hand" } };
        apostrophe["S"].Cell("A1").Value = "x";
        var apostropheBytes = Write(apostrophe).Bytes;
        Valid(apostropheBytes, "a font name with an apostrophe");
        Require(Part(apostropheBytes, "content.xml").ToString().Contains("svg:font-family=\"&quot;Jane's Hand&quot;\"", StringComparison.Ordinal)
            && Read(apostropheBytes)["S"].Cell("A1").Style.Font.Name == "Jane's Hand", "the font name reads back: " + Read(apostropheBytes)["S"].Cell("A1").Style.Font.Name);

        // W2: the same image object on two sheets and twice on one sheet.
        var logo = new WorksheetImage(Png, 2, 2);
        var shared = new Workbook();
        shared.AddWorksheet("A").Images.Add(logo);
        var second = shared.AddWorksheet("B");
        second.Images.Add(logo);
        second.Images.Add(logo);
        var sharedBytes = Write(shared).Bytes;
        Valid(sharedBytes, "one image object placed three times");
        using (var zip = new ZipArchive(new MemoryStream(sharedBytes)))
        {
            Require(zip.Entries.Count(entry => entry.FullName.StartsWith("Pictures/", StringComparison.Ordinal)) == 1, "the picture is stored once");
        }

        var names = Part(sharedBytes, "content.xml").Descendants(XName.Get("frame", "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0"))
            .Select(frame => (string?)frame.Attribute(XName.Get("name", "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0"))).ToList();
        Require(names.Count == 3 && names.Distinct().Count() == 3, "three frames with their own names: " + string.Join(", ", names));
        Require(Read(sharedBytes)["B"].Images.Count == 2, "both placements read back");

        // W3: merges up to the whole sheet are written as repeated covered cells and rows.
        foreach (var area in new[] { "A1:XFD2000", "A1:XFD1048576", "B2:C3" })
        {
            var merged = new Workbook();
            var sheet = merged.AddWorksheet("M");
            sheet.Cell("A1").Value = "top";
            sheet.Cell("D5").Value = 5d;
            sheet.Merge(area);
            var watch = Stopwatch.StartNew();
            var bytes = Write(merged).Bytes;
            Require(watch.Elapsed < TimeSpan.FromSeconds(2) && bytes.Length < 20_000, $"{area}: {watch.Elapsed}, {bytes.Length} bytes");
            Valid(bytes, area);
            var back = Read(bytes)["M"];
            Require(back.MergedRanges.Single().ToString() == area && back.Cell("A1").Value is "top", $"{area} reads back: {string.Join(", ", back.MergedRanges)}");
        }
    }

    /// <summary>LibreOffice saves the XLSX of the sample as ODS in its own way; the reader gets the same workbook back.</summary>
    private static void ReadsLibreOfficeFiles(string soffice, string work)
    {
        var workbook = Everything();
        var source = Path.Combine(work, "everything.xlsx");
        using (var file = File.Create(source))
        {
            new XlsxWorkbookWriter().WriteAsync(workbook, file).GetAwaiter().GetResult();
        }

        using (var process = Process.Start(new ProcessStartInfo(soffice, ["--headless", $"-env:UserInstallation=file://{work}/profile", "--convert-to", "ods", "--outdir", work, source])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!)
        {
            process.WaitForExit(120_000);
        }

        var read = Read(File.ReadAllBytes(Path.Combine(work, "everything.ods")));
        var second = read["Second"];
        for (var index = 0; index < Formulas.Length; index++)
        {
            var cell = second.Cell(Formulas[index].Reference);
            Require(cell.Formula is not null && Equals(cell.Value, FormulaValues[index]), $"LibreOffice's ODS: {Formulas[index].Formula} reads as {cell.Formula} = {cell.Value}");
        }

        var costs = read["Costs 2026"];
        Require(costs.Cell("B1").Value?.ToString() == "  two  spaces\tand a tab" && costs.Cell("C1").Value?.ToString() == "line 1\nline 2"
            && costs.Cell("E2").Value is RichText rich && rich.Runs.Count == 2 && rich.Runs[1].Font?.Bold == true, "LibreOffice's texts: " + costs.Cell("B1").Value);
        Require(costs.Cell("A1").Style.Fill == Color.FromHex("DDEEFF") && costs.Cell("A1").Style.Font.Bold && costs.MergedRanges.Any(range => range.ToString() == "A5:C5")
            && Math.Abs(costs.ColumnWidths[1] - 20) < 0.5 && Math.Abs(costs.RowHeights[1] - 30) < 0.5, $"LibreOffice's styles and geometry: widths {string.Join(",", costs.ColumnWidths.Take(3))}");
        var german = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
        var formats = read["Formats"];
        var mismatches = new List<string>();
        for (var row = 0; row < FormatCodes.Length; row++)
        {
            var original = workbook["Formats"].Cell(row + 1, 1);
            var cell = formats.Cell(row + 1, 1);
            if (original.GetFormattedText(german) != cell.GetFormattedText(german))
            {
                mismatches.Add($"{FormatCodes[row]} reads as {cell.Style.NumberFormat}: '{cell.GetFormattedText(german)}', expected '{original.GetFormattedText(german)}'");
            }
        }

        Require(mismatches.Count == 0, "LibreOffice's number formats:\n" + string.Join("\n", mismatches));
        var page = read["My Sheet"];
        Require(page.Images.Count == 2 && page.Images[0].AlternativeText == "Logo" && page.PageSetup.Orientation == PageOrientation.Landscape
            && page.PageSetup.PrintArea == "A1:D20" && page.PageSetup.RepeatRows == (2, 3) && page.PageSetup.FitToPagesWide == 1,
            $"LibreOffice's images and page: {page.Images.Count} {page.PageSetup}");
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
            ShowsFormatsAsLibreOfficeReadsThem(soffice, work.FullName);
            KeepsImagesAndPageSetupInLibreOffice(soffice, work.FullName);
            ReadsLibreOfficeFiles(soffice, work.FullName);
            for (var index = 0; index < Formulas.Length; index++)
            {
                var cell = back["Second"].Cell(Formulas[index].Reference);
                Require(cell.Formula is not null && Equals(cell.Value, FormulaValues[index]),
                    $"LibreOffice calculates {Formulas[index].Formula}: {cell.Value} ({cell.Formula}), expected {FormulaValues[index]}");
            }
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }
}
