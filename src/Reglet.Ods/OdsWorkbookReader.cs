using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Reglet;

/// <summary>
/// Reads an ODS workbook into a <see cref="Workbook"/> (ADR-0047 step 5), narrow on purpose as the XLSX reader: sheets,
/// cells with value, formula (translated back to Excel's syntax, with the cached value), number format and style, rich
/// text, merged ranges, column widths, row heights, images anchored at cells and the page setup with print area and
/// repeated rows. Charts, comments, conditional formats and the features ADR-0047 leaves out are not read.
/// </summary>
public sealed class OdsWorkbookReader
{
    private static readonly XNamespace Office = OdsWorkbookWriter.Office;
    private static readonly XNamespace StyleNs = OdsWorkbookWriter.Style;
    private static readonly XNamespace TextNs = OdsWorkbookWriter.Text;
    private static readonly XNamespace TableNs = OdsWorkbookWriter.Table;
    private static readonly XNamespace FoNs = OdsWorkbookWriter.Fo;
    private static readonly XNamespace SvgNs = OdsWorkbookWriter.Svg;
    private static readonly XNamespace NumberNs = OdsWorkbookWriter.Number;
    private static readonly XNamespace DrawNs = OdsWorkbookWriter.Draw;
    private static readonly XNamespace XLinkNs = OdsWorkbookWriter.XLink;

    /// <summary>The most merged ranges read per sheet, as for XLSX.</summary>
    private const int MaxMerges = 10_000;

    /// <summary>A repeated empty cell or row with only a style is expanded up to this count; LibreOffice repeats its last ones to the sheet's end.</summary>
    private const int MaxStyledRepeat = 1_000;

    /// <summary>
    /// The most cells one read creates as copies of repeated rows and cells (as <see cref="ResourceLimits.MaxTableCells"/>):
    /// a few bytes of <c>number-rows-repeated</c> and <c>number-columns-repeated</c> could otherwise ask for 1.7e10 cells.
    /// </summary>
    private const int MaxRepeatedCells = 1_000_000;

    /// <summary>The most merges one sheet tries (each is checked against the ones before it).</summary>
    private const int MaxMergeAttempts = 2 * MaxMerges;

