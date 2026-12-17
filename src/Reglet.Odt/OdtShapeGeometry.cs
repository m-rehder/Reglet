using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Reglet;

/// <summary>
/// The outlines of ODF drawing objects as the steps of a <see cref="ShapeKind.Freeform"/>: <c>svg:d</c>, <c>draw:points</c>
/// and the <c>draw:enhanced-geometry</c> of a custom shape with its equations (ODF 1.3 part 3, 19.145 and 19.171), and the
/// place <c>draw:transform</c> gives a shape.
/// </summary>
internal static partial class OdtShapeGeometry
{
    /// <summary>The share of the radius at which the control points of a quarter ellipse lie.</summary>
    private const double Quarter = 0.5522847498;

    private static readonly XNamespace Draw = OdtNamespaces.Draw;
    private static readonly XNamespace Svg = OdtNamespaces.Svg;

    /// <summary>Collects steps in the coordinates of a view box.</summary>
    private sealed class Outline
    {
        private readonly List<(ShapePathCommand Command, double X, double Y, double X1, double Y1, double X2, double Y2)> _steps = [];

        public double X { get; private set; }

        public double Y { get; private set; }

        private (double X, double Y) _start;

        public void Move(double x, double y)
        {
            _start = (x, y);
            Add(ShapePathCommand.MoveTo, x, y);
        }

        public void Line(double x, double y) => Add(ShapePathCommand.LineTo, x, y);

        public void Curve(double x1, double y1, double x2, double y2, double x, double y) => Add(ShapePathCommand.CubicTo, x, y, x1, y1, x2, y2);

        public void Quadratic(double cx, double cy, double x, double y)
            => Curve(X + (2 * (cx - X) / 3), Y + (2 * (cy - Y) / 3), x + (2 * (cx - x) / 3), y + (2 * (cy - y) / 3), x, y);

        public void Close()
        {
            Add(ShapePathCommand.Close, _start.X, _start.Y);
        }

        /// <summary>An arc of the ellipse around (cx, cy); the angles count clockwise on the page, in radians.</summary>
        public void Arc(double cx, double cy, double rx, double ry, double start, double sweep, bool move)
        {
            double x = cx + (rx * Math.Cos(start)), y = cy + (ry * Math.Sin(start));
            if (move)
            {
                Move(x, y);
            }
            else
            {
                Line(x, y);
            }

            sweep = Math.Clamp(sweep, -2 * Math.PI, 2 * Math.PI);
            var parts = Math.Max(1, (int)Math.Ceiling((Math.Abs(sweep) / (Math.PI / 2)) - 1e-9));
            var step = sweep / parts;
            var reach = 4.0 / 3.0 * Math.Tan(step / 4);
            for (var part = 0; part < parts; part++)
            {
                double from = start + (part * step), to = from + step;
                Curve(
                    cx + (rx * (Math.Cos(from) - (reach * Math.Sin(from)))), cy + (ry * (Math.Sin(from) + (reach * Math.Cos(from)))),
                    cx + (rx * (Math.Cos(to) + (reach * Math.Sin(to)))), cy + (ry * (Math.Sin(to) - (reach * Math.Cos(to)))),
                    cx + (rx * Math.Cos(to)), cy + (ry * Math.Sin(to)));
            }
        }

        private void Add(ShapePathCommand command, double x, double y, double x1 = 0, double y1 = 0, double x2 = 0, double y2 = 0)
        {
            (X, Y) = (x, y);
            _steps.Add((command, x, y, x1, y1, x2, y2));
        }

        /// <summary>The start and the box around all points, control points included; null without any.</summary>
        public (double StartX, double StartY, double Left, double Top, double Right, double Bottom)? Bounds()
        {
            if (_steps.Count == 0)
            {
                return null;
            }

            var points = _steps.SelectMany(step => step.Command == ShapePathCommand.CubicTo
                ? new[] { (step.X, step.Y), (X: step.X1, Y: step.Y1), (X: step.X2, Y: step.Y2) } : [(step.X, step.Y)]).ToList();
            return (_steps[0].X, _steps[0].Y, points.Min(point => point.X), points.Min(point => point.Y), points.Max(point => point.X), points.Max(point => point.Y));
        }

