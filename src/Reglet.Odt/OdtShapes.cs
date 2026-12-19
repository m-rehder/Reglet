using System.Globalization;
using System.Xml;

namespace Reglet;

/// <summary>
/// Shapes and text boxes in ODT (ADR-0022): the graphic styles (one per distinct look, named from
/// the look itself so content.xml and styles.xml agree), the dash definitions and the geometry
/// attributes of the draw elements.
/// </summary>
internal static class OdtShapes
{
    private const string DashName = "PDDash";
    private const string DotName = "PDDot";

    /// <summary>All shapes of the document (body and bands, also in lists, tables and other text boxes).</summary>
    public static IEnumerable<(DrawingShape Shape, bool Centered)> Enumerate(PortableDocument document)
    {
        foreach (var section in document.Sections)
        {
            var groups = new[] { section.Header, section.Footer, section.FirstHeader, section.FirstFooter, section.EvenHeader, section.EvenFooter }
                .Where(band => band is not null).Select(band => band!.Blocks).Prepend(section.Blocks);
            foreach (var blocks in groups)
            {
                foreach (var shape in Enumerate(blocks))
                {
                    yield return shape;
                }
            }
        }
    }

    private static IEnumerable<(DrawingShape Shape, bool Centered)> Enumerate(IReadOnlyList<Block> blocks)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case DrawingShape shape:
                    yield return (shape, false);
                    break;
                case IShapeGroup diagram:
                    foreach (var placed in OdtDiagrams.Shapes(diagram))
                    {
                        // The text of a diagram node is centred vertically (LibreOffice ignores the space above it); the
                        // text of a positioned area starts at the top of its box.
                        yield return (placed.Shape, diagram.IsFigure && placed.Shape.Kind == ShapeKind.TextBox);
                    }

                    break;
                case ListBlock list:
                    foreach (var inner in list.Items.SelectMany(item => Enumerate(item.Blocks)))
                    {
                        yield return inner;
                    }

                    break;
                case TableBlock table:
                    foreach (var inner in table.Rows.SelectMany(row => row.Cells).SelectMany(cell => Enumerate(cell.Blocks)))
                    {
                        yield return inner;
                    }

