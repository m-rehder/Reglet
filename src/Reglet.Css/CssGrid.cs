using System.Globalization;
using System.Text.RegularExpressions;

namespace Reglet;

internal enum CssTrackKind
{
    Length,
    MinContent,
    MaxContent,
    Auto,
    Flex,
    FitContent,
}

/// <summary>One side of a track's size: a length or percentage, a keyword, a factor (<c>fr</c>) or <c>fit-content()</c> with its limit.</summary>
internal readonly record struct CssTrackSize(CssTrackKind Kind, CssLength Length, double Factor = 0);

/// <summary>A track of a grid: its <c>minmax()</c> (css-grid-1 §7.2); a size alone is both sides of it.</summary>
internal readonly record struct CssTrack(CssTrackSize Min, CssTrackSize Max)
{
    private static readonly CssTrackSize AutoSize = new(CssTrackKind.Auto, CssLength.Auto);

    public static CssTrack Auto { get; } = new(AutoSize, AutoSize);

    /// <summary>A track size as written; null when it is none.</summary>
    public static CssTrack? Parse(string word, Func<string, CssLength?> length)
    {
        if (word.StartsWith("minmax(", StringComparison.Ordinal) && word.EndsWith(')') && word.IndexOf(',', StringComparison.Ordinal) is > 0 and var comma)
        {
            return Side(word[7..comma].Trim(), length) is { Kind: not CssTrackKind.Flex } least && Side(word[(comma + 1)..^1].Trim(), length) is { } most ? new CssTrack(least, most) : null;
        }

        if (word.StartsWith("fit-content(", StringComparison.Ordinal) && word.EndsWith(')'))
        {
            return Side(word[12..^1].Trim(), length) is { Kind: CssTrackKind.Length } limit ? new CssTrack(AutoSize, limit with { Kind = CssTrackKind.FitContent }) : null;
        }

        return Side(word, length) is not { } size ? null : size.Kind == CssTrackKind.Flex ? new CssTrack(AutoSize, size) : new CssTrack(size, size);
    }

    private static CssTrackSize? Side(string word, Func<string, CssLength?> length) => word switch
    {
        "auto" => AutoSize,
        "min-content" => new(CssTrackKind.MinContent, CssLength.Auto),
        "max-content" => new(CssTrackKind.MaxContent, CssLength.Auto),

        // Cut at 10^6 as the flex factors are, so a hostile factor gives a big track, not an overflow.
        _ when word.EndsWith("fr", StringComparison.Ordinal) => CssValues.Number(word[..^2]) is >= 0 and var factor ? new(CssTrackKind.Flex, CssLength.Auto, Math.Min(factor, 1_000_000)) : null,
        _ => length(word) is { Kind: CssLengthKind.Points or CssLengthKind.Percent, Value: >= 0 } given ? new(CssTrackKind.Length, given) : null,
    };
}

/// <summary>Tracks in a row and the names of the lines around them (one set of names more than tracks).</summary>
internal sealed class CssTrackSequence
{
    public List<CssTrack> Tracks { get; } = [];

    public List<List<string>> Names { get; } = [[]];

    public void Add(CssTrack track)
    {
        Tracks.Add(track);
        Names.Add([]);
    }

    public void Append(CssTrackSequence other)
    {
        Names[^1].AddRange(other.Names[0]);
        for (var index = 0; index < other.Tracks.Count && Tracks.Count < CssGrid.MaxTracks; index++)
        {
            Add(other.Tracks[index]);
            Names[^1].AddRange(other.Names[index + 1]);
        }
    }
}