        /// <summary>The steps scaled from the view box to the size of the shape; null without any or with a value out of range.</summary>
        public List<ShapePathStep>? Scale(double[] box, Length width, Length height, bool mirrorX = false, bool mirrorY = false)
        {
            Length AtX(double x) => Length.FromPoints((mirrorX ? box[2] - (x - box[0]) : x - box[0]) * width.Points / box[2]);
            Length AtY(double y) => Length.FromPoints((mirrorY ? box[3] - (y - box[1]) : y - box[1]) * height.Points / box[3]);
            if (_steps.Count == 0 || _steps[0].Command != ShapePathCommand.MoveTo
                || _steps.Any(step => !(Math.Abs(step.X) + Math.Abs(step.Y) + Math.Abs(step.X1) + Math.Abs(step.Y1) + Math.Abs(step.X2) + Math.Abs(step.Y2) < 1e12)))
            {
                return null;
            }

            return [.. _steps.Select(step => step.Command switch
            {
                ShapePathCommand.Close => new ShapePathStep(step.Command, Length.Zero, Length.Zero),
                ShapePathCommand.CubicTo => new ShapePathStep(step.Command, AtX(step.X), AtY(step.Y), AtX(step.X1), AtY(step.Y1), AtX(step.X2), AtY(step.Y2)),
                _ => new ShapePathStep(step.Command, AtX(step.X), AtY(step.Y)),
            })];
        }
    }

    /// <summary>The outline of <c>draw:path</c>, <c>draw:polygon</c> or <c>draw:polyline</c>; null when it cannot be read.</summary>
    public static List<ShapePathStep>? Path(XElement element, Length width, Length height)
    {
        if (Box((string?)element.Attribute(Svg + "viewBox")) is not { } box || box[2] <= 0 || box[3] <= 0)
        {
            return null;
        }

        var outline = new Outline();
        if (element.Attribute(Draw + "points") is { } points)
        {
            var values = Numbers(points.Value);
            for (var index = 0; index + 1 < values.Length; index += 2)
            {
                if (index == 0)
                {
                    outline.Move(values[0], values[1]);
                }
                else
                {
                    outline.Line(values[index], values[index + 1]);
                }
            }

            if (element.Name.LocalName == "polygon" && values.Length > 1)
            {
                outline.Close();
            }
        }
        else if (!ReadSvgPath((string?)element.Attribute(Svg + "d") ?? string.Empty, outline))
        {
            return null;
        }

        return outline.Scale(box, width, height);
    }

    /// <summary>
    /// The way of a connector that is not straight and the box around it, in points: LibreOffice writes it in <c>svg:d</c> in
    /// hundredths of a millimetre. Null without one that leads from the start to the end of the connector.
    /// </summary>
    public static ((double X, double Y, double Width, double Height, double Rotation) Place, List<ShapePathStep> Steps)? Connector(XElement element)
    {
        double? End(string name) => OdtDocumentReader.ParseLength((string?)element.Attribute(Svg + name))?.Points;
        var outline = new Outline();
        if (element.Name.LocalName != "connector" || element.Attribute(Svg + "d") is not { } data
            || End("x1") is not { } x1 || End("y1") is not { } y1 || End("x2") is not { } x2 || End("y2") is not { } y2
            || !ReadSvgPath(data.Value, outline) || outline.Bounds() is not { } bounds)
        {
            return null;
        }

        double toX = x1 + ((outline.X - bounds.StartX) / Hundredths), toY = y1 + ((outline.Y - bounds.StartY) / Hundredths);
        double width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
        if (!(Math.Abs(toX - x2) < 1 && Math.Abs(toY - y2) < 1)
            || outline.Scale([bounds.Left, bounds.Top, Math.Max(width, 1e-6), Math.Max(height, 1e-6)], Length.FromPoints(width / Hundredths), Length.FromPoints(height / Hundredths)) is not { } steps)
        {
            return null;
        }

        return ((x1 + ((bounds.Left - bounds.StartX) / Hundredths), y1 + ((bounds.Top - bounds.StartY) / Hundredths), width / Hundredths, height / Hundredths, 0), steps);
    }