    /// <summary>Reads a workbook from the stream; the stream stays open.</summary>
    /// <exception cref="DocumentValidationException">The stream is not a readable ODS package.</exception>
    public Workbook Read(Stream input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        return ReaderGuard.Run("ODS", () =>
        {
            var bytes = ReaderGuard.ReadAllBounded(input, "ODS");
            using var zip = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
            var content = Load(zip, "content.xml") ?? throw new DocumentValidationException("ODS: the package has no content.xml.");
            var stylesPart = Load(zip, "styles.xml");
            var styles = new Styles(stylesPart, content);
            var spreadsheet = content.Element(Office + "body")?.Element(Office + "spreadsheet")
                ?? throw new DocumentValidationException("ODS: the document is no spreadsheet.");

            var workbook = new Workbook();
            var read = new ReadState(zip, styles, new ReaderGuard.MediaBudget(), cancellationToken);
            foreach (var table in spreadsheet.Elements(TableNs + "table"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sheet = workbook.AddReadWorksheet((string?)table.Attribute(TableNs + "name") ?? string.Empty);
                read.MergeAttempts = 0;
                ReadSheet(sheet, table, read);
            }

            return workbook;
        });
    }

    private static XElement? Load(ZipArchive zip, string part)
    {
        if (zip.GetEntry(part) is not { } entry)
        {
            return null;
        }

        using var stream = ReaderGuard.OpenBounded(entry);
        return ReaderGuard.LoadXmlPreservingWhitespace(stream).Root;
    }

    /// <summary>What one read shares: the package, the styles, the budgets and the cancellation.</summary>
    private sealed class ReadState(ZipArchive zip, Styles styles, ReaderGuard.MediaBudget media, CancellationToken cancellation)
    {
        private int _repeatedCells;

        public ZipArchive Zip { get; } = zip;

        public Styles Styles { get; } = styles;

        public ReaderGuard.MediaBudget Media { get; } = media;

        public CancellationToken Cancellation { get; } = cancellation;

        public int MergeAttempts { get; set; }

        /// <summary>Charges one cell made as a copy of a repeated row or cell.</summary>
        public void Copy()
        {
            if (++_repeatedCells > MaxRepeatedCells)
            {
                throw new DocumentValidationException($"ODS: repeated rows and cells make more than {MaxRepeatedCells} cells.");
            }
        }
    }

    private static void ReadSheet(Worksheet sheet, XElement table, ReadState read)
    {
        var styles = read.Styles;
        var column = 1;
        // LibreOffice puts the style of a column's cells on the column when they share it.
        var columnStyles = new string?[CellReference.MaxColumn + 1];
        foreach (var definition in Descendants(table, TableNs + "table-column"))
        {
            var repeat = Repeat(definition, "number-columns-repeated");
            var cellStyle = (string?)definition.Attribute(TableNs + "default-cell-style-name");
            var width = styles.ColumnWidth((string?)definition.Attribute(TableNs + "style-name"));
            for (var index = 0; index < repeat && column + index <= CellReference.MaxColumn; index++)
            {
                columnStyles[column + index] = cellStyle;
                if (width is { } value && repeat < MaxStyledRepeat)
                {
                    sheet.ColumnWidths[column + index] = value;
                }
            }

            column += repeat;
            if (column > CellReference.MaxColumn)
            {
                break;
            }
        }

        var row = 1;
        int? headerFirst = null;
        var headerLast = 0;
        foreach (var rowElement in Descendants(table, TableNs + "table-row"))
        {
            if (row > CellReference.MaxRow)
            {
                break;
            }

            var repeat = Repeat(rowElement, "number-rows-repeated");
            if (rowElement.Parent?.Name == TableNs + "table-header-rows")
            {
                headerFirst ??= row;
                headerLast = row + repeat - 1;
            }

            // A collapsed (hidden) row is height 0, as Excel and the writer keep it.
            var height = (string?)rowElement.Attribute(TableNs + "visibility") == "collapse"
                ? 0
                : styles.RowHeight((string?)rowElement.Attribute(TableNs + "style-name"));
            var defaults = new Defaults(columnStyles, (string?)rowElement.Attribute(TableNs + "default-cell-style-name"));
            // A row whose cells carry only styles is expanded like such a cell: not when repeated to the sheet's end, as
            // LibreOffice writes a formatted column (one styled row repeated 1 048 575 times).
            var hasContent = rowElement.Elements().Any(cell => HasContent(cell, styles, withStyle: false))
                || (repeat <= MaxStyledRepeat && rowElement.Elements().Any(cell => HasContent(cell, styles, withStyle: true)));
            var copies = hasContent || height is not null ? Math.Min(repeat, hasContent ? CellReference.MaxRow : MaxStyledRepeat) : 0;
            for (var copy = 0; copy < copies && row + copy <= CellReference.MaxRow; copy++)
            {
                read.Cancellation.ThrowIfCancellationRequested();
                if (height is { } value)
                {
                    sheet.RowHeights[row + copy] = value;
                }

                if (hasContent)
                {
                    ReadRow(sheet, row + copy, rowElement, defaults, read, copy > 0);
                }
            }

            row += repeat;
        }

        if (headerFirst is { } first && headerLast >= first && headerLast <= CellReference.MaxRow)
        {
            sheet.PageSetup = sheet.PageSetup with { RepeatRows = (first, headerLast) };
        }

        var setup = styles.PageSetup((string?)table.Attribute(TableNs + "style-name"));
        if (PrintArea((string?)table.Attribute(TableNs + "print-ranges")) is { } area)
        {
            setup = setup with { PrintArea = area };
        }

        sheet.PageSetup = setup with { RepeatRows = sheet.PageSetup.RepeatRows };
    }

    /// <summary>The elements with this name below a table, also inside header rows, row groups and column groups.</summary>
    private static IEnumerable<XElement> Descendants(XElement table, XName name)
        => table.Descendants(name).Where(element => element.Ancestors(TableNs + "table").FirstOrDefault() == table);

    /// <summary>A repeat or span count, at most the sheet's rows, so that adding it to a row or column cannot overflow.</summary>
    private static int Repeat(XElement element, string attribute)
        => int.TryParse((string?)element.Attribute(TableNs + attribute), NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count > 0
            ? Math.Min(count, CellReference.MaxRow)
            : 1;

    /// <summary>Whether a cell carries anything the model keeps: a value, a formula, an image, a merge or (with <paramref name="withStyle"/>) a style.</summary>
    private static bool HasContent(XElement cell, Styles styles, bool withStyle)
        => cell.Attribute(Office + "value-type") is not null || cell.Attribute(TableNs + "formula") is not null
            || cell.Element(TextNs + "p") is not null || cell.Element(DrawNs + "frame") is not null
            || cell.Attribute(TableNs + "number-columns-spanned") is not null || cell.Attribute(TableNs + "number-rows-spanned") is not null
            || (withStyle && styles.Cell((string?)cell.Attribute(TableNs + "style-name")) != CellStyle.Default);

    /// <summary>The cell style of a cell without its own: the row's default, else the column's.</summary>
    private sealed record Defaults(string?[] Columns, string? Row)
    {
        public string? For(int column) => Row ?? Columns[column];
    }

    private static void ReadRow(Worksheet sheet, int row, XElement rowElement, Defaults defaults, ReadState read, bool isCopy)
    {
        var styles = read.Styles;
        var column = 1;
        foreach (var cell in rowElement.Elements())
        {
            if (cell.Name != TableNs + "table-cell" && cell.Name != TableNs + "covered-table-cell")
            {
                continue;
            }

            var repeat = Repeat(cell, "number-columns-repeated");
            var hasValue = HasContent(cell, styles, withStyle: false);
            var copies = hasValue ? repeat : HasContent(cell, styles, withStyle: true) && repeat <= MaxStyledRepeat ? repeat : 0;
            for (var copy = 0; copy < copies && column + copy <= CellReference.MaxColumn; copy++)
            {
                if (isCopy || copy > 0)
                {
                    read.Copy();
                }

                ReadCell(sheet, row, column + copy, cell, defaults, read);
            }

            column += repeat;
            if (column > CellReference.MaxColumn)
            {
                break;
            }
        }
    }

    private static void ReadCell(Worksheet sheet, int row, int column, XElement element, Defaults defaults, ReadState read)
    {
        var styles = read.Styles;
        var styleName = (string?)element.Attribute(TableNs + "style-name") ?? defaults.For(column);
        var style = styles.Cell(styleName);
        var value = Value(element, styles);
        var formula = (string?)element.Attribute(TableNs + "formula") is { } open ? OdsFormula.ToExcel(open).Formula : null;
        if (value is not null || formula is not null || style != CellStyle.Default)
        {
            var cell = sheet.Cell(row, column);
            cell.Style = style;
            if (formula is not null)
            {
                cell.SetFormulaResult(formula, value);
            }
            else
            {
                // shortcut: a formula OdsFormula cannot translate (a named range, a 3-D reference) keeps only its value.
                cell.SetReadValue(value);
            }
        }

        if (Repeat(element, "number-columns-spanned") is var columns && Repeat(element, "number-rows-spanned") is var rows && (columns > 1 || rows > 1)
            && sheet.MergedRanges.Count < MaxMerges && ++read.MergeAttempts <= MaxMergeAttempts)
        {
            var range = new CellRange((row, column), (Math.Min(row + rows - 1, CellReference.MaxRow), Math.Min(column + columns - 1, CellReference.MaxColumn)));
            if (!sheet.MergedRanges.Any(existing => existing.Overlaps(range)))
            {
                sheet.Merge(range.ToString());
            }
        }

        foreach (var frame in element.Elements(DrawNs + "frame"))
        {
            ReadImage(sheet, row, column, frame, read.Zip, read.Media);
        }
    }

    private static object? Value(XElement cell, Styles styles)
    {
        var type = (string?)cell.Attribute(Office + "value-type");
        switch (type)
        {
            case "float" or "percentage" or "currency":
                // NaN and infinities are no cell values; as for XLSX, the value is dropped, not the file.
                return double.TryParse((string?)cell.Attribute(Office + "value"), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                    && double.IsFinite(number) ? number : null;
            case "date":
                return DateTime.TryParse((string?)cell.Attribute(Office + "date-value"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
            case "time":
                try
                {
                    return XmlConvert.ToTimeSpan((string?)cell.Attribute(Office + "time-value") ?? string.Empty).TotalDays;
                }
                catch (FormatException)
                {
                    return null;
                }

            case "boolean":
                return (string?)cell.Attribute(Office + "boolean-value") is "true" or "1";
            case "string":
                return (string?)cell.Attribute(Office + "string-value") ?? Text(cell, styles);
            default:
                return cell.Element(TextNs + "p") is not null ? Text(cell, styles) : null;
        }
    }

    /// <summary>
    /// The paragraphs of a cell, one per line, with ODF's whitespace rules: runs of whitespace are one space, none at the
    /// start of a paragraph; <c>text:s</c>, <c>text:tab</c> and <c>text:line-break</c> are kept. Rich text when a span
    /// has a font of its own.
    /// </summary>
    private static object Text(XElement cell, Styles styles)
    {
        var runs = new TextRuns();
        var paragraphs = cell.Elements(TextNs + "p").ToList();
        for (var index = 0; index < paragraphs.Count; index++)
        {
            if (index > 0)
            {
                Append(runs, "\n", null);
            }

            var space = true;
            Walk(paragraphs[index], null, runs, styles, ref space);
        }

        return runs.Any(run => run.Font is not null)
            ? new RichText(runs.Select(run => new RichTextRun(run.Text.ToString(), run.Font)))
            : string.Concat(runs.Select(run => run.Text.ToString()));
    }

    private static void Walk(XElement element, CellFont? font, TextRuns runs, Styles styles, ref bool space)
    {
        foreach (var node in element.Nodes())
        {
            if (node is XText text)
            {
                var builder = new StringBuilder();
                foreach (var c in text.Value)
                {
                    if (c is ' ' or '\t' or '\r' or '\n')
                    {
                        if (!space)
                        {
                            builder.Append(' ');
                            space = true;
                        }
                    }
                    else
                    {
                        builder.Append(c);
                        space = false;
                    }
                }

                Append(runs, builder.ToString(), font);
            }
            else if (node is XElement child)
            {
                if (child.Name == TextNs + "s")
                {
                    Append(runs, ' ', Repeat(child, TextNs + "c"), font);
                    space = false;
                }
                else if (child.Name == TextNs + "tab")
                {
                    Append(runs, "\t", font);
                    space = false;
                }
                else if (child.Name == TextNs + "line-break")
                {
                    Append(runs, "\n", font);
                    space = true;
                }
                else if (child.Name == TextNs + "span" || child.Name == TextNs + "a")
                {
                    Walk(child, styles.Text((string?)child.Attribute(TextNs + "style-name")) ?? font, runs, styles, ref space);
                }
            }
        }

        static int Repeat(XElement element, XName attribute)
            => int.TryParse((string?)element.Attribute(attribute), NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count > 0
                ? Math.Min(count, ReaderGuard.MaxTextLength + 1)
                : 1;
    }

    /// <summary>The runs of a cell's text; its length stays within <see cref="ReaderGuard.MaxTextLength"/>.</summary>
    private sealed class TextRuns : List<(StringBuilder Text, CellFont? Font)>
    {
        private long _length;

        /// <summary>The run to append <paramref name="length"/> characters to.</summary>
        public StringBuilder For(int length, CellFont? font)
        {
            _length += length;
            if (_length > ReaderGuard.MaxTextLength)
            {
                throw new DocumentValidationException($"ODS: a cell's text is longer than {ReaderGuard.MaxTextLength} characters.");
            }

            if (Count == 0 || this[^1].Font != font)
            {
                Add((new StringBuilder(), font));
            }

            return this[^1].Text;
        }
    }

    private static void Append(TextRuns runs, string text, CellFont? font)
    {
        if (text.Length > 0)
        {
            runs.For(text.Length, font).Append(text);
        }
    }

    private static void Append(TextRuns runs, char character, int count, CellFont? font)
        => runs.For(count, font).Append(character, count);

    private static void ReadImage(Worksheet sheet, int row, int column, XElement frame, ZipArchive zip, ReaderGuard.MediaBudget media)
    {
        var href = (string?)frame.Element(DrawNs + "image")?.Attribute(XLinkNs + "href");
        if (href is null || href.Contains("://", StringComparison.Ordinal) || zip.GetEntry(href.TrimStart('.', '/')) is not { } entry)
        {
            return;
        }

        var bytes = media.Read(entry, ReaderGuard.MaxDecodedBytes);
        try
        {
            sheet.Images.Add(new WorksheetImage(bytes, row, column)
            {
                WidthPixels = Pixels((string?)frame.Attribute(SvgNs + "width")),
                HeightPixels = Pixels((string?)frame.Attribute(SvgNs + "height")),
                AlternativeText = frame.Element(SvgNs + "desc")?.Value ?? frame.Element(SvgNs + "title")?.Value,
            });
        }
        catch (ImageException)
        {
            // Neither PNG nor JPEG (SVG, EMF, ...): the model has no place for it.
        }

        static int? Pixels(string? length) => Points(length) is { } points && points > 0 ? (int)Math.Clamp(Math.Round(points / 0.75), 1, 100_000) : null;
    }

    /// <summary>The first range of <c>table:print-ranges</c> (<c>'My Sheet'.A1:'My Sheet'.D20</c>, <c>$Sheet1.$A$1:.$D$20</c>) as <c>A1:D20</c>.</summary>
    private static string? PrintArea(string? ranges)
    {
        if (string.IsNullOrWhiteSpace(ranges))
        {
            return null;
        }

        var first = SplitOutsideQuotes(ranges.Trim(), ' ')[0];
        var parts = SplitOutsideQuotes(first, ':').Select(part =>
        {
            var dot = LastIndexOutsideQuotes(part, '.');
            return part[(dot + 1)..].Replace("$", string.Empty, StringComparison.Ordinal);
        }).ToList();
        try
        {
            return CellRange.Parse(string.Join(":", parts)).ToString();
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static List<string> SplitOutsideQuotes(string text, char separator)
    {
        var parts = new List<string>();
        var quoted = false;
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '\'')
            {
                quoted = !quoted;
            }
            else if (text[index] == separator && !quoted)
            {
                parts.Add(text[start..index]);
                start = index + 1;
            }
        }

        parts.Add(text[start..]);
        return parts;
    }

    private static int LastIndexOutsideQuotes(string text, char character)
    {
        var quoted = false;
        var last = -1;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '\'')
            {
                quoted = !quoted;
            }
            else if (text[index] == character && !quoted)
            {
                last = index;
            }
        }

        return last;
    }

    /// <summary>An ODF length (<c>2cm</c>, <c>0.5in</c>, <c>12pt</c>, <c>5mm</c>, <c>1pc</c>, <c>10px</c>) in points.</summary>
    internal static double? Points(string? length)
    {
        if (string.IsNullOrWhiteSpace(length))
        {
            return null;
        }

        var text = length.Trim();
        var unitStart = text.Length;
        while (unitStart > 0 && char.IsAsciiLetter(text[unitStart - 1]))
        {
            unitStart--;
        }

        if (!double.TryParse(text[..unitStart], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
        {
            return null;
        }

        double? points = text[unitStart..].ToLowerInvariant() switch
        {
            "pt" => value,
            "cm" => value * 72 / 2.54,
            "mm" => value * 72 / 25.4,
            "in" => value * 72,
            "pc" => value * 12,
            "px" => value * 0.75,
            _ => null,
        };

        // 1e308cm overflows to infinity in points.
        return points is { } result && double.IsFinite(result) ? result : null;
    }

    /// <summary>The styles of styles.xml and content.xml by family and name, resolved with their parents.</summary>
    private sealed class Styles
    {
        private readonly Dictionary<(string Family, string Name), XElement> _styles = [];
        private readonly Dictionary<string, XElement> _data = new(StringComparer.Ordinal);
        private readonly Dictionary<string, XElement> _masters = new(StringComparer.Ordinal);
        private readonly Dictionary<string, XElement> _layouts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _fonts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, CellStyle> _cells = new(StringComparer.Ordinal);

        public Styles(XElement? stylesPart, XElement content)
        {
            foreach (var part in new[] { stylesPart, content })
            {
                if (part is null)
                {
                    continue;
                }

                foreach (var face in part.Element(Office + "font-face-decls")?.Elements(StyleNs + "font-face") ?? [])
                {
                    if ((string?)face.Attribute(StyleNs + "name") is { } name)
                    {
                        _fonts[name] = ((string?)face.Attribute(SvgNs + "font-family") ?? name).Trim('\'', '"');
                    }
                }

                foreach (var container in new[] { part.Element(Office + "styles"), part.Element(Office + "automatic-styles") })
                {
                    foreach (var element in container?.Elements() ?? [])
                    {
                        if ((string?)element.Attribute(StyleNs + "name") is not { } name)
                        {
                            continue;
                        }

                        if (element.Name == StyleNs + "style")
                        {
                            _styles[((string?)element.Attribute(StyleNs + "family") ?? string.Empty, name)] = element;
                        }
                        else if (element.Name.Namespace == NumberNs)
                        {
                            _data[name] = element;
                        }
                        else if (element.Name == StyleNs + "page-layout")
                        {
                            _layouts[name] = element;
                        }
                    }
                }

                foreach (var master in part.Element(Office + "master-styles")?.Elements(StyleNs + "master-page") ?? [])
                {
                    if ((string?)master.Attribute(StyleNs + "name") is { } name)
                    {
                        _masters[name] = master;
                    }
                }
            }
        }

        /// <summary>The style and its parents, nearest first (a loop of parents ends at the first repeat).</summary>
        private List<XElement> Chain(string family, string? name)
        {
            var chain = new List<XElement>();
            while (name is not null && _styles.TryGetValue((family, name), out var style) && !chain.Contains(style) && chain.Count < 32)
            {
                chain.Add(style);
                name = (string?)style.Attribute(StyleNs + "parent-style-name");
            }

            return chain;
        }

        /// <summary>The nearest value of a property in the style's chain.</summary>
        private static string? Property(List<XElement> chain, string properties, XName attribute)
            => chain.Select(style => (string?)style.Element(StyleNs + properties)?.Attribute(attribute)).FirstOrDefault(value => value is not null);

        public CellStyle Cell(string? name)
        {
            if (name is null)
            {
                return CellStyle.Default;
            }

            if (_cells.TryGetValue(name, out var cached))
            {
                return cached;
            }

            var chain = Chain("table-cell", name);
            var fill = Property(chain, "table-cell-properties", FoNs + "background-color") is { } background && Color.TryParseHex(background, out var color) ? color : (Color?)null;
            var all = Property(chain, "table-cell-properties", FoNs + "border");
            var align = Property(chain, "paragraph-properties", FoNs + "text-align");
            var margin = Points(Property(chain, "paragraph-properties", FoNs + "margin-left")) ?? 0;
            var style = new CellStyle
            {
                Font = Font(chain) ?? CellFont.Default,
                Fill = fill,
                Border = new CellBorders
                {
                    Top = Border(Property(chain, "table-cell-properties", FoNs + "border-top") ?? all),
                    Bottom = Border(Property(chain, "table-cell-properties", FoNs + "border-bottom") ?? all),
                    Left = Border(Property(chain, "table-cell-properties", FoNs + "border-left") ?? all),
                    Right = Border(Property(chain, "table-cell-properties", FoNs + "border-right") ?? all),
                },
                HorizontalAlignment = align switch
                {
                    "start" or "left" => CellHorizontalAlignment.Left,
                    "center" => CellHorizontalAlignment.Center,
                    "end" or "right" => CellHorizontalAlignment.Right,
                    _ => CellHorizontalAlignment.General,
                },
                VerticalAlignment = Property(chain, "table-cell-properties", StyleNs + "vertical-align") switch
                {
                    "top" => CellVerticalAlignment.Top,
                    "middle" => CellVerticalAlignment.Center,
                    _ => CellVerticalAlignment.Bottom,
                },
                WrapText = Property(chain, "table-cell-properties", FoNs + "wrap-option") == "wrap",
                Indent = (int)Math.Clamp(Math.Round(margin / (3 * 7 * 0.75)), 0, 250),
                NumberFormat = NumberFormat(chain.Select(element => (string?)element.Attribute(StyleNs + "data-style-name")).FirstOrDefault(value => value is not null)),
            };
            _cells[name] = style;
            return style;
        }

        public CellFont? Text(string? name)
            => name is null ? null : Font(Chain("text", name)) is { } font && font != CellFont.Default ? font : null;

        private CellFont? Font(List<XElement> chain)
        {
            if (chain.Count == 0)
            {
                return null;
            }

            var family = Property(chain, "text-properties", StyleNs + "font-name") is { } face ? _fonts.GetValueOrDefault(face, face)
                : Property(chain, "text-properties", FoNs + "font-family")?.Trim('\'', '"');
            var size = Points(Property(chain, "text-properties", FoNs + "font-size"));
            var color = Property(chain, "text-properties", FoNs + "color") is { } hex && Color.TryParseHex(hex, out var parsed) ? parsed : (Color?)null;
            return new CellFont
            {
                Name = family,
                Size = size is >= 1 and <= 409 ? size : null,
                Bold = Property(chain, "text-properties", FoNs + "font-weight") is "bold" or "700" or "800" or "900",
                Italic = Property(chain, "text-properties", FoNs + "font-style") is "italic" or "oblique",
                Color = color,
            };
        }

        private static CellBorderLine? Border(string? value)
        {
            // "0.75pt solid #000000"; none, hidden and a zero width draw nothing.
            if (value is null)
            {
                return null;
            }

            var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Any(part => part is "none" or "hidden"))
            {
                return null;
            }

            var width = parts.Select(part => Points(part)).FirstOrDefault(points => points is not null) ?? 0.75;
            if (width <= 0)
            {
                return null;
            }

            var color = parts.FirstOrDefault(part => part.StartsWith('#')) is { } hex && Color.TryParseHex(hex, out var parsed) ? parsed : (Color?)null;
            return new CellBorderLine(width <= 1 ? CellBorderStyle.Thin : width <= 2 ? CellBorderStyle.Medium : CellBorderStyle.Thick, color);
        }

        /// <summary>
        /// A data style as an Excel code; null for General, booleans and the writer's short date (an automatic-order
        /// m/d/yyyy). LibreOffice marks other dates automatic-order too when they match its language's default
        /// (dd.mm.yyyy hh:mm in German); those keep their code.
        /// </summary>
        private string? NumberFormat(string? name)
        {
            if (name is null || !_data.TryGetValue(name, out var style) || style.Name == NumberNs + "boolean-style")
            {
                return null;
            }

            var code = OdsNumberFormat.ToExcel(style, target => _data.GetValueOrDefault(target));
            var isShortDate = (string?)style.Attribute(NumberNs + "automatic-order") == "true" && code is "m/d/yyyy" or "m/d/yyyy h:mm";
            return code is null or "General" || isShortDate ? null : code;
        }

        public double? ColumnWidth(string? name)
        {
            if (Points(Property(Chain("table-column", name), "table-column-properties", StyleNs + "column-width")) is not { } points)
            {
                return null;
            }

            // The writer's rule backwards: points / 5.55 is the stored width; Excel shows it less its 5 px padding.
            return Math.Clamp(Math.Round(((points / 5.55 * 7) - 5) / 7, 2), 0, 255);
        }

        public double? RowHeight(string? name)
        {
            var chain = Chain("table-row", name);
            return Property(chain, "table-row-properties", StyleNs + "use-optimal-row-height") == "false"
                ? Points(Property(chain, "table-row-properties", StyleNs + "row-height")) is { } points && points is > 0 and <= 409 ? points : null
                : null;
        }

        public SheetPageSetup PageSetup(string? tableStyle)
        {
            var setup = new SheetPageSetup();
            var master = Chain("table", tableStyle).Select(style => (string?)style.Attribute(StyleNs + "master-page-name")).FirstOrDefault(value => value is not null);
            if (master is null || !_masters.TryGetValue(master, out var page)
                || (string?)page.Attribute(StyleNs + "page-layout-name") is not { } layoutName || !_layouts.TryGetValue(layoutName, out var layout)
                || layout.Element(StyleNs + "page-layout-properties") is not { } properties)
            {
                return setup;
            }

            var width = Points((string?)properties.Attribute(FoNs + "page-width"));
            var height = Points((string?)properties.Attribute(FoNs + "page-height"));
            var landscape = (string?)properties.Attribute(StyleNs + "print-orientation") == "landscape" || (width > height);
            var shortSide = Math.Min(width ?? 0, height ?? 0);
            var longSide = Math.Max(width ?? 0, height ?? 0);
            // A margin beyond the largest page (200 inches) is no margin.
            Length Margin(string side, Length fallback) => Points((string?)properties.Attribute(FoNs + "margin-" + side)) is { } points && points is >= 0 and <= 14_400 ? Length.FromPoints(points) : fallback;
            int? Scale(string axis) => int.TryParse(((string?)properties.Attribute(StyleNs + "scale-to-" + axis)) ?? (string?)properties.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "scale-to-" + axis)?.Value,
                NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
            var wide = Scale("X");
            var tall = Scale("Y");
            var defaults = SheetPageSetup.DefaultMargins;
            return setup with
            {
                Orientation = landscape ? PageOrientation.Landscape : PageOrientation.Portrait,
                PaperSize = Math.Abs(shortSide - 612) < 2 && Math.Abs(longSide - 792) < 2 ? SheetPaperSize.Letter : SheetPaperSize.A4,
                Margins = new PageMargins(Margin("top", defaults.Top), Margin("right", defaults.Right), Margin("bottom", defaults.Bottom), Margin("left", defaults.Left)),
                FitToPagesWide = wide is not null || tall is not null ? wide ?? 0 : null,
                FitToPagesTall = wide is not null || tall is not null ? tall ?? 0 : null,
            };
        }
    }
}
