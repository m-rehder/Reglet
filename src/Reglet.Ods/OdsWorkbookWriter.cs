using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Reglet;

/// <summary>
/// Writes a <see cref="Workbook"/> as ODS (OpenDocument Spreadsheet, LibreOffice Calc; ADR-0047): sheets, text, rich
/// text, numbers, dates, booleans, formulas (translated to OpenFormula without cached values; LibreOffice calculates
/// them on load), cell styles (font, fill, borders, alignment, wrap, indent), merged ranges, column widths and row
/// heights, number formats as ODF data styles, images anchored at cells, and the page setup (paper, orientation, margins,
/// fit to pages, print area, repeated rows).
/// </summary>
public sealed class OdsWorkbookWriter
{
    internal const string Office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
    internal const string Style = "urn:oasis:names:tc:opendocument:xmlns:style:1.0";
    internal const string Text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
    internal const string Table = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
    internal const string Fo = "urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0";
    internal const string Svg = "urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0";
    internal const string Number = "urn:oasis:names:tc:opendocument:xmlns:datastyle:1.0";

    internal const string Draw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
    internal const string XLink = "http://www.w3.org/1999/xlink";

    /// <summary>OpenFormula; without this declaration LibreOffice does not read <c>of:=</c> and every formula is Err:510.</summary>
    internal const string OpenFormula = "urn:oasis:names:tc:opendocument:xmlns:of:1.2";

    /// <summary>The workbook's default font, as for XLSX (LibreOffice shows Carlito where Calibri is missing).</summary>
    private const string DefaultFont = "Calibri";
    private const double DefaultFontSize = 11;

    /// <summary>One indent step of Excel: three digit widths of the default font (7 px each at 96 dpi).</summary>
    private const double IndentPoints = 3 * 7 * 0.75;

    /// <summary>Writes the workbook to the stream.</summary>
    /// <param name="workbook">The workbook; it needs at least one sheet.</param>
    /// <param name="output">The target stream; it stays open.</param>
    /// <param name="options">Writer options; null uses <see cref="OdsWriteOptions.Default"/>.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="DocumentValidationException">The workbook has no sheet, or a sheet name is invalid or used twice.</exception>
    public Task<WriteResult> WriteAsync(
        Workbook workbook,
        Stream output,
        OdsWriteOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workbook);
        ArgumentNullException.ThrowIfNull(output);
        cancellationToken.ThrowIfCancellationRequested();
        if (workbook.Worksheets.Count == 0)
        {
            throw new DocumentValidationException("ODS: a workbook needs at least one sheet.");
        }