/// <summary>
/// A track list (css-grid-1 §7.2): the tracks before and after its <c>repeat(auto-fill | auto-fit)</c>, and the tracks that
/// one repeats (null without one). Names are compared without regard to case.
/// </summary>
internal sealed record CssTrackList(CssTrackSequence Head, CssTrackSequence? Repeat, CssTrackSequence Tail, bool Fit)
{
    /// <summary>A track list as written (lower case); null when it is none or not valid.</summary>
    public static CssTrackList? Parse(string value, Func<string, CssLength?> length)
    {
        var (head, tail) = (new CssTrackSequence(), new CssTrackSequence());
        CssTrackSequence? repeat = null;
        var fit = false;
        return Read(value, head, nested: false) ? new CssTrackList(head, repeat, tail, fit) : null;

        bool Read(string text, CssTrackSequence first, bool nested)
        {
            var inNames = false;
            foreach (var word in Tokens(text))
            {
                var target = repeat is null || nested ? first : tail;
                if (word is "[" or "]")
                {
                    if (inNames == (word == "["))
                    {
                        return false;
                    }

                    inNames = !inNames;
                }
                else if (inNames)
                {
                    target.Names[^1].Add(word);
                }
                else if (word.StartsWith("repeat(", StringComparison.Ordinal) && word.EndsWith(')') && word.IndexOf(',', StringComparison.Ordinal) is > 0 and var comma && !nested)
                {
                    var tracks = new CssTrackSequence();
                    var count = word[7..comma].Trim();
                    if (!Read(word[(comma + 1)..^1], tracks, nested: true) || tracks.Tracks.Count == 0)
                    {
                        return false;
                    }

                    if (count is "auto-fill" or "auto-fit")
                    {
                        if (repeat is not null)
                        {
                            return false;
                        }

                        (repeat, fit) = (tracks, count == "auto-fit");
                    }
                    else if (int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var times) && times > 0)
                    {
                        for (var round = 0; round < times && target.Tracks.Count < CssGrid.MaxTracks; round++)
                        {
                            target.Append(tracks);
                        }
                    }
                    else
                    {
                        return false;
                    }
                }
                else if (CssTrack.Parse(word, length) is { } track)
                {
                    if (target.Tracks.Count < CssGrid.MaxTracks)
                    {
                        target.Add(track);
                    }
                }
                else
                {
                    return false;
                }
            }

            return !inNames;
        }
    }

    /// <summary>The words of a track list, its brackets apart.</summary>
    public static List<string> Tokens(string text) => CssValues.Words(text.Replace("[", " [ ", StringComparison.Ordinal).Replace("]", " ] ", StringComparison.Ordinal));

    public CssTrackSequence Expand(int repetitions)
    {
        var all = new CssTrackSequence();
        all.Append(Head);
        for (var round = 0; Repeat is not null && round < repetitions && all.Tracks.Count < CssGrid.MaxTracks; round++)
        {
            all.Append(Repeat);
        }

        all.Append(Tail);
        return all;
    }

    /// <summary>How often the automatic repeat fits the space (css-grid-1 §7.2.3.2); once without a definite one.</summary>
    public static int Repetitions(CssTrackList? list, double? available, double gap)
    {
        if (list?.Repeat is not { } repeat || available is not { } space)
        {
            return 1;
        }

        double Fixed(CssTrack track) => track.Max.Kind == CssTrackKind.Length ? Math.Max(track.Max.Length.Resolve(space), track.Min.Kind == CssTrackKind.Length ? track.Min.Length.Resolve(space) : 0)
            : track.Min.Kind == CssTrackKind.Length ? track.Min.Length.Resolve(space) : 0;
        var others = list.Head.Tracks.Concat(list.Tail.Tracks).Sum(track => Fixed(track) + gap);
        var each = repeat.Tracks.Sum(track => Fixed(track) + gap);

        // A repeated track takes at least a pixel, so that no division by zero gives endless tracks (§7.2.3.2).
        return (int)Math.Clamp(Math.Floor((space + gap - others + 0.001) / Math.Max(each, CssValues.Pixel)), 1, CssGrid.MaxTracks);
    }
}