    /// <summary>Reads SVG path data without elliptical arcs, which no ODF writer uses here; false for anything else.</summary>
    private static bool ReadSvgPath(string data, Outline outline)
    {
        var tokens = SvgToken().Matches(data);
        var index = 0;
        var (lastX, lastY) = (0.0, 0.0);
        var last = ' ';
        while (index < tokens.Count)
        {
            var name = tokens[index++].Value[0];
            var command = char.ToUpperInvariant(name);
            if (command == 'Z')
            {
                outline.Close();
                last = command;
                continue;
            }

            var count = command switch { 'M' or 'L' or 'T' => 2, 'H' or 'V' => 1, 'S' or 'Q' => 4, 'C' => 6, _ => 0 };
            if (count == 0)
            {
                return false;
            }

            var first = true;
            do
            {
                var p = new double[count];
                for (var i = 0; i < count; i++)
                {
                    if (index >= tokens.Count || !double.TryParse(tokens[index++].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out p[i]))
                    {
                        return false;
                    }

                    if (name != command)
                    {
                        p[i] += command == 'V' || (command != 'H' && i % 2 == 1) ? outline.Y : outline.X;
                    }
                }

                // The control point of a smooth curve mirrors the last one of a curve of the same kind before it.
                var smooth = last is 'C' or 'S' && command == 'S' || last is 'Q' or 'T' && command == 'T';
                var (mirrorX, mirrorY) = smooth ? ((2 * outline.X) - lastX, (2 * outline.Y) - lastY) : (outline.X, outline.Y);
                switch (command)
                {
                    case 'M' when first:
                        outline.Move(p[0], p[1]);
                        break;
                    case 'M' or 'L':
                        outline.Line(p[0], p[1]);
                        break;
                    case 'H':
                        outline.Line(p[0], outline.Y);
                        break;
                    case 'V':
                        outline.Line(outline.X, p[0]);
                        break;
                    case 'C':
                        (lastX, lastY) = (p[2], p[3]);
                        outline.Curve(p[0], p[1], p[2], p[3], p[4], p[5]);
                        break;
                    case 'S':
                        (lastX, lastY) = (p[0], p[1]);
                        outline.Curve(mirrorX, mirrorY, p[0], p[1], p[2], p[3]);
                        break;
                    case 'Q':
                        (lastX, lastY) = (p[0], p[1]);
                        outline.Quadratic(p[0], p[1], p[2], p[3]);
                        break;
                    default:
                        (lastX, lastY) = (mirrorX, mirrorY);
                        outline.Quadratic(mirrorX, mirrorY, p[0], p[1]);
                        break;
                }

                last = command;
                first = false;
            }
            while (index < tokens.Count && !char.IsAsciiLetter(tokens[index].Value[0]));
        }

        return true;
    }

    /// <summary>The outline of a custom shape and whether it is filled; null when its path cannot be read.</summary>
    // shortcut: the stretch points of a shape are not used, so its corners are stretched with it; add them when that shows.
    public static (List<ShapePathStep> Steps, bool Filled)? Enhanced(XElement geometry, Length width, Length height)
    {
        var box = Box((string?)geometry.Attribute(Svg + "viewBox")) ?? [0, 0, 0, 0];
        if (box[2] <= 0 || box[3] <= 0)
        {
            // Shapes from Office Open XML have no view box: their path counts in its own size or in hundredths of a millimetre.
            var own = Numbers((string?)geometry.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "sub-view-size"));
            box = own is [> 0, > 0, ..] ? [0, 0, own[0], own[1]] : [0, 0, width.Points * Hundredths, height.Points * Hundredths];
        }