                    break;
            }
        }
    }

    /// <summary>
    /// A text box holding a table or a list is a Writer text frame (its style has the parent "Frame"): LibreOffice reads any
    /// other frame as a drawing shape with text, which drops a table and shows a list without its labels. Its outline is
    /// then the frame's fo:border.
    /// </summary>
    public static bool IsTextFrame(DrawingShape shape) => shape is { Kind: ShapeKind.TextBox, Content: { } content } && content.Any(block => block is TableBlock or ListBlock);

    /// <summary>The parent of the text frames' styles (styles.xml), when there is such a frame.</summary>
    public static void WriteFrameStyle(XmlWriter writer, PortableDocument document)
    {
        if (Enumerate(document).Any(entry => IsTextFrame(entry.Shape)))
        {
            writer.WriteStartElement("style", "style", OdtNamespaces.Style);
            writer.WriteAttributeString("style", "name", OdtNamespaces.Style, "Frame");
            writer.WriteAttributeString("style", "family", OdtNamespaces.Style, "graphic");
            writer.WriteEndElement();
        }
    }

    /// <summary>The graphic style name of a shape; it encodes everything the style contains.</summary>
    public static string StyleName(DrawingShape shape, bool centered = false)
    {
        var fill = shape.Fill is { } color ? Hex(color) : "N";
        var outline = shape.Outline is { } line ? Hex(line) + ((int)Math.Round(shape.OutlineWidth.Points * 10)).ToString(CultureInfo.InvariantCulture) : "N";
        var dash = shape.Dash switch { ShapeDash.Dash => "D", ShapeDash.Dot => "T", _ => "S" };
        var kind = shape.Kind == ShapeKind.TextBox ? "B" : "G";
        // Arrowheads only add to the name, so a shape without them keeps the name it always had.
        var arrows = HasArrows(shape) ? $"_A{(int)shape.StartArrow}{(int)shape.EndArrow}" : string.Empty;
        // Sizes only add to the name too; ODT writes the width of a marker, the length follows it.
        arrows += HasArrows(shape) && (shape.StartArrowWidth, shape.EndArrowWidth) != (ShapeArrowSize.Medium, ShapeArrowSize.Medium)
            ? $"_W{(int)shape.StartArrowWidth}{(int)shape.EndArrowWidth}" : string.Empty;
        // Whole numbers, so that an offset rounding to zero from below gives "0" as in Swift and Java, not "-0".
        var label = HasLabelPlacement(shape)
            ? FormattableString.Invariant($"_L{(int)shape.LabelHorizontalAlignment}{(int)shape.LabelVerticalAlignment}_{(long)Math.Round(shape.LabelOffsetX.Points * 100)}_{(long)Math.Round(shape.LabelOffsetY.Points * 100)}")
            : string.Empty;
        // Insets only add to the name, in hundredths of a point (top, right, bottom, left).
        var insets = shape is { Kind: ShapeKind.TextBox, TextInsets: { } i }
            ? FormattableString.Invariant($"_I{(long)Math.Round(i.Top.Points * 100)}_{(long)Math.Round(i.Right.Points * 100)}_{(long)Math.Round(i.Bottom.Points * 100)}_{(long)Math.Round(i.Left.Points * 100)}")
            : string.Empty;
        var grows = shape is { Kind: ShapeKind.TextBox, GrowsWithText: true } ? "_G" : string.Empty;
        var frame = IsTextFrame(shape) ? "_F" : string.Empty;
        return $"PDShape_{kind}_{fill}_{outline}_{dash}_{WrapName(shape.Wrap, FloatPlacement.Of(shape))}" + arrows + label + insets + grows + frame + (centered ? "_M" : string.Empty);
    }

    private static bool HasLabelPlacement(DrawingShape shape) => shape is { Kind: not ShapeKind.TextBox, Content: not null, HasLabelPlacement: true };

    /// <summary>The graphic style name of a floating group; it holds only the wrapping and the position.</summary>
    public static string GroupStyleName(IShapeGroup group) => "PDGroup_" + WrapName(group.Wrap, group.Placement);

    /// <summary>The wrapping and, when it is not the default, what the position counts from and the alignment.</summary>
    private static string WrapName(ImageWrap wrap, FloatPlacement at)
    {
        var name = ((int)wrap).ToString(CultureInfo.InvariantCulture);
        var place = $"{(int)at.HorizontalRelativeTo}{(int)at.VerticalRelativeTo}{(int?)at.HorizontalAlignment ?? 9}{(int?)at.VerticalAlignment ?? 9}";
        return wrap == ImageWrap.None || place == "0099" ? name : name + "_" + place;
    }

    private static string Hex(Color color) => color.ToString()[1..];

    /// <summary>Writes one graphic style per distinct look into the automatic styles.</summary>
    public static void WriteStyles(XmlWriter writer, PortableDocument document)
    {
        var written = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (shape, centered) in Enumerate(document))
        {
            if (!written.Add(StyleName(shape, centered)))
            {
                continue;
            }

            writer.WriteStartElement("style", "style", OdtNamespaces.Style);
            writer.WriteAttributeString("style", "name", OdtNamespaces.Style, StyleName(shape, centered));
            writer.WriteAttributeString("style", "family", OdtNamespaces.Style, "graphic");
            if (IsTextFrame(shape))
            {
                writer.WriteAttributeString("style", "parent-style-name", OdtNamespaces.Style, "Frame");
            }

            writer.WriteStartElement("style", "graphic-properties", OdtNamespaces.Style);
            writer.WriteAttributeString("draw", "fill", OdtNamespaces.Draw, shape.Fill is null ? "none" : "solid");
            if (shape.Fill is { } fill)
            {
                writer.WriteAttributeString("draw", "fill-color", OdtNamespaces.Draw, fill.ToString());
            }

            if (shape.Outline is { } outline)
            {
                writer.WriteAttributeString("draw", "stroke", OdtNamespaces.Draw, shape.Dash == ShapeDash.Solid ? "solid" : "dash");
                if (shape.Dash != ShapeDash.Solid)
                {
                    writer.WriteAttributeString("draw", "stroke-dash", OdtNamespaces.Draw, shape.Dash == ShapeDash.Dash ? DashName : DotName);
                }

                writer.WriteAttributeString("svg", "stroke-color", OdtNamespaces.Svg, outline.ToString());
                writer.WriteAttributeString("svg", "stroke-width", OdtNamespaces.Svg, Cm(shape.OutlineWidth.Points));
                if (HasArrows(shape))
                {
                    WriteArrow(writer, "start", shape.StartArrow, shape.StartArrowWidth, shape.OutlineWidth.Points);
                    WriteArrow(writer, "end", shape.EndArrow, shape.EndArrowWidth, shape.OutlineWidth.Points);
                }
            }
            else
            {
                writer.WriteAttributeString("draw", "stroke", OdtNamespaces.Draw, "none");
            }

            writer.WriteAttributeString("draw", "shadow", OdtNamespaces.Draw, "hidden");
            if (HasLabelPlacement(shape))
            {
                // The text area is the box less the padding, so an offset is padding on the aligned side (half on each side when centred).
                writer.WriteAttributeString("draw", "textarea-horizontal-align", OdtNamespaces.Draw, shape.LabelHorizontalAlignment.ToString().ToLowerInvariant());
                writer.WriteAttributeString("draw", "textarea-vertical-align", OdtNamespaces.Draw, shape.LabelVerticalAlignment == VerticalFloatAlignment.Center ? "middle" : shape.LabelVerticalAlignment.ToString().ToLowerInvariant());
                var (dx, dy) = (shape.LabelOffsetX.Points, shape.LabelOffsetY.Points);
                var (left, right) = shape.LabelHorizontalAlignment switch { HorizontalFloatAlignment.Left => (dx, 0), HorizontalFloatAlignment.Right => (0, -dx), _ => (dx, -dx) };
                var (top, bottom) = shape.LabelVerticalAlignment switch { VerticalFloatAlignment.Top => (dy, 0), VerticalFloatAlignment.Bottom => (0, -dy), _ => (dy, -dy) };
                foreach (var (side, value) in new[] { ("left", left), ("right", right), ("top", top), ("bottom", bottom) })
                {
                    writer.WriteAttributeString("fo", "padding-" + side, OdtNamespaces.Fo, Cm(value));
                }
            }

            if (shape.Kind == ShapeKind.TextBox)
            {
                writer.WriteAttributeString("draw", "auto-grow-height", OdtNamespaces.Draw, shape.GrowsWithText ? "true" : "false");
                if (shape.TextInsets is { } insets)
                {
                    foreach (var (side, value) in new[] { ("left", insets.Left), ("right", insets.Right), ("top", insets.Top), ("bottom", insets.Bottom) })
                    {
                        writer.WriteAttributeString("fo", "padding-" + side, OdtNamespaces.Fo, Cm(value.Points));
                    }
                }
                else
                {
                    // Each side on its own: LibreOffice ignores the fo:padding shorthand on a frame it reads as a drawing
                    // shape, and its text then touched the outline.
                    foreach (var side in new[] { "left", "right", "top", "bottom" })
                    {
                        writer.WriteAttributeString("fo", "padding-" + side, OdtNamespaces.Fo, "0.14cm");
                    }
                }

                writer.WriteAttributeString("fo", "border", OdtNamespaces.Fo, IsTextFrame(shape) && shape.Outline is { } frameLine
                    ? $"{Cm(shape.OutlineWidth.Points)} {(shape.Dash switch { ShapeDash.Dash => "dashed", ShapeDash.Dot => "dotted", _ => "solid" })} {frameLine}"
                    : "none");
                if (centered)
                {
                    writer.WriteAttributeString("draw", "textarea-vertical-align", OdtNamespaces.Draw, "middle");
                }
            }

            WriteWrap(writer, shape.Wrap, FloatPlacement.Of(shape));
            writer.WriteEndElement();
            writer.WriteEndElement();
        }

        foreach (var group in document.Sections
            .SelectMany(section => new[] { section.Header, section.Footer, section.FirstHeader, section.FirstFooter, section.EvenHeader, section.EvenFooter }
                .OfType<HeaderFooter>().SelectMany(band => band.Blocks).Concat(section.Blocks))
            .SelectMany(block => BlockScan.Enumerate<PositionedArea>([block])).Where(area => area.Wrap != ImageWrap.None && written.Add(GroupStyleName(area))))
        {
            writer.WriteStartElement("style", "style", OdtNamespaces.Style);
            writer.WriteAttributeString("style", "name", OdtNamespaces.Style, GroupStyleName(group));
            writer.WriteAttributeString("style", "family", OdtNamespaces.Style, "graphic");
            writer.WriteStartElement("style", "graphic-properties", OdtNamespaces.Style);
            WriteWrap(writer, group.Wrap, ((IShapeGroup)group).Placement);
            writer.WriteEndElement();
            writer.WriteEndElement();
        }
    }

    private static void WriteWrap(XmlWriter writer, ImageWrap wrap, FloatPlacement placement)
    {
        if (wrap != ImageWrap.None)
        {
            // As for images (OF-B06): ODF has no top-and-bottom wrap, so no wrap does that.
            writer.WriteAttributeString("style", "wrap", OdtNamespaces.Style, wrap switch
            {
                ImageWrap.Square => "parallel",
                ImageWrap.Through or ImageWrap.Behind or ImageWrap.InFront => "run-through",
                _ => "none",
            });
            if (wrap is ImageWrap.Through or ImageWrap.Behind or ImageWrap.InFront)
            {
                writer.WriteAttributeString("style", "run-through", OdtNamespaces.Style, wrap == ImageWrap.InFront ? "foreground" : "background");
            }

            OdtContentWriter.WriteFramePosition(writer, placement);
        }
    }

    /// <summary>Whether a shape draws arrowheads: a line or an open path with an outline.</summary>
    private static bool HasArrows(DrawingShape shape)
        => shape.Kind is ShapeKind.Line or ShapeKind.Freeform && shape.Outline is not null
            && (shape.StartArrow != ShapeArrow.None || shape.EndArrow != ShapeArrow.None);

    /// <summary>
    /// The markers, named as LibreOffice names its own (so it shows them as its arrows), each pointing up with its tip at the
    /// top of the view box.
    /// </summary>
    private static readonly (ShapeArrow Arrow, string Name, string ViewBox, string Data)[] Markers =
    [
        (ShapeArrow.Triangle, "Arrow", "0 0 20 30", "M10 0l-10 30h20z"),
        (ShapeArrow.Stealth, "Arrow_20_concave", "0 0 20 30", "M10 0l10 30-10-8-10 8z"),
        (ShapeArrow.Diamond, "Square_20_45", "0 0 20 20", "M10 0l10 10-10 10-10-10z"),
        (ShapeArrow.Oval, "Circle", "0 0 20 20", "M10 0c5.5 0 10 4.5 10 10s-4.5 10-10 10-10-4.5-10-10 4.5-10 10-10z"),
        (ShapeArrow.Open, "Line_20_Arrow", "0 0 20 30", "M10 0l10 28-3 2-7-20-7 20-3-2z"),
    ];

    private static void WriteArrow(XmlWriter writer, string end, ShapeArrow arrow, ShapeArrowSize size, double lineWidth)
    {
        if (arrow == ShapeArrow.None)
        {
            return;
        }

        writer.WriteAttributeString("draw", "marker-" + end, OdtNamespaces.Draw, Markers.First(marker => marker.Arrow == arrow).Name);
        // Two, three or five times the line, as Word draws a small, medium or large arrowhead, and a medium one no smaller
        // than LibreOffice's default.
        var factor = ArrowFactor(size);
        writer.WriteAttributeString("draw", "marker-" + end + "-width", OdtNamespaces.Draw, Cm(Math.Max(factor * lineWidth, 0.2 * 72 / 2.54 * factor / 3)));
    }

    private static double ArrowFactor(ShapeArrowSize size) => size switch { ShapeArrowSize.Small => 2.0, ShapeArrowSize.Large => 5.0, _ => 3.0 };

    /// <summary>
    /// The size of an arrowhead from the width of its marker: the nearest of Word's two, three and five times the line, with
    /// the least width the writer gives a medium one. Medium without a width.
    /// </summary>
    public static ShapeArrowSize ArrowSizeOf(double? markerWidth, double lineWidth)
    {
        if (markerWidth is not > 0)
        {
            return ShapeArrowSize.Medium;
        }

        var factor = markerWidth.Value / Math.Max(lineWidth, 0.2 * 72 / 2.54 / 3);
        return factor < 2.5 ? ShapeArrowSize.Small : factor >= 4 ? ShapeArrowSize.Large : ShapeArrowSize.Medium;
    }

    /// <summary>The markers the shapes of a document use, in <c>office:styles</c>; none when no shape has an arrowhead.</summary>
    public static void WriteMarkerStyles(XmlWriter writer, PortableDocument document)
    {
        var used = Enumerate(document).Select(item => item.Shape).Where(HasArrows)
            .SelectMany(shape => new[] { shape.StartArrow, shape.EndArrow }).ToHashSet();
        foreach (var (arrow, name, viewBox, data) in Markers.Where(marker => used.Contains(marker.Arrow)))
        {
            writer.WriteStartElement("draw", "marker", OdtNamespaces.Draw);
            writer.WriteAttributeString("draw", "name", OdtNamespaces.Draw, name);
            writer.WriteAttributeString("svg", "viewBox", OdtNamespaces.Svg, viewBox);
            writer.WriteAttributeString("svg", "d", OdtNamespaces.Svg, data);
            writer.WriteEndElement();
        }
    }

    /// <summary>The arrowhead a LibreOffice marker stands for, by its name; an unknown marker is a triangle.</summary>
    public static ShapeArrow ArrowOf(string? marker)
    {
        if (string.IsNullOrEmpty(marker))
        {
            return ShapeArrow.None;
        }

        var name = marker.Replace("_20_", " ", StringComparison.Ordinal).ToLowerInvariant();
        return name.Contains("circle") || name.Contains("oval") ? ShapeArrow.Oval
            : name.Contains("diamond") || name.Contains("square 45") ? ShapeArrow.Diamond
            : name.Contains("line arrow") || name.Contains("open") ? ShapeArrow.Open
            : name.Contains("concave") || name.Contains("stealth") ? ShapeArrow.Stealth
            : ShapeArrow.Triangle;
    }

    /// <summary>The dash patterns the outline styles refer to (relative lengths), in <c>office:styles</c>.</summary>
    public static void WriteDashStyles(XmlWriter writer)
    {
        foreach (var (name, length, distance) in new[] { (DashName, "400%", "300%"), (DotName, "100%", "200%") })
        {
            writer.WriteStartElement("draw", "stroke-dash", OdtNamespaces.Draw);
            writer.WriteAttributeString("draw", "name", OdtNamespaces.Draw, name);
            writer.WriteAttributeString("draw", "style", OdtNamespaces.Draw, "rect");
            writer.WriteAttributeString("draw", "dots1", OdtNamespaces.Draw, "1");
            writer.WriteAttributeString("draw", "dots1-length", OdtNamespaces.Draw, length);
            writer.WriteAttributeString("draw", "distance", OdtNamespaces.Draw, distance);
            writer.WriteEndElement();
        }
    }

    /// <summary>
    /// The position attributes of a shape: the offset of an anchored one, and for a rotated one the
    /// transform that turns it clockwise around its center. Lines carry rotated end points instead.
    /// </summary>
    public static void WritePlacement(XmlWriter writer, DrawingShape shape, Length? at_x = null, Length? at_y = null)
    {
        // at_x/at_y place a child of a diagram group (ADR-0030) like an anchored shape.
        var anchored = shape.Wrap != ImageWrap.None || at_x is not null;
        double x = at_x?.Points ?? (anchored ? shape.OffsetX?.Points ?? 0 : 0);
        double y = at_y?.Points ?? (anchored ? shape.OffsetY?.Points ?? 0 : 0);
        if (shape.Kind == ShapeKind.Line)
        {
            double cx = x + shape.Width.Points / 2, cy = y + shape.Height.Points / 2;
            var (x1, y1) = Rotate(x, y, cx, cy, shape.Rotation);
            var (x2, y2) = Rotate(x + shape.Width.Points, y + shape.Height.Points, cx, cy, shape.Rotation);
            writer.WriteAttributeString("svg", "x1", OdtNamespaces.Svg, Cm(x1));
            writer.WriteAttributeString("svg", "y1", OdtNamespaces.Svg, Cm(y1));
            writer.WriteAttributeString("svg", "x2", OdtNamespaces.Svg, Cm(x2));
            writer.WriteAttributeString("svg", "y2", OdtNamespaces.Svg, Cm(y2));
            return;
        }

        writer.WriteAttributeString("svg", "width", OdtNamespaces.Svg, Cm(shape.Width.Points));
        if (shape is not { Kind: ShapeKind.TextBox, GrowsWithText: true })
        {
            // A box that grows with its text states its least height on its text box instead (as LibreOffice does).
            writer.WriteAttributeString("svg", "height", OdtNamespaces.Svg, Cm(shape.Height.Points));
        }
        if (shape.Rotation == 0)
        {
            if (anchored)
            {
                writer.WriteAttributeString("svg", "x", OdtNamespaces.Svg, Cm(x));
                writer.WriteAttributeString("svg", "y", OdtNamespaces.Svg, Cm(y));
            }

            return;
        }

        // draw:transform "rotate(a) translate(t)" turns the shape about its own top left corner and
        // then moves it by t (measured with LibreOffice). To turn about the center c the new center
        // t + R(c) has to be the wanted one: t = position + c - R(c).
        var angle = -shape.Rotation * Math.PI / 180.0;
        double halfWidth = shape.Width.Points / 2, halfHeight = shape.Height.Points / 2;
        var (rx, ry) = Rotate(halfWidth, halfHeight, 0, 0, shape.Rotation);
        writer.WriteAttributeString(
            "draw", "transform", OdtNamespaces.Draw,
            "rotate (" + angle.ToString("0.#####", CultureInfo.InvariantCulture) + ") translate ("
            + Cm(x + halfWidth - rx) + " " + Cm(y + halfHeight - ry) + ")");
    }

    /// <summary>Rotates a point clockwise (page coordinates, y downwards) around a center.</summary>
    internal static (double X, double Y) Rotate(double x, double y, double cx, double cy, double degrees)
    {
        var radians = degrees * Math.PI / 180.0;
        double cos = Math.Cos(radians), sin = Math.Sin(radians), dx = x - cx, dy = y - cy;
        return (cx + dx * cos - dy * sin, cy + dx * sin + dy * cos);
    }

    /// <summary>The <c>svg:d</c> data and the view box of a freeform, in tenths of a point.</summary>
    public static (string ViewBox, string Data) Path(DrawingShape shape)
    {
        string N(Length value) => ((long)Math.Round(value.Points * 10)).ToString(CultureInfo.InvariantCulture);
        var data = new System.Text.StringBuilder();
        foreach (var step in shape.Path!)
        {
            data.Append(step.Command switch
            {
                ShapePathCommand.MoveTo => $"M {N(step.X)} {N(step.Y)} ",
                ShapePathCommand.LineTo => $"L {N(step.X)} {N(step.Y)} ",
                ShapePathCommand.CubicTo => $"C {N(step.X1)} {N(step.Y1)} {N(step.X2)} {N(step.Y2)} {N(step.X)} {N(step.Y)} ",
                _ => "Z ",
            });
        }

        return ($"0 0 {N(shape.Width)} {N(shape.Height)}", data.ToString().TrimEnd());
    }

    private static string Cm(double points)
        => (points / (72.0 / 2.54)).ToString("0.###", CultureInfo.InvariantCulture) + "cm";
}