/// <summary>A grid line an item names (css-grid-1 §8.3): a number, a name, both, or a <c>span</c> of them; the default is <c>auto</c>.</summary>
internal readonly record struct CssGridLine(int? Number, string? Name, bool Span)
{
    public bool IsAuto => Number is null && Name is null;

    /// <summary>Names a place (not auto, not a span).</summary>
    public bool IsLine => !IsAuto && !Span;

    /// <summary>A line as written; null when it is not valid.</summary>
    public static CssGridLine? Parse(string value)
    {
        int? number = null;
        string? name = null;
        var span = false;
        foreach (var word in CssValues.Words(value))
        {
            if (word == "span" && !span)
            {
                span = true;
            }
            else if (int.TryParse(word, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var given) && number is null)
            {
                number = Math.Clamp(given, -CssGrid.MaxTracks, CssGrid.MaxTracks);
            }
            else if (name is null && (char.IsLetter(word[0]) || word[0] is '_' or '-') && !word.Contains('(', StringComparison.Ordinal))
            {
                name = word;
            }
            else
            {
                return null;
            }
        }

        return number == 0 || (span && (number < 0 || (number is null && name is null))) || (name == "auto" && (span || number is not null)) ? null
            : name == "auto" ? default(CssGridLine) : new CssGridLine(number, name, span);
    }
}

/// <summary>An item in its grid: the first row and column it takes, and how many.</summary>
internal sealed record CssGridItem(CssBlock Box, int Index, int Row, int RowSpan, int Column, int ColumnSpan);

/// <summary>A grid container's items in their places and the tracks they need, explicit and implicit (css-grid-1 §8).</summary>
internal sealed partial class CssGrid
{
    /// <summary>The most explicit tracks, and the farthest line an item can name.</summary>
    public const int MaxTracks = 10_000;

    // Cells looked at while placing the items of one grid.
    private const long MaxSteps = 50_000_000;

    /// <summary>In the order the items show (<c>order</c>); <see cref="CssGridItem.Index"/> is their place in the document.</summary>
    public required List<CssGridItem> Items { get; init; }

    public required CssTrack[] Columns { get; init; }

    public required CssTrack[] Rows { get; init; }