        var formulas = new Formulas(geometry, box, width.Points * Hundredths, height.Points * Hundredths);
        var tokens = EnhancedToken().Matches((string?)geometry.Attribute(Draw + "enhanced-path") ?? string.Empty);
        var outline = new Outline();
        var index = 0;
        bool filled = false, unfilled = false, drawn = false;
        while (index < tokens.Count)
        {
            var command = tokens[index++].Value;
            switch (command)
            {
                case "Z":
                    outline.Close();
                    continue;
                case "F":
                    unfilled = true;
                    continue;
                case "S":
                    continue;
                case "N":
                    filled |= drawn && !unfilled;
                    drawn = unfilled = false;
                    continue;
            }

            var count = command switch { "M" or "L" or "X" or "Y" => 2, "Q" => 4, "C" or "T" or "U" => 6, "A" or "B" or "W" or "V" => 8, _ => 0 };
            if (count == 0)
            {
                return null;
            }

            drawn = true;
            var pass = 0;
            do
            {
                var p = new double[count];
                for (var i = 0; i < count; i++)
                {
                    if (index >= tokens.Count || !double.IsFinite(p[i] = formulas.Value(tokens[index++].Value)))
                    {
                        return null;
                    }
                }

                switch (command)
                {
                    case "M" when pass == 0:
                        outline.Move(p[0], p[1]);
                        break;
                    case "M" or "L":
                        outline.Line(p[0], p[1]);
                        break;
                    case "C":
                        outline.Curve(p[0], p[1], p[2], p[3], p[4], p[5]);
                        break;
                    case "Q":
                        outline.Quadratic(p[0], p[1], p[2], p[3]);
                        break;
                    case "X" or "Y":
                        // A quarter ellipse that leaves along the x axis (X) or the y axis (Y); further ones take turns.
                        var (x, y) = (outline.X, outline.Y);
                        if ((command == "X") == (pass % 2 == 0))
                        {
                            outline.Curve(x + (Quarter * (p[0] - x)), y, p[0], p[1] + (Quarter * (y - p[1])), p[0], p[1]);
                        }
                        else
                        {
                            outline.Curve(x, y + (Quarter * (p[1] - y)), p[0] + (Quarter * (x - p[0])), p[1], p[0], p[1]);
                        }

                        break;
                    case "T" or "U":
                        outline.Arc(p[0], p[1], p[2], p[3], p[4] * Math.PI / 180, (p[5] - p[4]) * Math.PI / 180, move: command == "U");
                        break;
                    default:
                        // The box of the ellipse and the directions of the start and the end; A and B run against the clock.
                        double cx = (p[0] + p[2]) / 2, cy = (p[1] + p[3]) / 2, rx = Math.Abs(p[2] - p[0]) / 2, ry = Math.Abs(p[3] - p[1]) / 2;
                        if (rx == 0 || ry == 0)
                        {
                            return null;
                        }

                        var start = Math.Atan2((p[5] - cy) / ry, (p[4] - cx) / rx);
                        var sweep = Math.Atan2((p[7] - cy) / ry, (p[6] - cx) / rx) - start;
                        var clockwise = command is "W" or "V";
                        sweep += clockwise && sweep <= 0 ? 2 * Math.PI : !clockwise && sweep >= 0 ? -2 * Math.PI : 0;
                        outline.Arc(cx, cy, rx, ry, start, sweep, move: command is "B" or "V");
                        break;
                }

                pass++;
            }
            while (index < tokens.Count && !IsCommand(tokens[index].Value));
        }

        bool Is(string name) => (string?)geometry.Attribute(Draw + name) == "true";
        return outline.Scale(box, width, height, Is("mirror-horizontal"), Is("mirror-vertical")) is { } steps
            ? (steps, filled || (drawn && !unfilled))
            : null;