        // The same names as for XLSX: LibreOffice refuses the same characters, and a workbook stays writable as both.
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sheet in workbook.Worksheets)
        {
            if (!Workbook.IsValidSheetName(sheet.Name) || !names.Add(sheet.Name))
            {
                throw new DocumentValidationException($"ODS: '{sheet.Name}' is not a valid or unique sheet name.");
            }
        }

        var effective = options ?? OdsWriteOptions.Default;
        var warnings = new List<WriteWarning>();
        var handler = new UnsupportedFeatureHandler(effective.UnsupportedContent, warnings);
        return WriterOutput.Write(
            output,
            stream =>
            {
                var styles = Styles.Collect(workbook, handler, warnings);
                using var package = new OdsPackageWriter(stream, effective.InvalidXmlCharacters);
                package.AddXmlPart("styles.xml", writer => WriteStyles(writer, styles));
                package.AddXmlPart("content.xml", writer => WriteContent(writer, workbook, styles, cancellationToken));
                foreach (var (image, path) in styles.Images)
                {
                    package.AddBinaryPart(path, image.Info.MediaType == ImageMediaType.Png ? "image/png" : "image/jpeg", image.Data.Span);
                }

                return null;
            },
            warnings,
            effective,
            cancellationToken);
    }

    private static void WriteStyles(XmlWriter writer, Styles styles)
    {
        writer.WriteStartElement("office", "document-styles", Office);
        Namespaces(writer);
        writer.WriteAttributeString("office", "version", Office, "1.3");
        writer.WriteStartElement("office", "font-face-decls", Office);
        FontFace(writer, DefaultFont);
        writer.WriteEndElement();
        writer.WriteStartElement("office", "styles", Office);
        writer.WriteStartElement("style", "default-style", Style);
        writer.WriteAttributeString("style", "family", Style, "table-cell");
        writer.WriteStartElement("style", "text-properties", Style);
        writer.WriteAttributeString("style", "font-name", Style, DefaultFont);
        writer.WriteAttributeString("fo", "font-size", Fo, Points(DefaultFontSize));
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteStartElement("style", "style", Style);
        writer.WriteAttributeString("style", "name", Style, "Default");
        writer.WriteAttributeString("style", "family", Style, "table-cell");
        writer.WriteEndElement();
        writer.WriteEndElement();
        styles.WritePageLayouts(writer);
        writer.WriteEndElement();
    }

    private static void WriteContent(XmlWriter writer, Workbook workbook, Styles styles, CancellationToken cancellationToken)
    {
        writer.WriteStartElement("office", "document-content", Office);
        Namespaces(writer);
        writer.WriteAttributeString("office", "version", Office, "1.3");
        writer.WriteStartElement("office", "font-face-decls", Office);
        foreach (var font in styles.Fonts)
        {
            FontFace(writer, font);
        }

        writer.WriteEndElement();
        styles.Write(writer);
        writer.WriteStartElement("office", "body", Office);
        writer.WriteStartElement("office", "spreadsheet", Office);
        foreach (var sheet in workbook.Worksheets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WriteSheet(writer, sheet, styles, cancellationToken);
        }

        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    private static void WriteSheet(XmlWriter writer, Worksheet sheet, Styles styles, CancellationToken cancellationToken)
    {
        writer.WriteStartElement("table", "table", Table);
        writer.WriteAttributeString("table", "name", Table, sheet.Name);
        writer.WriteAttributeString("table", "style-name", Table, styles.TableStyle(sheet));
        if (sheet.PageSetup.PrintArea is { } area)
        {
            // 'Sheet'.A1:'Sheet'.D20, as LibreOffice writes a print range.
            var quoted = "'" + sheet.Name.Replace("'", "''", StringComparison.Ordinal) + "'";
            writer.WriteAttributeString("table", "print-ranges", Table, string.Join(":", area.Split(':').Select(part => quoted + "." + part)));
        }

        var cells = sheet.Cells.ToDictionary(cell => (cell.Row, cell.Column));
        var lastColumnOfCells = new[] { 1, cells.Keys.Select(key => key.Column).DefaultIfEmpty(1).Max(), sheet.ColumnWidths.Keys.DefaultIfEmpty(1).Max(),
            sheet.MergedRanges.Select(range => range.Last.Column).DefaultIfEmpty(1).Max() }.Max();
        var images = sheet.Images.ToLookup(image => (image.Row, image.Column));
        var lastColumn = Math.Max(lastColumnOfCells, sheet.Images.Select(image => image.Column).DefaultIfEmpty(1).Max());
        var lastRow = new[] { 1, cells.Keys.Select(key => key.Row).DefaultIfEmpty(1).Max(), sheet.RowHeights.Keys.DefaultIfEmpty(1).Max(),
            sheet.MergedRanges.Select(range => range.Last.Row).DefaultIfEmpty(1).Max(), sheet.Images.Select(image => image.Row).DefaultIfEmpty(1).Max(),
            sheet.PageSetup.RepeatRows?.Last ?? 1 }.Max();

        // Columns: runs of equal width share one element.
        for (var column = 1; column <= lastColumn;)
        {
            var style = styles.ColumnStyle(sheet, column);
            var run = 1;
            while (column + run <= lastColumn && styles.ColumnStyle(sheet, column + run) == style)
            {
                run++;
            }

            writer.WriteStartElement("table", "table-column", Table);
            if (style is not null)
            {
                writer.WriteAttributeString("table", "style-name", Table, style);
            }

            Repeated(writer, "number-columns-repeated", run);
            writer.WriteEndElement();
            column += run;
        }

        var anchors = sheet.MergedRanges.ToDictionary(range => range.First);
        var byRow = cells.Values.ToLookup(cell => cell.Row);
        var anchorRows = anchors.Keys.ToLookup(position => position.Row);
        var imageRows = sheet.Images.ToLookup(image => image.Row);
        var contentRows = new HashSet<int>(cells.Keys.Select(key => key.Row).Concat(anchors.Keys.Select(position => position.Row))
            .Concat(sheet.Images.Select(image => image.Row)));

        // The merges that cover the current row, swept from top to bottom: a merge of the whole sheet is one covered cell
        // repeated across the row and one row repeated down the sheet, not 1.7e10 covered cells.
        var starting = sheet.MergedRanges.ToLookup(range => range.First.Row);
        var active = new List<CellRange>();

        // Repeated rows are wrapped in table:table-header-rows, so the rows before, inside and after are written apart.
        if (sheet.PageSetup.RepeatRows is { } repeat)
        {
            WriteRows(1, repeat.First - 1);
            writer.WriteStartElement("table", "table-header-rows", Table);
            WriteRows(repeat.First, repeat.Last);
            writer.WriteEndElement();
            WriteRows(repeat.Last + 1, lastRow);
        }
        else
        {
            WriteRows(1, lastRow);
        }

        writer.WriteEndElement();

        void WriteRows(int from, int to)
        {
            for (var row = from; row <= to;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                active.RemoveAll(range => range.Last.Row < row);
                active.AddRange(starting[row]);
                var rowStyle = styles.RowStyle(sheet, row);
                var isHidden = Styles.IsHidden(sheet, row);

                // Rows without content of their own, with the same height and under the same merges, are one element.
                var run = 1;
                if (!contentRows.Contains(row) && !starting.Contains(row))
                {
                    var lastOfActive = active.Count == 0 ? int.MaxValue : active.Min(range => range.Last.Row);
                    while (row + run <= to && row + run <= lastOfActive && !contentRows.Contains(row + run) && !starting.Contains(row + run)
                        && styles.RowStyle(sheet, row + run) == rowStyle && Styles.IsHidden(sheet, row + run) == isHidden)
                    {
                        run++;
                    }
                }

                RowStart(writer, rowStyle, run, isHidden);
                WriteRowCells(row);
                writer.WriteEndElement();
                row += run;
            }
        }

        void WriteRowCells(int row)
        {
            // The covered columns of the row (merges do not overlap), and the columns with a cell, a merge's anchor or an image.
            var covered = active
                .Select(range => (First: range.First.Row == row ? range.First.Column + 1 : range.First.Column, Last: range.Last.Column))
                .Where(span => span.First <= span.Last)
                .OrderBy(span => span.First)
                .ToList();
            var content = byRow[row].Select(cell => cell.Column)
                .Concat(anchorRows[row].Select(position => position.Column))
                .Concat(imageRows[row].Select(image => image.Column))
                .Distinct().Order().ToList();
            var next = 0;
            var span = 0;
            var empty = 0;
            for (var column = 1; column <= lastColumn;)
            {
                while (span < covered.Count && covered[span].Last < column)
                {
                    span++;
                }

                var isCovered = span < covered.Count && covered[span].First <= column;
                var nextContent = next < content.Count ? content[next] : int.MaxValue;
                if (nextContent == column)
                {
                    EmptyCells(writer, ref empty);
                    WriteOne(row, column, isCovered);
                    next++;
                    column++;
                }
                else if (isCovered)
                {
                    EmptyCells(writer, ref empty);
                    var end = Math.Min(covered[span].Last, nextContent - 1);
                    writer.WriteStartElement("table", "covered-table-cell", Table);
                    Repeated(writer, "number-columns-repeated", end - column + 1);
                    writer.WriteEndElement();
                    column = end + 1;
                }
                else
                {
                    var stop = Math.Min(Math.Min(nextContent, span < covered.Count ? covered[span].First : int.MaxValue), lastColumn + 1);
                    empty += stop - column;
                    column = stop;
                }
            }

            EmptyCells(writer, ref empty);
        }

        void WriteOne(int row, int column, bool isCovered)
        {
            var cell = cells.GetValueOrDefault((row, column));
            writer.WriteStartElement("table", isCovered ? "covered-table-cell" : "table-cell", Table);
            if (anchors.TryGetValue((row, column), out var merged))
            {
                Repeated(writer, "number-rows-spanned", merged.Last.Row - merged.First.Row + 1);
                Repeated(writer, "number-columns-spanned", merged.Last.Column - merged.First.Column + 1);
            }

            if (cell is not null)
            {
                WriteCell(writer, cell, styles);
            }

            foreach (var image in images[(row, column)])
            {
                WriteImage(writer, image, styles);
            }

            writer.WriteEndElement();
        }
    }

    /// <summary>An image whose top-left corner sits in its cell, as LibreOffice anchors one to a cell.</summary>
    private static void WriteImage(XmlWriter writer, WorksheetImage image, Styles styles)
    {
        var path = styles.ImagePath(image);
        var number = styles.NextFrame();
        writer.WriteStartElement("draw", "frame", Draw);
        writer.WriteAttributeString("draw", "z-index", Draw, (number - 1).ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("draw", "name", Draw, "Image " + number.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("svg", "width", Svg, Points((image.WidthPixels ?? image.Info.PixelWidth) * 0.75));
        writer.WriteAttributeString("svg", "height", Svg, Points((image.HeightPixels ?? image.Info.PixelHeight) * 0.75));
        writer.WriteAttributeString("svg", "x", Svg, "0pt");
        writer.WriteAttributeString("svg", "y", Svg, "0pt");
        writer.WriteStartElement("draw", "image", Draw);
        writer.WriteAttributeString("xlink", "href", XLink, path);
        writer.WriteAttributeString("xlink", "type", XLink, "simple");
        writer.WriteAttributeString("xlink", "show", XLink, "embed");
        writer.WriteAttributeString("xlink", "actuate", XLink, "onLoad");
        writer.WriteAttributeString("draw", "mime-type", Draw, image.Info.MediaType == ImageMediaType.Png ? "image/png" : "image/jpeg");
        writer.WriteStartElement("text", "p", Text);
        writer.WriteEndElement();
        writer.WriteEndElement();
        if (image.AlternativeText is { } alternative)
        {
            writer.WriteElementString("svg", "desc", Svg, alternative);
        }

        writer.WriteEndElement();
    }

    private static void RowStart(XmlWriter writer, string? style, int repeated, bool isHidden)
    {
        writer.WriteStartElement("table", "table-row", Table);
        if (style is not null)
        {
            writer.WriteAttributeString("table", "style-name", Table, style);
        }

        if (isHidden)
        {
            writer.WriteAttributeString("table", "visibility", Table, "collapse");
        }

        Repeated(writer, "number-rows-repeated", repeated);
    }

    private static void EmptyCells(XmlWriter writer, ref int count)
    {
        if (count == 0)
        {
            return;
        }

        writer.WriteStartElement("table", "table-cell", Table);
        Repeated(writer, "number-columns-repeated", count);
        writer.WriteEndElement();
        count = 0;
    }

    private static void Repeated(XmlWriter writer, string attribute, int count)
    {
        if (count > 1)
        {
            writer.WriteAttributeString("table", attribute, Table, count.ToString(CultureInfo.InvariantCulture));
        }
    }

    private static void WriteCell(XmlWriter writer, WorksheetCell cell, Styles styles)
    {
        if (styles.CellStyleName(cell) is { } style)
        {
            writer.WriteAttributeString("table", "style-name", Table, style);
        }

        if (styles.Formula(cell) is { } formula)
        {
            writer.WriteAttributeString("table", "formula", Table, formula);
        }
        else if (cell.Formula is { } untranslated)
        {
            // A formula the translator cannot read is shown as its text (reported when the styles were collected).
            writer.WriteAttributeString("office", "value-type", Office, "string");
            writer.WriteStartElement("text", "p", Text);
            WriteText(writer, "=" + untranslated, atStart: true);
            writer.WriteEndElement();
            return;
        }

        // A formula cell keeps the value a reader cached; LibreOffice calculates it again anyway.
        switch (cell.Value)
        {
            case null:
                break;
            case double number:
                writer.WriteAttributeString("office", "value-type", Office, "float");
                writer.WriteAttributeString("office", "value", Office, number.ToString("R", CultureInfo.InvariantCulture));
                break;
            case DateTime date:
                writer.WriteAttributeString("office", "value-type", Office, "date");
                writer.WriteAttributeString("office", "date-value", Office, DateValue(date));
                break;
            case bool flag:
                writer.WriteAttributeString("office", "value-type", Office, "boolean");
                writer.WriteAttributeString("office", "boolean-value", Office, flag ? "true" : "false");
                break;
            case string text:
                writer.WriteAttributeString("office", "value-type", Office, "string");
                foreach (var line in text.Split('\n'))
                {
                    writer.WriteStartElement("text", "p", Text);
                    WriteText(writer, line.TrimEnd('\r'), atStart: true);
                    writer.WriteEndElement();
                }

                break;
            case RichText rich:
                writer.WriteAttributeString("office", "value-type", Office, "string");
                WriteRichText(writer, rich, styles);
                break;
        }
    }

    /// <summary>A date as <c>office:date-value</c>: the day alone, or with the time when it has one.</summary>
    internal static string DateValue(DateTime date)
        => date.TimeOfDay == TimeSpan.Zero
            ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : date.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture).TrimEnd('.');

    private static void WriteRichText(XmlWriter writer, RichText rich, Styles styles)
    {
        // Each line of the cell is its own paragraph; a run that holds a line break continues in the next one.
        writer.WriteStartElement("text", "p", Text);
        var atStart = true;
        foreach (var run in rich.Runs)
        {
            var parts = run.Text.Split('\n');
            for (var index = 0; index < parts.Length; index++)
            {
                if (index > 0)
                {
                    writer.WriteEndElement();
                    writer.WriteStartElement("text", "p", Text);
                    atStart = true;
                }

                var part = parts[index].TrimEnd('\r');
                if (part.Length == 0)
                {
                    continue;
                }

                var style = styles.TextStyle(run.Font);
                if (style is not null)
                {
                    writer.WriteStartElement("text", "span", Text);
                    writer.WriteAttributeString("text", "style-name", Text, style);
                }

                WriteText(writer, part, atStart);
                atStart = false;
                if (style is not null)
                {
                    writer.WriteEndElement();
                }
            }
        }

        writer.WriteEndElement();
    }

    /// <summary>
    /// Text with ODF's white-space rules: a space at the start of a paragraph and every space after another one are
    /// <c>text:s</c>, a tab is <c>text:tab</c>; otherwise a reader collapses them.
    /// </summary>
    private static void WriteText(XmlWriter writer, string text, bool atStart)
    {
        var start = 0;
        var previousSpace = atStart;
        for (var index = 0; index < text.Length; index++)
        {
            var c = text[index];
            if (c == '\t' || (c == ' ' && previousSpace))
            {
                writer.WriteString(text[start..index]);
                if (c == '\t')
                {
                    writer.WriteStartElement("text", "tab", Text);
                    writer.WriteEndElement();
                    start = index + 1;
                    previousSpace = false;
                    continue;
                }

                var end = index;
                while (end < text.Length && text[end] == ' ')
                {
                    end++;
                }

                writer.WriteStartElement("text", "s", Text);
                Repeated(writer, end - index, "c");
                writer.WriteEndElement();
                start = end;
                index = end - 1;
                previousSpace = true;
                continue;
            }

            previousSpace = c == ' ';
        }

        writer.WriteString(text[start..]);

        static void Repeated(XmlWriter writer, int count, string attribute)
        {
            if (count > 1)
            {
                writer.WriteAttributeString("text", attribute, Text, count.ToString(CultureInfo.InvariantCulture));
            }
        }
    }

    private static void Namespaces(XmlWriter writer)
    {
        writer.WriteAttributeString("xmlns", "style", null, Style);
        writer.WriteAttributeString("xmlns", "text", null, Text);
        writer.WriteAttributeString("xmlns", "table", null, Table);
        writer.WriteAttributeString("xmlns", "fo", null, Fo);
        writer.WriteAttributeString("xmlns", "svg", null, Svg);
        writer.WriteAttributeString("xmlns", "number", null, Number);
        writer.WriteAttributeString("xmlns", "of", null, OpenFormula);
        writer.WriteAttributeString("xmlns", "draw", null, Draw);
        writer.WriteAttributeString("xmlns", "xlink", null, XLink);
    }

    private static void FontFace(XmlWriter writer, string name)
    {
        writer.WriteStartElement("style", "font-face", Style);
        writer.WriteAttributeString("style", "name", Style, name);
        // A CSS font family: quoted when it has a space; in double quotes when it has an apostrophe.
        writer.WriteAttributeString("svg", "font-family", Svg, name.Contains('\'', StringComparison.Ordinal) ? $"\"{name}\""
            : name.Contains(' ', StringComparison.Ordinal) ? $"'{name}'" : name);
        writer.WriteEndElement();
    }

    /// <summary>
    /// A column width as LibreOffice reads Excel's: the stored width (digits plus Excel's 5 px padding, in 1/256, as the
    /// XLSX writer stores it, ADR-0046) times 5.55 pt. Measured on LibreOffice 26.8 (20 → 4.055 cm, 8.43 → 1.79 cm,
    /// 50 → 9.929 cm), so a workbook shows the same as XLSX and as ODS there, and LibreOffice saves it back as 20.
    /// </summary>
    /// <summary>Image data compared by its bytes.</summary>
    private sealed class PictureData : IEqualityComparer<ReadOnlyMemory<byte>>
    {
        public static readonly PictureData Instance = new();

        public bool Equals(ReadOnlyMemory<byte> x, ReadOnlyMemory<byte> y) => x.Span.SequenceEqual(y.Span);

        public int GetHashCode(ReadOnlyMemory<byte> obj)
        {
            var hash = new HashCode();
            hash.AddBytes(obj.Span);
            return hash.ToHashCode();
        }
    }

    internal static double ColumnWidthPoints(double displayed)
        => Math.Min(255, Math.Truncate(((displayed * 7) + 5) / 7 * 256) / 256) * 5.55;

    internal static string Points(double points) => points.ToString("0.###", CultureInfo.InvariantCulture) + "pt";

    internal static string Hex(Color color) => $"#{color.Red:x2}{color.Green:x2}{color.Blue:x2}";

    /// <summary>
    /// The automatic styles of a workbook, collected before the content is written: cell styles, text styles of rich
    /// text runs, column and row styles, and the data styles of dates and booleans.
    /// </summary>
    private sealed class Styles
    {
        private readonly Dictionary<(CellStyle Style, string? Data), string> _cells = [];
        private readonly Dictionary<CellFont, string> _texts = [];
        private readonly Dictionary<double, string> _columns = [];
        private readonly Dictionary<double, string> _rows = [];
        private readonly SortedSet<string> _fonts = new(StringComparer.Ordinal) { DefaultFont };
        private readonly Dictionary<string, string?> _dataNames = new(StringComparer.Ordinal);
        private readonly List<XElement> _dataStyles = [];
        private UnsupportedFeatureHandler? _handler;
        private readonly Dictionary<WorksheetCell, string> _formulas = [];
        // One picture per distinct image data (a logo placed on every sheet is stored once), in the order first placed.
        private readonly Dictionary<ReadOnlyMemory<byte>, string> _pictures = new(PictureData.Instance);
        private readonly List<(WorksheetImage Image, string Path)> _pictureOrder = [];
        private int _frames;
        private readonly List<SheetPageSetup> _pages = [];
        private readonly Dictionary<Worksheet, string> _tables = [];

        public IEnumerable<(WorksheetImage Image, string Path)> Images => _pictureOrder;

        public string ImagePath(WorksheetImage image) => _pictures[image.Data];

        /// <summary>The number of the next frame written, for its unique name and z-index.</summary>
        public int NextFrame() => ++_frames;

        public string TableStyle(Worksheet sheet) => _tables[sheet];

        /// <summary>A page layout and a master page per distinct page setup (in styles.xml).</summary>
        public void WritePageLayouts(XmlWriter writer)
        {
            writer.WriteStartElement("office", "automatic-styles", Office);
            for (var index = 0; index < _pages.Count; index++)
            {
                var page = _pages[index];
                var (width, height) = page.PaperSize == SheetPaperSize.Letter ? (612.0, 792.0) : (Length.FromMillimeters(210).Points, Length.FromMillimeters(297).Points);
                if (page.Orientation == PageOrientation.Landscape)
                {
                    (width, height) = (height, width);
                }

                writer.WriteStartElement("style", "page-layout", Style);
                writer.WriteAttributeString("style", "name", Style, "pm" + (index + 1).ToString(CultureInfo.InvariantCulture));
                writer.WriteStartElement("style", "page-layout-properties", Style);
                writer.WriteAttributeString("fo", "page-width", Fo, Points(width));
                writer.WriteAttributeString("fo", "page-height", Fo, Points(height));
                writer.WriteAttributeString("style", "print-orientation", Style, page.Orientation == PageOrientation.Landscape ? "landscape" : "portrait");
                writer.WriteAttributeString("fo", "margin-top", Fo, Points(page.Margins.Top.Points));
                writer.WriteAttributeString("fo", "margin-bottom", Fo, Points(page.Margins.Bottom.Points));
                writer.WriteAttributeString("fo", "margin-left", Fo, Points(page.Margins.Left.Points));
                writer.WriteAttributeString("fo", "margin-right", Fo, Points(page.Margins.Right.Points));
                if (page.FitToPagesWide is not null || page.FitToPagesTall is not null)
                {
                    // Fit to N × M pages, as for XLSX: a missing count is 1, a 0 means as many as needed (left out).
                    var wide = page.FitToPagesWide ?? 1;
                    var tall = page.FitToPagesTall ?? 1;
                    if (wide > 0)
                    {
                        writer.WriteAttributeString("style", "scale-to-X", Style, wide.ToString(CultureInfo.InvariantCulture));
                    }

                    if (tall > 0)
                    {
                        writer.WriteAttributeString("style", "scale-to-Y", Style, tall.ToString(CultureInfo.InvariantCulture));
                    }
                }

                writer.WriteEndElement();
                writer.WriteEndElement();
            }

            writer.WriteEndElement();
            writer.WriteStartElement("office", "master-styles", Office);
            for (var index = 0; index < _pages.Count; index++)
            {
                writer.WriteStartElement("style", "master-page", Style);
                writer.WriteAttributeString("style", "name", Style, "PageStyle" + (index + 1).ToString(CultureInfo.InvariantCulture));
                writer.WriteAttributeString("style", "page-layout-name", Style, "pm" + (index + 1).ToString(CultureInfo.InvariantCulture));

                // Without these LibreOffice Calc gives the page its default header and footer, and Excel's margins (to the
                // cells) grow by their height.
                writer.WriteStartElement("style", "header", Style);
                writer.WriteAttributeString("style", "display", Style, "false");
                writer.WriteEndElement();
                writer.WriteStartElement("style", "footer", Style);
                writer.WriteAttributeString("style", "display", Style, "false");
                writer.WriteEndElement();
                writer.WriteEndElement();
            }

            writer.WriteEndElement();
        }

        public IEnumerable<string> Fonts => _fonts;

        public static Styles Collect(Workbook workbook, UnsupportedFeatureHandler handler, List<WriteWarning> warnings)
        {
            var styles = new Styles { _handler = handler };
            foreach (var sheet in workbook.Worksheets)
            {
                foreach (var cell in sheet.Cells)
                {
                    styles.CellStyleName(cell);
                    if (cell.Value is RichText rich)
                    {
                        foreach (var run in rich.Runs)
                        {
                            styles.TextStyle(run.Font);
                        }
                    }
                }

                // The same limits as for XLSX, so that a workbook is writable as both.
                foreach (var (column, width) in sheet.ColumnWidths)
                {
                    if (column is < 1 or > CellReference.MaxColumn || !double.IsFinite(width) || width is < 0 or > 255)
                    {
                        throw new DocumentValidationException($"ODS: column {column} of '{sheet.Name}' needs a width of 0–255 characters.");
                    }

                    styles.Register(styles._columns, width, "co");
                }

                foreach (var (row, height) in sheet.RowHeights)
                {
                    if (row is < 1 or > CellReference.MaxRow || !double.IsFinite(height) || height is < 0 or > 409)
                    {
                        throw new DocumentValidationException($"ODS: row {row} of '{sheet.Name}' needs a height of 0–409 points.");
                    }

                    // A height of 0 hides the row (as in Excel); ODF needs a positive height, so the row is collapsed instead.
                    if (height > 0)
                    {
                        styles.Register(styles._rows, height, "ro");
                    }
                }

                foreach (var cell in sheet.Cells.Where(cell => cell.Formula is not null))
                {
                    var (formula, problem) = OdsFormula.ToOpenFormula(cell.Formula!);
                    if (formula is not null)
                    {
                        styles._formulas.Add(cell, formula);
                    }
                    else
                    {
                        handler.Report($"ODS: the formula of '{sheet.Name}'!{cell.Reference} uses {problem}; it is written as text.");
                    }
                }

                foreach (var image in sheet.Images)
                {
                    if (!styles._pictures.ContainsKey(image.Data))
                    {
                        var number = styles._pictureOrder.Count + 1;
                        var extension = image.Info.MediaType == ImageMediaType.Png ? "png" : "jpeg";
                        var path = $"Pictures/image{number.ToString(CultureInfo.InvariantCulture)}.{extension}";
                        styles._pictures.Add(image.Data, path);
                        styles._pictureOrder.Add((image, path));
                    }
                }

                // Equal page setups (without print area and repeated rows, which belong to the table) share one layout.
                var page = sheet.PageSetup with { PrintArea = null, RepeatRows = null };
                var index = styles._pages.IndexOf(page);
                if (index < 0)
                {
                    styles._pages.Add(page);
                    index = styles._pages.Count - 1;
                }

                styles._tables.Add(sheet, "ta" + (index + 1).ToString(CultureInfo.InvariantCulture));

                // Each merge looks only at the rows with values inside it, not at every cell of the sheet.
                var valued = sheet.Cells.Where(cell => cell.Value is not null).ToLookup(cell => cell.Row);
                var valuedRows = valued.Select(group => group.Key).Order().ToArray();
                var hidden = new List<string>();
                foreach (var range in sheet.MergedRanges)
                {
                    var found = Array.BinarySearch(valuedRows, range.First.Row);
                    for (var at = found < 0 ? ~found : found; at < valuedRows.Length && valuedRows[at] <= range.Last.Row; at++)
                    {
                        hidden.AddRange(valued[valuedRows[at]]
                            .Where(cell => cell.Column >= range.First.Column && cell.Column <= range.Last.Column && (cell.Row, cell.Column) != range.First)
                            .Select(cell => cell.Reference));
                    }
                }
                if (hidden.Count > 0)
                {
                    warnings.Add(new WriteWarning($"ODS: in '{sheet.Name}' the cells {string.Join(", ", hidden)} lie inside a merged range; LibreOffice shows only its top-left cell."));
                }
            }

            return styles;
        }

        public string? Formula(WorksheetCell cell) => _formulas.GetValueOrDefault(cell);

        public string? ColumnStyle(Worksheet sheet, int column)
            => sheet.ColumnWidths.TryGetValue(column, out var width) ? _columns[width] : null;

        public string? RowStyle(Worksheet sheet, int row)
            => sheet.RowHeights.TryGetValue(row, out var height) && height > 0 ? _rows[height] : null;

        public static bool IsHidden(Worksheet sheet, int row) => sheet.RowHeights.TryGetValue(row, out var height) && height == 0;

        /// <summary>The automatic style of a cell; null when it has none (default style, a text or number value).</summary>
        public string? CellStyleName(WorksheetCell cell)
        {
            var data = DataStyle(cell.Style.NumberFormat, cell.Value);

            // An indented General cell is written left aligned, as Excel indents only left or right aligned text (ADR-0046).
            var style = cell.Style with { NumberFormat = null };
            if (style.Indent > 0 && style.HorizontalAlignment == CellHorizontalAlignment.General)
            {
                style = style with { HorizontalAlignment = CellHorizontalAlignment.Left };
            }

            if (style == CellStyle.Default && data is null)
            {
                return null;
            }

            if (!_cells.TryGetValue((style, data), out var name))
            {
                name = "ce" + (_cells.Count + 1).ToString(CultureInfo.InvariantCulture);
                _cells.Add((style, data), name);
                Font(style.Font);
            }

            return name;
        }

        /// <summary>
        /// The data style of a number format, or of a date or boolean without one; registered on first use. A format ODF
        /// cannot show is reported once and the value's default is used.
        /// </summary>
        private string? DataStyle(string? format, object? value)
        {
            var key = format is not null && !format.Equals("General", StringComparison.OrdinalIgnoreCase)
                ? "code:" + format
                : value switch
                {
                    DateTime date => date.TimeOfDay == TimeSpan.Zero ? "#date" : "#datetime",
                    bool => "#bool",
                    _ => null,
                };
            if (key is null)
            {
                return null;
            }

            if (_dataNames.TryGetValue(key, out var existing))
            {
                return existing ?? DataStyle(null, value);
            }

            var name = "N" + (_dataNames.Values.Count(entry => entry is not null) + 1).ToString(CultureInfo.InvariantCulture);
            List<XElement>? elements;
            switch (key)
            {
                case "#date" or "#datetime":
                    elements = [OdsNumberFormat.DefaultDate(name, withTime: key == "#datetime")];
                    break;
                case "#bool":
                    elements = [new XElement(XName.Get("boolean-style", Number), new XAttribute(XName.Get("name", Style), name), new XElement(XName.Get("boolean", Number)))];
                    break;
                default:
                    var (translated, problem) = OdsNumberFormat.ToDataStyles(format!, name);
                    elements = translated;
                    if (problem is not null)
                    {
                        _handler!.Report(elements is null
                            ? $"ODS: the number format \"{format}\" uses {problem}; the value is shown without it."
                            : $"ODS: the number format \"{format}\" uses {problem}, which is left out.");
                    }

                    break;
            }

            if (elements is null)
            {
                _dataNames.Add(key, null);
                return DataStyle(null, value);
            }

            _dataNames.Add(key, name);
            _dataStyles.AddRange(elements);
            return name;
        }

        public string? TextStyle(CellFont? font)
        {
            if (font is null || font == CellFont.Default)
            {
                return null;
            }

            if (!_texts.TryGetValue(font, out var name))
            {
                name = "T" + (_texts.Count + 1).ToString(CultureInfo.InvariantCulture);
                _texts.Add(font, name);
                Font(font);
            }

            return name;
        }

        private void Font(CellFont font)
        {
            if (font.Name is { Length: > 0 } family)
            {
                _fonts.Add(family);
            }
        }

        private void Register(Dictionary<double, string> table, double value, string prefix)
        {
            if (!table.ContainsKey(value))
            {
                table.Add(value, prefix + (table.Count + 1).ToString(CultureInfo.InvariantCulture));
            }
        }

        public void Write(XmlWriter writer)
        {
            writer.WriteStartElement("office", "automatic-styles", Office);
            WriteDataStyles(writer);
            for (var index = 0; index < _pages.Count; index++)
            {
                writer.WriteStartElement("style", "style", Style);
                writer.WriteAttributeString("style", "name", Style, "ta" + (index + 1).ToString(CultureInfo.InvariantCulture));
                writer.WriteAttributeString("style", "family", Style, "table");
                writer.WriteAttributeString("style", "master-page-name", Style, "PageStyle" + (index + 1).ToString(CultureInfo.InvariantCulture));
                writer.WriteStartElement("style", "table-properties", Style);
                writer.WriteAttributeString("table", "display", Table, "true");
                writer.WriteEndElement();
                writer.WriteEndElement();
            }

            foreach (var (width, name) in _columns)
            {
                writer.WriteStartElement("style", "style", Style);
                writer.WriteAttributeString("style", "name", Style, name);
                writer.WriteAttributeString("style", "family", Style, "table-column");
                writer.WriteStartElement("style", "table-column-properties", Style);

                writer.WriteAttributeString("style", "column-width", Style, Points(ColumnWidthPoints(width)));
                writer.WriteEndElement();
                writer.WriteEndElement();
            }

            foreach (var (height, name) in _rows)
            {
                writer.WriteStartElement("style", "style", Style);
                writer.WriteAttributeString("style", "name", Style, name);
                writer.WriteAttributeString("style", "family", Style, "table-row");
                writer.WriteStartElement("style", "table-row-properties", Style);
                writer.WriteAttributeString("style", "row-height", Style, Points(height));
                writer.WriteAttributeString("style", "use-optimal-row-height", Style, "false");
                writer.WriteEndElement();
                writer.WriteEndElement();
            }

            foreach (var ((style, data), name) in _cells)
            {
                WriteCellStyle(writer, name, style, data);
            }

            foreach (var (font, name) in _texts)
            {
                writer.WriteStartElement("style", "style", Style);
                writer.WriteAttributeString("style", "name", Style, name);
                writer.WriteAttributeString("style", "family", Style, "text");
                TextProperties(writer, font);
                writer.WriteEndElement();
            }

            writer.WriteEndElement();
        }

        private void WriteDataStyles(XmlWriter writer)
        {
            foreach (var style in _dataStyles)
            {
                WriteElement(writer, style);
            }
        }

        /// <summary>A data style element with the document's prefixes (number, style, fo), attributes in their order.</summary>
        private static void WriteElement(XmlWriter writer, XElement element)
        {
            writer.WriteStartElement(Prefix(element.Name.Namespace), element.Name.LocalName, element.Name.NamespaceName);
            foreach (var attribute in element.Attributes())
            {
                writer.WriteAttributeString(Prefix(attribute.Name.Namespace), attribute.Name.LocalName, attribute.Name.NamespaceName, attribute.Value);
            }

            foreach (var node in element.Nodes())
            {
                if (node is XElement child)
                {
                    WriteElement(writer, child);
                }
                else if (node is XText text)
                {
                    writer.WriteString(text.Value);
                }
            }

            writer.WriteEndElement();

            static string Prefix(XNamespace ns) => ns.NamespaceName switch
            {
                Number => "number",
                Fo => "fo",
                _ => "style",
            };
        }

        private static void WriteCellStyle(XmlWriter writer, string name, CellStyle style, string? data)
        {
            writer.WriteStartElement("style", "style", Style);
            writer.WriteAttributeString("style", "name", Style, name);
            writer.WriteAttributeString("style", "family", Style, "table-cell");
            writer.WriteAttributeString("style", "parent-style-name", Style, "Default");
            if (data is not null)
            {
                writer.WriteAttributeString("style", "data-style-name", Style, data);
            }

            writer.WriteStartElement("style", "table-cell-properties", Style);
            if (style.Fill is { } fill)
            {
                writer.WriteAttributeString("fo", "background-color", Fo, Hex(fill));
            }

            Border(writer, "border-top", style.Border.Top);
            Border(writer, "border-bottom", style.Border.Bottom);
            Border(writer, "border-left", style.Border.Left);
            Border(writer, "border-right", style.Border.Right);
            if (style.VerticalAlignment != CellVerticalAlignment.Bottom)
            {
                writer.WriteAttributeString("style", "vertical-align", Style, style.VerticalAlignment == CellVerticalAlignment.Top ? "top" : "middle");
            }

            if (style.WrapText)
            {
                writer.WriteAttributeString("fo", "wrap-option", Fo, "wrap");
            }

            if (style.HorizontalAlignment != CellHorizontalAlignment.General)
            {
                writer.WriteAttributeString("style", "text-align-source", Style, "fix");
            }

            writer.WriteEndElement();

            if (style.HorizontalAlignment != CellHorizontalAlignment.General || style.Indent > 0)
            {
                writer.WriteStartElement("style", "paragraph-properties", Style);
                if (style.HorizontalAlignment != CellHorizontalAlignment.General)
                {
                    writer.WriteAttributeString("fo", "text-align", Fo, style.HorizontalAlignment switch
                    {
                        CellHorizontalAlignment.Center => "center",
                        CellHorizontalAlignment.Right => "end",
                        _ => "start",
                    });
                }

                if (style.Indent > 0)
                {
                    writer.WriteAttributeString("fo", "margin-left", Fo, Points(style.Indent * IndentPoints));
                }

                writer.WriteEndElement();
            }

            if (style.Font != CellFont.Default)
            {
                TextProperties(writer, style.Font);
            }

            writer.WriteEndElement();
        }

        private static void Border(XmlWriter writer, string side, CellBorderLine? line)
        {
            if (line is null)
            {
                return;
            }

            var width = line.Style switch
            {
                CellBorderStyle.Medium => 1.75,
                CellBorderStyle.Thick => 2.5,
                _ => 0.75,
            };
            writer.WriteAttributeString("fo", side, Fo, $"{Points(width)} solid {Hex(line.Color ?? new Color(0, 0, 0))}");
        }

        private static void TextProperties(XmlWriter writer, CellFont font)
        {
            writer.WriteStartElement("style", "text-properties", Style);
            if (font.Name is { Length: > 0 } family)
            {
                writer.WriteAttributeString("style", "font-name", Style, family);
            }

            if (font.Size is { } size)
            {
                writer.WriteAttributeString("fo", "font-size", Fo, Points(size));
            }

            if (font.Bold)
            {
                writer.WriteAttributeString("fo", "font-weight", Fo, "bold");
            }

            if (font.Italic)
            {
                writer.WriteAttributeString("fo", "font-style", Fo, "italic");
            }

            if (font.Color is { } color)
            {
                writer.WriteAttributeString("fo", "color", Fo, Hex(color));
            }

            writer.WriteEndElement();
        }
    }
}