    /// <summary>The rows of <c>grid-template-areas</c> as written; null unless all are as long.</summary>
    public static string[][]? Areas(string value)
    {
        var rows = Strings().Matches(value).Select(match => match.Value[1..^1].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToArray();
        return rows.Length is 0 or > MaxTracks || rows[0].Length is 0 or > MaxTracks || rows.Any(row => row.Length != rows[0].Length) ? null : rows;
    }

    [GeneratedRegex("\"[^\"]*\"|'[^']*'")]
    public static partial Regex Strings();

    /// <summary>Places the items; <paramref name="spend"/> counts the cells they take.</summary>
    public static CssGrid Build(CssBlock box, int columnRepetitions, int rowRepetitions, Action<long> spend)
    {
        var style = box.Style;
        var columns = new Axis(style.GridColumns, columnRepetitions, style.GridAreas, byRow: false);
        var rows = new Axis(style.GridRows, rowRepetitions, style.GridAreas, byRow: true);

        // css-grid-1 §8.5 in the terms of grid-auto-flow: row, where the major axis is the rows; column turns the axes.
        var (major, minor, turned) = style.GridFlowColumn ? (columns, rows, true) : (rows, columns, false);
        var boxes = box.Children.Where(child => !child.OutsideFlex).ToList();
        var items = boxes.Select((child, index) =>
        {
            var lines = child.Style.GridLines;
            var (row, column) = (rows.Resolve(lines[0], lines[2]), columns.Resolve(lines[1], lines[3]));
            return new Place(child, index, turned ? column : row, turned ? row : column);
        }).OrderBy(item => item.Box.Style.Order).ToList();

        // Lines before the first explicit one move everything down by as many tracks.
        var leadMajor = -Math.Min(0, items.Min(item => item.Major.Start) ?? 0);
        var leadMinor = -Math.Min(0, items.Min(item => item.Minor.Start) ?? 0);
        foreach (var item in items)
        {
            item.Major = (item.Major.Start + leadMajor, item.Major.Span);
            item.Minor = (item.Minor.Start + leadMinor, item.Minor.Span);
        }

        var taken = new HashSet<long>();
        var steps = 0L;
        bool Free(int atMajor, int atMinor, Place item)
        {
            for (var i = atMajor; i < atMajor + item.Major.Span; i++)
            {
                for (var j = atMinor; j < atMinor + item.Minor.Span; j++)
                {
                    if (++steps > MaxSteps)
                    {
                        throw new DocumentValidationException("An HTML grid has too many items and tracks.", "html");
                    }

                    if (taken.Contains(((long)i << 32) | (uint)j))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        void Take(Place item, int atMajor, int atMinor)
        {
            spend((long)item.Major.Span * item.Minor.Span);
            (item.Major, item.Minor) = ((atMajor, item.Major.Span), (atMinor, item.Minor.Span));
            for (var i = atMajor; i < atMajor + item.Major.Span; i++)
            {
                for (var j = atMinor; j < atMinor + item.Minor.Span; j++)
                {
                    taken.Add(((long)i << 32) | (uint)j);
                }
            }
        }

        var open = new List<Place>();
        foreach (var item in items.Where(item => item.Major.Start is not null && item.Minor.Start is not null))
        {
            Take(item, item.Major.Start!.Value, item.Minor.Start!.Value);
        }

        // Items that name their row only: the first free columns in it, after those placed there before (unless dense).
        var inRow = new Dictionary<int, int>();
        foreach (var item in items.Where(item => item.Major.Start is not null && item.Minor.Start is null))
        {
            var at = item.Major.Start!.Value;
            var next = style.GridDense ? 0 : inRow.GetValueOrDefault(at);
            while (!Free(at, next, item))
            {
                next++;
            }

            Take(item, at, next);
            inRow[at] = next + item.Minor.Span;
        }

        var width = Math.Max(leadMinor + minor.Count, items.Count == 0 ? 0 : items.Max(item => (item.Minor.Start ?? 0) + item.Minor.Span));

        // The others by the cursor. Dense starts over for each item; as cells only fill up, an item of a size and column
        // seen before goes on where that one was found.
        var (cursorMajor, cursorMinor) = (0, 0);
        var found = new Dictionary<(int, int, int?), (int, int)>();
        foreach (var item in items.Where(item => item.Major.Start is null))
        {
            var shape = (item.Major.Span, item.Minor.Span, item.Minor.Start);
            if (style.GridDense)
            {
                (cursorMajor, cursorMinor) = found.GetValueOrDefault(shape);
            }

            if (item.Minor.Start is { } column)
            {
                cursorMajor += column < cursorMinor ? 1 : 0;
                cursorMinor = column;
                while (!Free(cursorMajor, cursorMinor, item))
                {
                    cursorMajor++;
                }
            }
            else
            {
                while (cursorMinor + item.Minor.Span > width || !Free(cursorMajor, cursorMinor, item))
                {
                    if (++cursorMinor + item.Minor.Span > width)
                    {
                        (cursorMajor, cursorMinor) = (cursorMajor + 1, 0);
                    }
                }
            }

            Take(item, cursorMajor, cursorMinor);
            found[shape] = (cursorMajor, cursorMinor);
        }

        var height = Math.Max(leadMajor + major.Count, items.Count == 0 ? 0 : items.Max(item => item.Major.Start!.Value + item.Major.Span));
        var (majorTracks, majorMap) = major.Tracks(turned ? style.GridAutoColumns : style.GridAutoRows, leadMajor, height, items.Select(item => item.Major));
        var (minorTracks, minorMap) = minor.Tracks(turned ? style.GridAutoRows : style.GridAutoColumns, leadMinor, width, items.Select(item => item.Minor));
        return new CssGrid
        {
            Columns = turned ? majorTracks : minorTracks,
            Rows = turned ? minorTracks : majorTracks,
            Items = [.. items.Select(item =>
            {
                var (m, n) = (majorMap[item.Major.Start!.Value], minorMap[item.Minor.Start!.Value]);
                return turned ? new CssGridItem(item.Box, item.Index, n, item.Minor.Span, m, item.Major.Span) : new CssGridItem(item.Box, item.Index, m, item.Major.Span, n, item.Minor.Span);
            })],
        };
    }

    private sealed class Place(CssBlock box, int index, (int? Start, int Span) major, (int? Start, int Span) minor)
    {
        public CssBlock Box { get; } = box;

        public int Index { get; } = index;

        public (int? Start, int Span) Major { get; set; } = major;

        public (int? Start, int Span) Minor { get; set; } = minor;
    }

    /// <summary>The explicit tracks and named lines of one axis.</summary>
    private sealed class Axis
    {
        private readonly CssTrackSequence _explicit;
        private readonly Dictionary<string, List<int>> _lines = new(StringComparer.Ordinal);

        // The tracks of auto-fit, which go when no item stands in them.
        private readonly (int From, int To) _fitted;

        public Axis(CssTrackList? list, int repetitions, string[][]? areas, bool byRow)
        {
            _explicit = list?.Expand(repetitions) ?? new CssTrackSequence();
            _fitted = list is { Fit: true, Repeat: { } repeat } ? (list.Head.Tracks.Count, Math.Min(_explicit.Tracks.Count, list.Head.Tracks.Count + repeat.Tracks.Count * repetitions)) : default;
            for (var line = 0; line < _explicit.Names.Count; line++)
            {
                foreach (var name in _explicit.Names[line])
                {
                    Name(name, line);
                }
            }

            Count = _explicit.Tracks.Count;
            if (areas is not null)
            {
                Count = Math.Max(Count, byRow ? areas.Length : areas[0].Length);
                var extents = new Dictionary<string, (int From, int To)>(StringComparer.Ordinal);
                for (var row = 0; row < areas.Length; row++)
                {
                    for (var column = 0; column < areas[row].Length; column++)
                    {
                        var at = byRow ? row : column;
                        var known = extents.GetValueOrDefault(areas[row][column], (at, at));
                        extents[areas[row][column]] = (Math.Min(known.Item1, at), Math.Max(known.Item2, at));
                    }
                }

                foreach (var (name, (from, to)) in extents.Where(area => area.Key[0] != '.'))
                {
                    Name(name + "-start", from);
                    Name(name + "-end", to + 1);
                }
            }

            foreach (var lines in _lines.Values)
            {
                lines.Sort();
            }

            void Name(string name, int line)
            {
                if (!_lines.TryGetValue(name, out var lines))
                {
                    _lines[name] = lines = [];
                }

                lines.Add(line);
            }
        }

        public int Count { get; }

        /// <summary>The first track and the number of tracks between two lines (css-grid-1 §8.3); no start when they leave it open.</summary>
        public (int? Start, int Span) Resolve(CssGridLine start, CssGridLine end)
        {
            end = start.Span && end.Span ? default : end;
            if (!start.IsLine && !end.IsLine)
            {
                var span = start.Span ? start : end;
                return (null, span.Name is null ? span.Number ?? 1 : 1);
            }

            var from = start.IsLine ? Line(start, "-start") : 0;
            var to = end.IsLine ? Line(end, "-end") : 0;
            if (!end.IsLine)
            {
                to = !end.Span ? from + 1 : end.Name is null ? from + end.Number!.Value : Next(end, from, 1);
            }
            else if (!start.IsLine)
            {
                from = !start.Span ? to - 1 : start.Name is null ? to - start.Number!.Value : Next(start, to, -1);
            }

            (from, to) = from > to ? (to, from) : (from, to);
            return (from, Math.Max(1, to - from));
        }

        private int Line(CssGridLine line, string side)
        {
            if (line.Name is not { } name)
            {
                return line.Number!.Value > 0 ? line.Number.Value - 1 : Count + 1 + line.Number.Value;
            }

            if (line.Number is null && _lines.TryGetValue(name + side, out var area))
            {
                return area[0];
            }

            // All implicit lines count as having the name.
            var lines = _lines.GetValueOrDefault(name) ?? [];
            var number = line.Number ?? 1;
            return number > 0 ? (number <= lines.Count ? lines[number - 1] : Count + number - lines.Count)
                : -number <= lines.Count ? lines[lines.Count + number] : number + lines.Count;
        }

        /// <summary>The line a span of a name reaches from another line, forwards or backwards.</summary>
        private int Next(CssGridLine span, int from, int direction)
        {
            var lines = (_lines.GetValueOrDefault(span.Name!) ?? []).Where(line => direction > 0 ? line > from : line < from).ToList();
            var number = span.Number ?? 1;
            return number > lines.Count ? (direction > 0 ? Math.Max(Count, from) + number - lines.Count : Math.Min(0, from) - number + lines.Count)
                : direction > 0 ? lines[number - 1] : lines[^number];
        }

        /// <summary>The tracks of the axis with the implicit ones around the explicit, and where each track went (empty ones of auto-fit go).</summary>
        public (CssTrack[] Tracks, int[] Map) Tracks(IReadOnlyList<CssTrack> implicitTracks, int lead, int count, IEnumerable<(int? Start, int Span)> items)
        {
            var used = new int[count + 1];
            if (_fitted.To > _fitted.From)
            {
                foreach (var (start, span) in items)
                {
                    used[start!.Value]++;
                    used[start.Value + span]--;
                }
            }

            var (tracks, map, inside) = (new List<CssTrack>(count), new int[count], 0);
            for (var index = 0; index < count; index++)
            {
                inside += used[index];
                map[index] = tracks.Count;
                var at = index - lead;
                if (at >= _fitted.From && at < _fitted.To && inside == 0)
                {
                    continue;
                }

                var n = implicitTracks.Count;
                tracks.Add(at >= 0 && at < _explicit.Tracks.Count ? _explicit.Tracks[at] : implicitTracks[at < 0 ? ((at % n) + n) % n : (at - _explicit.Tracks.Count) % n]);
            }

            return ([.. tracks], map);
        }
    }
}

/// <summary>
/// What an item asks of the tracks it stands in: its outer minimum, min-content and max-content sizes, and its size
/// without content (<see cref="Floor"/>) when the minimum is automatic (css-grid-1 §6.6), null when it is given.
/// </summary>
internal readonly record struct CssTrackDemand(int Start, int Span, double Minimum, double Min, double Max, double? Floor);

/// <summary>The sizes of the tracks of one axis (css-grid-1 §11).</summary>
internal static class CssTrackSizing
{
    /// <param name="tracks">The tracks.</param>
    /// <param name="items">The items' demands.</param>
    /// <param name="available">The space of the axis; null for one that is sized by its content.</param>
    /// <param name="gap">The gap between two tracks.</param>
    /// <param name="maxContent">Without a space: the tracks at their largest content, else at their smallest.</param>
    /// <param name="stretch">Tracks of size auto share what is left of the space.</param>
    public static double[] Size(CssTrack[] tracks, List<CssTrackDemand> items, double? available, double gap, bool maxContent, bool stretch)
    {
        var n = tracks.Length;
        var (least, most) = (new CssTrackKind[n], new CssTrackKind[n]);
        var (size, limit, cap) = (new double[n], new double[n], new double[n]);

        // A percentage of an unknown size is auto.
        CssTrackKind Kind(CssTrackSize side) => side.Length.Kind == CssLengthKind.Percent && available is null ? CssTrackKind.Auto : side.Kind;
        for (var t = 0; t < n; t++)
        {
            (least[t], most[t]) = (Kind(tracks[t].Min), Kind(tracks[t].Max));
            size[t] = least[t] == CssTrackKind.Length ? tracks[t].Min.Length.Resolve(available ?? 0) : 0;
            cap[t] = most[t] == CssTrackKind.FitContent ? tracks[t].Max.Length.Resolve(available ?? 0) : double.PositiveInfinity;
            limit[t] = most[t] == CssTrackKind.Length ? Math.Max(size[t], tracks[t].Max.Length.Resolve(available ?? 0)) : double.PositiveInfinity;
        }

        bool Intrinsic(CssTrackKind kind) => kind is not (CssTrackKind.Length or CssTrackKind.Flex);
        var crossing = new List<CssTrackDemand>();
        var spanning = new List<CssTrackDemand>();
        var grown = new double[n];
        Array.Fill(grown, -1);
        foreach (var given in items)
        {
            var (flex, fixedMost) = (false, 0.0);
            for (var t = given.Start; t < given.Start + given.Span; t++)
            {
                flex |= most[t] == CssTrackKind.Flex;
                fixedMost += most[t] == CssTrackKind.Length ? limit[t] : double.PositiveInfinity;
            }

            // The automatic minimum: none across flexible tracks, and no more than fixed tracks hold.
            var item = given.Floor is not { } floor ? given
                : given with { Minimum = given.Span > 1 && flex ? floor : Math.Min(given.Minimum, Math.Max(floor, fixedMost + gap * (given.Span - 1))) };
            if (item.Span > 1)
            {
                (flex ? crossing : spanning).Add(item);
                continue;
            }

            var only = item.Start;
            size[only] = Math.Max(size[only], least[only] switch
            {
                CssTrackKind.MinContent => item.Min,
                CssTrackKind.MaxContent => item.Max,
                CssTrackKind.Auto => item.Minimum,
                _ => 0,
            });
            if (Intrinsic(most[only]))
            {
                grown[only] = Math.Max(grown[only], most[only] == CssTrackKind.MinContent ? item.Min : Math.Min(item.Max, cap[only]));
            }
        }

        for (var t = 0; t < n; t++)
        {
            limit[t] = Math.Max(size[t], grown[t] >= 0 ? grown[t] : limit[t]);
        }

        // Planned growth of a step, -1 for a track it does not touch; limits made finite in the last step may still grow freely.
        var planned = new double[n];
        var open = new bool[n];
        foreach (var group in spanning.GroupBy(item => item.Span).OrderBy(group => group.Key))
        {
            Grow(group, item => item.Minimum, t => Intrinsic(least[t]), limits: false);
            Grow(group, item => item.Min, t => least[t] is CssTrackKind.MinContent or CssTrackKind.MaxContent, limits: false);
            Grow(group, item => item.Max, t => least[t] == CssTrackKind.MaxContent, limits: false);
            Grow(group, item => item.Min, t => Intrinsic(most[t]), limits: true);
            Grow(group, item => item.Max, t => Intrinsic(most[t]) && most[t] != CssTrackKind.MinContent, limits: true);
        }

        // Items across flexible tracks grow those alone, by their factors.
        Grow(crossing, item => item.Minimum, t => most[t] == CssTrackKind.Flex && Intrinsic(least[t]), limits: false, byFactor: true);
        Grow(crossing, item => item.Min, t => most[t] == CssTrackKind.Flex && least[t] is CssTrackKind.MinContent or CssTrackKind.MaxContent, limits: false, byFactor: true);
        for (var t = 0; t < n; t++)
        {
            limit[t] = double.IsPositiveInfinity(limit[t]) ? size[t] : Math.Max(size[t], Math.Min(limit[t], Math.Max(cap[t], size[t])));
        }

        // Maximise (§11.6), then the flexible tracks (§11.7), then stretch those of size auto (§11.8).
        var gaps = gap * Math.Max(0, n - 1);
        if (available is { } space)
        {
            Share(Enumerable.Range(0, n).ToList(), space - gaps - size.Sum(), t => limit[t] - size[t], (t, more) => size[t] += more);
            Flex(Fraction(0, n, space - gaps));
            var auto = Enumerable.Range(0, n).Where(t => most[t] == CssTrackKind.Auto).ToList();
            var free = space - gaps - size.Sum();
            if (stretch && free > 0)
            {
                auto.ForEach(t => size[t] += free / auto.Count);
            }
        }
        else if (maxContent)
        {
            for (var t = 0; t < n; t++)
            {
                size[t] = limit[t];
            }

            var fraction = 0.0;
            for (var t = 0; t < n; t++)
            {
                fraction = most[t] == CssTrackKind.Flex ? Math.Max(fraction, size[t] / Math.Max(1, tracks[t].Max.Factor)) : fraction;
            }

            foreach (var item in items)
            {
                var flexible = false;
                for (var t = item.Start; t < item.Start + item.Span && !flexible; t++)
                {
                    flexible = most[t] == CssTrackKind.Flex;
                }

                fraction = flexible ? Math.Max(fraction, Fraction(item.Start, item.Span, item.Max - gap * (item.Span - 1))) : fraction;
            }

            Flex(fraction);
        }

        return size;

        void Flex(double fraction)
        {
            for (var t = 0; t < n; t++)
            {
                size[t] = most[t] == CssTrackKind.Flex ? Math.Max(size[t], fraction * tracks[t].Max.Factor) : size[t];
            }
        }

        // The size of one fr (§11.7.1): flexible tracks whose content is larger than their share count as fixed.
        double Fraction(int start, int count, double room)
        {
            var flexible = new List<int>();
            for (var t = start; t < start + count; t++)
            {
                if (most[t] == CssTrackKind.Flex && tracks[t].Max.Factor > 0)
                {
                    flexible.Add(t);
                }
                else
                {
                    room -= size[t];
                }
            }

            var factors = flexible.Sum(t => tracks[t].Max.Factor);
            foreach (var t in flexible.OrderByDescending(t => size[t] / tracks[t].Max.Factor))
            {
                var factor = tracks[t].Max.Factor;
                if (size[t] <= room / Math.Max(1, factors) * factor)
                {
                    break;
                }

                (room, factors) = (room - size[t], factors - factor);
            }

            return factors > 1e-9 ? Math.Max(0, room / Math.Max(1, factors)) : 0;
        }

        // Distributes what the items ask beyond the tracks they span (§11.5.1) to the affected tracks: up to their limits
        // first, then beyond. Items of one step are taken together: each track grows by the most one of them asks.
        void Grow(IEnumerable<CssTrackDemand> group, Func<CssTrackDemand, double> demand, Func<int, bool> affects, bool limits, bool byFactor = false)
        {
            Array.Fill(planned, -1);
            foreach (var item in group)
            {
                var affected = new List<int>();
                var free = demand(item) - gap * (item.Span - 1);
                for (var t = item.Start; t < item.Start + item.Span; t++)
                {
                    free -= limits && !double.IsPositiveInfinity(limit[t]) ? limit[t] : size[t];
                    if (affects(t))
                    {
                        affected.Add(t);
                    }
                }

                affected.ForEach(t => planned[t] = Math.Max(planned[t], 0));
                if (free <= 0 || affected.Count == 0)
                {
                    continue;
                }

                var share = affected.ToDictionary(t => t, _ => 0.0);
                void Add(int t, double more) => share[t] += more;
                var factors = byFactor ? affected.Sum(t => tracks[t].Max.Factor) : 0;
                if (factors > 0)
                {
                    affected.ForEach(t => Add(t, free * tracks[t].Max.Factor / factors));
                }
                else
                {
                    free = Share(affected, free, t => !limits ? limit[t] - size[t] : double.IsPositiveInfinity(limit[t]) ? cap[t] - size[t] : open[t] ? cap[t] - limit[t] : 0, Add);
                    var beyond = limits ? affected : affected.Where(t => Intrinsic(most[t])).ToList();

                    // Beyond the limits without end, but fit-content() ends at its own.
                    Share(beyond.Count > 0 ? beyond : affected, free, t => limits ? cap[t] - share[t] - (double.IsPositiveInfinity(limit[t]) ? size[t] : limit[t]) : double.PositiveInfinity, Add);
                }

                foreach (var (t, more) in share)
                {
                    planned[t] = Math.Max(planned[t], more);
                }
            }

            for (var t = 0; t < n; t++)
            {
                if (limits)
                {
                    var infinite = double.IsPositiveInfinity(limit[t]);
                    open[t] = infinite && planned[t] >= 0;
                    limit[t] = planned[t] < 0 ? limit[t] : (infinite ? size[t] : limit[t]) + planned[t];
                }
                else if (planned[t] > 0)
                {
                    size[t] += planned[t];
                    limit[t] = Math.Max(limit[t], size[t]);
                }
            }
        }
    }

    /// <summary>Shares space out equally, no track beyond its room; returns what is left.</summary>
    private static double Share(List<int> tracks, double space, Func<int, double> room, Action<int, double> add)
    {
        if (space <= 0)
        {
            return 0;
        }

        var left = tracks.Count;
        foreach (var (track, most) in tracks.Select(track => (Track: track, Room: Math.Max(0, room(track)))).OrderBy(entry => entry.Room))
        {
            var more = Math.Min(most, space / left--);
            space -= more;
            add(track, more);
        }

        return space;
    }
}