        static bool IsCommand(string token) => token.Length == 1 && char.IsAsciiLetterUpper(token[0]);
    }

    /// <summary>Hundredths of a millimetre per point.</summary>
    private const double Hundredths = 2540.0 / 72.0;

    /// <summary>
    /// The place of a shape with <c>draw:transform</c>: its unturned box and the clockwise rotation in degrees about its
    /// centre. Null for a transform that cannot be read; a slant is left out and <paramref name="exact"/> false.
    /// </summary>
    public static (double X, double Y, double Width, double Height, double Rotation)? Transform(
        string transform, double width, double height, Func<string, double?> length, out bool exact)
    {
        exact = true;
        double a = 1, b = 0, c = 0, d = 1, e = 0, f = 0;
        var rest = TransformStep().Replace(transform, string.Empty).Trim(' ', ',');
        var steps = TransformStep().Matches(transform);
        if (steps.Count == 0 || rest.Length > 0)
        {
            return null;
        }

        foreach (Match step in steps)
        {
            var values = step.Groups[2].Value.Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries);
            double Number(int index, double missing)
                => index >= values.Length ? missing : double.TryParse(values[index], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : double.NaN;
            double Distance(int index) => index >= values.Length ? 0 : length(values[index]) ?? double.NaN;
            (double A, double B, double C, double D, double E, double F) next;
            switch (step.Groups[1].Value)
            {
                case "rotate":
                    // ODF turns against the clock.
                    var (sin, cos) = Math.SinCos(-Number(0, double.NaN));
                    next = (cos, sin, -sin, cos, 0, 0);
                    break;
                case "translate":
                    next = (1, 0, 0, 1, Distance(0), Distance(1));
                    break;
                case "scale":
                    next = (Number(0, double.NaN), 0, 0, Number(1, Number(0, double.NaN)), 0, 0);
                    break;
                case "skewX" or "skewY":
                    exact &= Math.Abs(Number(0, double.NaN)) < 0.01;
                    continue;
                default:
                    next = (Number(0, double.NaN), Number(1, double.NaN), Number(2, double.NaN), Number(3, double.NaN), Distance(4), Distance(5));
                    break;
            }

            // The steps work on the shape one after the other, from left to right.
            (a, b, c, d, e, f) = (
                (next.A * a) + (next.C * b), (next.B * a) + (next.D * b),
                (next.A * c) + (next.C * d), (next.B * c) + (next.D * d),
                (next.A * e) + (next.C * f) + next.E, (next.B * e) + (next.D * f) + next.F);
        }

        double newWidth = width * Math.Sqrt((a * a) + (b * b)), newHeight = height * Math.Sqrt((c * c) + (d * d));
        double centerX = (a * width / 2) + (c * height / 2) + e, centerY = (b * width / 2) + (d * height / 2) + f;
        var rotation = Math.Atan2(b, a) * 180 / Math.PI;
        return double.IsFinite(newWidth + newHeight + centerX + centerY + rotation)
            ? (centerX - (newWidth / 2), centerY - (newHeight / 2), newWidth, newHeight, rotation)
            : null;
    }

    private static double[] Numbers(string? text)
        => [.. (text ?? string.Empty).Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(part => double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : double.NaN)];

    private static double[]? Box(string? viewBox) => Numbers(viewBox) is { Length: 4 } box && box.All(double.IsFinite) ? box : null;

    /// <summary>The values of the equations, modifiers and names a custom shape path refers to; NaN for anything invalid.</summary>
    private sealed class Formulas(XElement geometry, double[] box, double logicalWidth, double logicalHeight)
    {
        /// <summary>The most parentheses, functions and equations inside one another.</summary>
        private const int MaxDepth = 256;

        private int _depth;
        private readonly Dictionary<string, double> _values = new(StringComparer.Ordinal);
        private readonly double[] _modifiers = Numbers((string?)geometry.Attribute(Draw + "modifiers"));
        private readonly Dictionary<string, string> _equations = geometry.Elements(Draw + "equation")
            .GroupBy(equation => (string?)equation.Attribute(Draw + "name") ?? string.Empty, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => (string?)group.First().Attribute(Draw + "formula") ?? string.Empty, StringComparer.Ordinal);

        /// <summary>A number, <c>$n</c>, <c>?name</c> or a named value.</summary>
        public double Value(string token)
        {
            if (token[0] == '$')
            {
                return int.TryParse(token.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < _modifiers.Length
                    ? _modifiers[index] : double.NaN;
            }

            if (token[0] == '?')
            {
                var name = token[1..];
                if (!_values.TryGetValue(name, out var known))
                {
                    _values[name] = double.NaN; // what an equation that refers to itself finds
                    _values[name] = known = _equations.TryGetValue(name, out var formula) ? new Parser(this, formula).Evaluate() : double.NaN;
                }

                return known;
            }

            return token switch
            {
                "pi" => Math.PI,
                "left" => box[0],
                "top" => box[1],
                "right" => box[0] + box[2],
                "bottom" => box[1] + box[3],
                "width" => box[2],
                "height" => box[3],
                "xstretch" or "ystretch" => 0,
                "hasstroke" or "hasfill" => 1,
                "logwidth" => logicalWidth,
                "logheight" => logicalHeight,
                _ => double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : double.NaN,
            };
        }

        /// <summary>Evaluates one <c>draw:formula</c>: + - * /, parentheses, the functions of ODF and the values above.</summary>
        private ref struct Parser(Formulas formulas, string text)
        {
            private readonly MatchCollection _tokens = FormulaToken().Matches(text);
            private int _index;

            private readonly string Next => _index < _tokens.Count ? _tokens[_index].Value : string.Empty;

            public double Evaluate()
            {
                var value = Sum();
                return _index == _tokens.Count ? value : double.NaN;
            }

            private bool Take(string token)
            {
                if (Next != token)
                {
                    return false;
                }

                _index++;
                return true;
            }

            private double Sum()
            {
                var value = Product();
                while (Next is "+" or "-")
                {
                    value = Take("+") ? value + Product() : Take("-") ? value - Product() : value;
                }

                return value;
            }

            private double Product()
            {
                var value = Factor();
                while (Next is "*" or "/")
                {
                    value = Take("*") ? value * Factor() : Take("/") ? value / Factor() : value;
                }

                return value;
            }

            private double Factor()
            {
                if (formulas._depth >= MaxDepth)
                {
                    return double.NaN;
                }

                formulas._depth++;
                var value = Operand();
                formulas._depth--;
                return value;
            }

            private double Operand()
            {
                if (Take("-"))
                {
                    return -Factor();
                }

                if (Take("+"))
                {
                    return Factor();
                }

                if (Take("("))
                {
                    var inner = Sum();
                    return Take(")") ? inner : double.NaN;
                }

                var token = Next;
                if (token.Length == 0)
                {
                    return double.NaN;
                }

                _index++;
                if (!Take("("))
                {
                    return formulas.Value(token);
                }

                var arguments = new List<double>();
                do
                {
                    arguments.Add(Sum());
                }
                while (Take(","));

                return !Take(")") ? double.NaN : (token, arguments) switch
                {
                    ("abs", [var x]) => Math.Abs(x),
                    ("sqrt", [var x]) => Math.Sqrt(x),
                    ("sin", [var x]) => Math.Sin(x),
                    ("cos", [var x]) => Math.Cos(x),
                    ("tan", [var x]) => Math.Tan(x),
                    ("atan", [var x]) => Math.Atan(x),
                    ("atan2", [var y, var x]) => Math.Atan2(y, x),
                    ("min", [var x, var y]) => Math.Min(x, y),
                    ("max", [var x, var y]) => Math.Max(x, y),
                    ("if", [var condition, var yes, var no]) => condition > 0 ? yes : no,
                    _ => double.NaN,
                };
            }
        }
    }

    [GeneratedRegex(@"[A-Za-z]|[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?")]
    private static partial Regex SvgToken();

    [GeneratedRegex(@"[?$]\w+|[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?|[a-z]+\w*|[A-Z]")]
    private static partial Regex EnhancedToken();

    [GeneratedRegex(@"[?$]\w+|(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?|[A-Za-z]\w*|[^\s]")]
    private static partial Regex FormulaToken();

    [GeneratedRegex(@"([A-Za-z]+)\s*\(([^)]*)\)")]
    private static partial Regex TransformStep();
}
