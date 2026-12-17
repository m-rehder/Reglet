namespace Reglet;

/// <summary>
/// Grid containers (ADR-0053 phase 15): the items in the areas <see cref="CssGrid"/> finds for them, the tracks sized by
/// <see cref="CssTrackSizing"/>; the items are laid out as flex items are. Pages: a row moves whole when it fits on the
/// next page, else it breaks inside its items and grows by what they move down; an item over several rows breaks where
/// its rows do. Shortcut: an out-of-flow child stands where the container starts, not in an area of the grid.
/// </summary>
internal sealed partial class CssLayout
{
    /// <summary>Lays the items out in the rows and columns of a grid; returns the height they take (with the moves to later pages).</summary>
    private double Grid(CssBlock box, double left, double width, double top, FlexHeight height, double growth)
    {
        var style = box.Style;
        var (columnGap, rowGap) = (style.ColumnGap.Resolve(width), RowGap(style, height, width));
        var grid = _sizing.Placement(box, CssTrackList.Repetitions(style.GridColumns, width, columnGap), CssTrackList.Repetitions(style.GridRows, height.Definite, rowGap));
        var columns = _sizing.GridColumns(grid, width, columnGap, maxContent: false, stretch: style.JustifyContent == "normal");
        var x = PlaceLines(columns, width, columnGap, TrackPlaces(style.JustifyContent), wrapReverse: false);

        // Each item in the width of its area: stretched, or as wide as its content.
        var count = grid.Items.Count;
        var (items, areas, shims) = (new FlexItem[count], new double[count], new double[count]);
        var ascents = new double[grid.Rows.Length];
        for (var index = 0; index < count; index++)
        {
            var place = grid.Items[index];
            var last = place.Column + place.ColumnSpan - 1;
            var area = areas[index] = Math.Max(0, x[last] + columns[last] - x[place.Column]);
            var itemStyle = place.Box.Style;
            var item = items[index] = new FlexItem(place.Box, EdgesOf(itemStyle, area), place.Index) { Align = itemStyle.AlignSelf == "auto" ? style.AlignItems : itemStyle.AlignSelf };
            item.Target = place.Box.Image is { } picture ? CssImageSize.Resolve(picture, itemStyle, area, PageHeight(Page(top))).Width
                : Justified(item) == "stretch" && itemStyle.Width.IsAuto && !itemStyle.Margin[1].IsAuto && !itemStyle.Margin[3].IsAuto ? StretchWidth(item, area, area)
                : ShrinkWidth(place.Box, area, item.Edges);
            MeasureItem(item, item.Target, area);
            ascents[place.Row] = Math.Max(ascents[place.Row], item.Ascent ?? 0);
        }

        // Items aligned by their baselines go down to the lowest of their row.
        var demands = new List<CssTrackDemand>(count);
        for (var index = 0; index < count; index++)
        {
            var (place, item) = (grid.Items[index], items[index]);
            shims[index] = item.Ascent is { } ascent ? ascents[place.Row] - ascent : 0;
            item.Natural += shims[index];
            var floor = item.Edges.Vertical + item.Edges.MarginTop + item.Edges.MarginBottom;
            var automatic = item.Style.Height.Kind != CssLengthKind.Points && item.Style.MinHeight.IsAuto && item.Box.Image is null;
            demands.Add(new CssTrackDemand(place.Row, place.RowSpan, automatic && item.Style.Overflow != "visible" ? floor : item.Natural, item.Natural, item.Natural, automatic ? floor : null));
        }

        // The rows: in a definite height, else by their content within the container's min-height and max-height.
        var gaps = rowGap * Math.Max(0, grid.Rows.Length - 1);
        double[] Rows(double? available) => CssTrackSizing.Size(grid.Rows, demands, available, rowGap, maxContent: true, stretch: style.AlignContent == "stretch");
        var rows = Rows(height.Definite);
        var total = height.Definite ?? Math.Clamp(rows.Sum() + gaps, height.Min, Math.Max(height.Min, height.Max));
        if (height.Definite is null && Math.Abs(total - rows.Sum() - gaps) > Epsilon)
        {
            rows = Rows(total);
        }
        else if (height.Definite is not null && growth > 0)
        {
            // What the content takes at page breaks is not free space: the rows share out the rest and grow into it below.
            growth = Math.Min(growth, Math.Max(0, total - Rows(null).Sum() - gaps));
            rows = Rows(total - growth);
        }

        var y = PlaceLines(rows, total - (height.Definite is null ? 0 : growth), rowGap, TrackPlaces(style.AlignContent), wrapReverse: false);
        var starting = new List<int>[rows.Length];
        var ending = new List<int>[rows.Length];
        for (var row = 0; row < rows.Length; row++)
        {
            (starting[row], ending[row]) = ([], []);
        }

        for (var index = 0; index < count; index++)
        {
            starting[grid.Items[index].Row].Add(index);
            ending[grid.Items[index].Row + grid.Items[index].RowSpan - 1].Add(index);
        }

        // Top down: the rows on their pages.
        var (tops, bottoms) = (new double[rows.Length], new double[rows.Length]);
        var aligned = new bool[count];
        Array.Fill(aligned, true);
        var (shift, grown, room) = (0.0, 0.0, height.Max - rows.Sum() - gaps);
        for (var row = 0; row < rows.Length; row++)
        {
            var rowTop = top + y[row] + shift;

            // break-before and break-after of the items are the row's, as of a flex line (the first row's may have
            // become the container's, see Breaks).
            if (ForcedBreaks && (row > 0 || !Breaks(box).Before) && !AtPageStart(rowTop)
                && (starting[row].Exists(index => Breaks(items[index].Box).Before) || (row > 0 && ending[row - 1].Exists(index => Breaks(items[index].Box).After))))
            {
                shift += NextPageStart(rowTop) - rowTop;
                rowTop = NextPageStart(rowTop);
            }

            // A row crossing a page break moves whole when it fits on the next page, unless a forced break inside an item
            // breaks it; with it what does not break: a picture, or an item with break-inside: avoid, over all its rows.
            var extent = ForcedBreaks && starting[row].Exists(index => Breaks(items[index].Box).Inside) ? 0 : rows[row];
            foreach (var index in starting[row])
            {
                var unbroken = items[index].Box.Image is not null || (items[index].Style.AvoidBreakInside && !Breaks(items[index].Box).Inside);
                extent = unbroken ? Math.Max(extent, items[index].Natural) : extent;
            }

            if (Page(rowTop) != EndPage(rowTop + extent) && FitsNextPage(extent, rowTop) && !AtPageStart(rowTop))
            {
                shift += NextPageStart(rowTop) - rowTop;
                rowTop = NextPageStart(rowTop);
            }

            tops[row] = rowTop;
            var bottom = rowTop + rows[row];
            var more = 0.0;
            foreach (var index in ending[row])
            {
                var (place, item) = (grid.Items[index], items[index]);
                var itemTop = tops[place.Row];
                var forced = ForcedBreaks && Breaks(item.Box).Inside;
                var crosses = Page(itemTop) != EndPage(Math.Max(bottom, itemTop + item.Natural));
                if (!forced && !crosses)
                {
                    continue;
                }

                // Laid out once to see how far it grows on the pages; what it overflows its area by anyway does not count.
                aligned[index] = false;
                if (_measuring == 0 && item.Box.Image is null
                    && Probe(item.Box, left + x[place.Column], itemTop, item.Target, areas[index], item.Edges with { MarginTop = item.Edges.MarginTop + shims[index] }, item.Clamped ? item.Cross : null) is { } tried)
                {
                    item.Growth = Math.Max(0, tried - item.Natural);
                    var overflow = Math.Max(0, item.Natural - (y[row] + rows[row] - y[place.Row]));
                    more = item.Growth > Epsilon ? Math.Max(more, itemTop + tried - overflow - bottom) : more;
                    if (!crosses && item.Growth <= Epsilon)
                    {
                        // Its breaks fell at a page start: an ordinary item.
                        (aligned[index], item.Unbroken) = (true, true);
                    }
                }
            }

            // A definite height or a max-height holds the growth.
            more = Math.Min(more, Math.Max(0, room - grown));
            (shift, grown) = (shift + more, grown + more);
            bottoms[row] = bottom + more;
        }

        var placed = new List<(FlexItem Item, double X, double Y, double Area, BoxEdges Edges, double? Height)>(count);
        for (var index = 0; index < count; index++)
        {
            var (place, item) = (grid.Items[index], items[index]);
            var (itemStyle, edges) = (item.Style, item.Edges);
            var itemTop = tops[place.Row];
            var area = bottoms[place.Row + place.RowSpan - 1] - itemTop;
            var stretched = item.Box.Image is null && Stretched(item, itemStyle.Height.IsAuto && !itemStyle.Margin[0].IsAuto && !itemStyle.Margin[2].IsAuto,
                area - edges.Vertical - edges.MarginTop - edges.MarginBottom, itemStyle.MinHeight, itemStyle.MaxHeight, edges.Vertical);
            if (item.Box.Image is null && itemStyle.Height.Kind == CssLengthKind.Percent)
            {
                // A percentage height is of the area, which is known by now.
                item.Cross = Math.Max(0, itemStyle.Height.Resolve(area) - (itemStyle.BorderBox ? edges.Vertical : 0));
                stretched = true;
            }

            var (marginLeft, marginRight) = CrossMargins(CrossAlign(Justified(item), false), itemStyle.Margin[3].IsAuto, itemStyle.Margin[1].IsAuto, edges.MarginLeft, edges.MarginRight,
                areas[index] - item.Target - edges.Horizontal - edges.Margins);
            var (marginTop, marginBottom) = item.Ascent is not null ? (edges.MarginTop + shims[index], edges.MarginBottom)
                : !aligned[index] ? (edges.MarginTop, edges.MarginBottom)
                : CrossMargins(CrossAlign(item.Align, false), itemStyle.Margin[0].IsAuto, itemStyle.Margin[2].IsAuto, edges.MarginTop, edges.MarginBottom,
                    area - item.Cross - edges.Vertical - edges.MarginTop - edges.MarginBottom);
            placed.Add((item, left + x[place.Column], itemTop, areas[index], edges with { MarginLeft = marginLeft, MarginRight = marginRight, MarginTop = marginTop, MarginBottom = marginBottom },
                stretched || item.Clamped ? item.Cross : null));
        }

        if (count > 0)
        {
            // The container's baseline: the one the items of its first row share, else its first item's (css-grid-1 §10.6).
            var first = Enumerable.Range(0, count).OrderBy(index => grid.Items[index].Row).ThenBy(index => items[index].Ascent is null).ThenBy(index => grid.Items[index].Column).First();
            FlexBaseline(items[first], placed[first].Y, placed[first].Edges.MarginTop, items[first].Target, items[first].Cross);
        }

        var end = Math.Max(total, rows.Length == 0 ? 0 : bottoms[^1] - top);
        Use(EndPage(top + end));
        if (_measuring == 0)
        {
            // In the order of the document, which the tagged PDF and the text of the page keep.
            foreach (var place in placed.OrderBy(place => place.Item.Index))
            {
                LayoutOwnBox(place.Item.Box, place.X, place.Y, place.Item.Target, place.Area, place.Edges, fixedHeight: place.Height, breaks: !place.Item.Unbroken, growth: place.Item.Growth);
            }
        }

        return end;

        string Justified(FlexItem item) => item.Style.JustifySelf == "auto" ? style.JustifyItems : item.Style.JustifySelf;
    }

    /// <summary>The keyword for <see cref="PlaceLines"/>: the tracks of size auto took the space to stretch already.</summary>
    private static string TrackPlaces(string keyword) => keyword switch
    {
        "normal" or "stretch" or "left" => "start",
        "right" => "end",
        _ => keyword,
    };
}
