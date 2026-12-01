using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using static Reglet.CellFormatter;

namespace Reglet;

/// <summary>
/// Translates Excel number format codes to ODF data styles and back (ADR-0047 step 3). A code's sections become one
/// style each; the last section is the main style and the others are applied through <c>style:map</c> conditions, as
/// LibreOffice writes them: positive;negative becomes a negative main style with <c>value()&gt;=0</c>, positive;
/// negative;zero a zero main style with <c>value()&gt;0</c> and <c>value()&lt;0</c>, explicit conditions such as
/// <c>[&gt;=100]</c> stay conditions.
/// </summary>
internal static partial class OdsNumberFormat
{
    internal const string NumberNamespace = "urn:oasis:names:tc:opendocument:xmlns:datastyle:1.0";
    internal const string StyleNamespace = "urn:oasis:names:tc:opendocument:xmlns:style:1.0";
    internal const string FoNamespace = "urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0";

    private static readonly XNamespace N = NumberNamespace;
    private static readonly XNamespace S = StyleNamespace;
    private static readonly XNamespace Fo = FoNamespace;

    /// <summary>Excel's eight colour names (the others, <c>[Color12]</c>, have no fixed value).</summary>
    private static readonly Dictionary<string, string> Colors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Black"] = "#000000", ["Blue"] = "#0000ff", ["Cyan"] = "#00ffff", ["Green"] = "#00ff00",
        ["Magenta"] = "#ff00ff", ["Red"] = "#ff0000", ["White"] = "#ffffff", ["Yellow"] = "#ffff00",
    };

    [GeneratedRegex(@"\[(?<color>Black|Blue|Cyan|Green|Magenta|Red|White|Yellow|Color[0-9]+)\]", RegexOptions.IgnoreCase)]
    private static partial Regex ColorToken();

    [GeneratedRegex(@"\[\$(?<symbol>[^\]\-]*)(?:-[0-9A-Fa-f]+)?\]")]
    private static partial Regex CurrencyToken();

    /// <summary>
    /// The data styles of a format code: the main style last, named <paramref name="name"/>, the others before it named
    /// <c>{name}P0</c>, <c>{name}P1</c>. Null and the reason when the code uses something ODF cannot show.
    /// </summary>
    public static (List<XElement>? Styles, string? Problem) ToDataStyles(string code, string name)
    {
        var sections = Sections(code);
        string? problem = null;
        if (sections.Count == 4 || (sections.Count > 1 && sections[^1].Contains('@', StringComparison.Ordinal) && !sections[^1].Contains('"', StringComparison.Ordinal)))
        {
            // The text section of "pos;neg;zero;text" has no ODF form beside number sections; the number sections stay.
            sections.RemoveAt(sections.Count - 1);
            problem = "a text section";
        }

        var parsed = sections.Select(section => (Raw: section, Tokens: Tokens(section))).ToList();
        var conditions = parsed.Select(section => section.Tokens.FirstOrDefault(token => token.Kind == TokenKind.Condition).Value).ToList();
        var maps = new List<string>();
        if (conditions.Any(condition => condition is not null))
        {
            maps.AddRange(conditions.Take(parsed.Count - 1).Select(condition => condition is null ? "value()>=0" : "value()" + condition.Replace("<>", "!=", StringComparison.Ordinal)));
        }
        else if (parsed.Count == 2)
        {
            maps.Add("value()>=0");
        }
        else if (parsed.Count == 3)
        {
            maps.Add("value()>0");
            maps.Add("value()<0");
        }

        var styles = new List<XElement>();
        for (var index = 0; index < parsed.Count; index++)
        {
            var isMain = index == parsed.Count - 1;
            var styleName = isMain ? name : name + "P" + index.ToString(CultureInfo.InvariantCulture);
            var (style, sectionProblem) = Section(parsed[index].Raw, parsed[index].Tokens, styleName);
            if (style is null)
            {
                return (null, sectionProblem);
            }

            problem ??= sectionProblem;
            if (!isMain)
            {
                style.SetAttributeValue(S + "volatile", "true");
            }
            else
            {
                for (var map = 0; map < maps.Count; map++)
                {
                    style.Add(new XElement(S + "map",
                        new XAttribute(S + "condition", maps[map]),
                        new XAttribute(S + "apply-style-name", name + "P" + map.ToString(CultureInfo.InvariantCulture))));
                }
            }

            styles.Add(style);
        }

        return (styles, problem);
    }

    /// <summary>Excel's short date (with a time when the value has one) in the order and separators of the reader's language.</summary>
    public static XElement DefaultDate(string name, bool withTime)
    {
        var style = new XElement(N + "date-style", new XAttribute(S + "name", name), new XAttribute(N + "automatic-order", "true"),
            Part("month", false), Text("/"), Part("day", false), Text("/"), Part("year", true));
        if (withTime)
        {
            style.Add(Text(" "), Part("hours", false), Text(":"), Part("minutes", true));
        }

        return style;
    }

    private static XElement Part(string name, bool isLong)
        => isLong ? new XElement(N + name, new XAttribute(N + "style", "long")) : new XElement(N + name);

    private static XElement Text(string text) => new(N + "text", text);

    private static (XElement? Style, string? Problem) Section(string raw, List<Token> tokens, string name)
    {
        // A locale tag without a symbol ([$-409]) leaves an empty literal; it shows nothing.
        tokens = tokens.Where(token => token.Kind != TokenKind.Literal || token.Value.Length > 0).ToList();
        string? problem = null;
        var content = new List<XElement>();
        // A colour or currency tag counts outside quotes only ("[Red]"0 is text).
        raw = Unquoted(raw);
        if (ColorToken().Match(raw) is { Success: true } color)
        {
            if (Colors.TryGetValue(color.Groups["color"].Value, out var hex))
            {
                content.Add(new XElement(S + "text-properties", new XAttribute(Fo + "color", hex)));
            }
            else
            {
                problem = "an indexed colour ([ColorN])";
            }
        }

        string kind;
        string? sectionProblem;
        XAttribute? overflow = null;
        if (tokens.Any(token => token.Kind is TokenKind.Date or TokenKind.AmPm))
        {
            (kind, sectionProblem) = DateParts(tokens, content, out overflow);
        }
        else if (tokens.Any(token => token.Kind == TokenKind.Text))
        {
            kind = "text-style";
            sectionProblem = null;
            foreach (var token in tokens.Where(token => token.Kind != TokenKind.Condition))
            {
                content.Add(token.Kind == TokenKind.Text ? new XElement(N + "text-content") : Text(token.Value));
            }
        }
        else
        {
            // Only a tag with a symbol is a currency; [$-409] alone is a locale.
            var currency = CurrencyToken().Match(raw) is { Success: true } match && match.Groups["symbol"].Value.Length > 0 ? match.Groups["symbol"].Value : null;
            (kind, sectionProblem) = NumberParts(tokens, content, currency);
        }

        if (kind.Length == 0)
        {
            return (null, sectionProblem);
        }

        // Adjacent texts are one element, as ODF readers expect.
        var merged = new List<XElement>();
        foreach (var element in content)
        {
            if (element.Name == N + "text" && merged.Count > 0 && merged[^1].Name == N + "text")
            {
                merged[^1].Value += element.Value;
            }
            else
            {
                merged.Add(element);
            }
        }

        var style = new XElement(N + kind, new XAttribute(S + "name", name), overflow, merged);
        return (style, problem ?? sectionProblem);
    }

    private static (string Kind, string? Problem) NumberParts(List<Token> tokens, List<XElement> content, string? currency)
    {
        var kind = currency is not null ? "currency-style" : tokens.Any(token => token.Kind == TokenKind.Percent) ? "percentage-style" : "number-style";
        tokens = tokens.Where(token => token.Kind != TokenKind.Condition).ToList();
        if (tokens.Any(token => token.Kind == TokenKind.General))
        {
            foreach (var token in tokens)
            {
                content.Add(token.Kind == TokenKind.General ? new XElement(N + "number", new XAttribute(N + "min-integer-digits", "1")) : Literal(token, currency));
            }

            return (kind, null);
        }

        var first = tokens.FindIndex(token => token.Kind == TokenKind.Digits);
        if (first < 0)
        {
            // Only text: an ODF number style shows it as it is.
            content.AddRange(tokens.Select(token => Literal(token, currency)));
            return (kind, null);
        }

        var exponent = tokens.FindIndex(token => token.Kind == TokenKind.Exponent);
        var slash = tokens.FindIndex(first, token => token.Kind == TokenKind.Literal && token.Value == "/" && !token.Quoted);
        int last;
        XElement number;
        string? problem = null;
        if (exponent > first)
        {
            var mantissa = tokens[first].Value;
            var exponentDigits = exponent + 1 < tokens.Count && tokens[exponent + 1].Kind == TokenKind.Digits ? tokens[exponent + 1].Value : "0";
            var (integer, decimals) = Split(mantissa);
            if (integer.Count(IsPlaceholder) > 1 && integer.Contains('#', StringComparison.Ordinal))
            {
                return (string.Empty, "engineering notation (##0.0E+0)");
            }

            number = new XElement(N + "scientific-number",
                new XAttribute(N + "decimal-places", decimals.Count(IsPlaceholder).ToString(CultureInfo.InvariantCulture)),
                new XAttribute(N + "min-decimal-places", decimals.Count(c => c == '0').ToString(CultureInfo.InvariantCulture)),
                new XAttribute(N + "min-integer-digits", integer.Count(c => c == '0').ToString(CultureInfo.InvariantCulture)),
                new XAttribute(N + "min-exponent-digits", exponentDigits.Count(c => c == '0').ToString(CultureInfo.InvariantCulture)));
            if (tokens[exponent].Value[1] == '-')
            {
                number.SetAttributeValue(N + "forced-exponent-sign", "false");
            }

            last = exponent + 1 < tokens.Count && tokens[exponent + 1].Kind == TokenKind.Digits ? exponent + 1 : exponent;
        }
        else if (slash > first && slash + 1 < tokens.Count)
        {
            // "# ?/?", "?/?", "# ?/8": the whole part is the Digits token before a space, if any.
            var numerator = tokens[slash - 1].Kind == TokenKind.Digits ? slash - 1 : -1;
            if (numerator < 0)
            {
                return (string.Empty, "a fraction without a numerator");
            }

            var whole = numerator > first ? tokens[first].Value : null;
            var denominator = tokens[slash + 1];
            if (tokens[numerator].Value.Contains('0', StringComparison.Ordinal) || (denominator.Kind == TokenKind.Digits && denominator.Value.Contains('0', StringComparison.Ordinal)))
            {
                // ODF has no way to pad a numerator or denominator with zeros (0/0); ? and # are the same there.
                return (string.Empty, "a fraction padded with zeros");
            }

            number = new XElement(N + "fraction",
                new XAttribute(N + "min-integer-digits", whole is null ? "0" : whole.Count(c => c == '0').ToString(CultureInfo.InvariantCulture)),
                new XAttribute(N + "min-numerator-digits", tokens[numerator].Value.Count(IsPlaceholder).ToString(CultureInfo.InvariantCulture)));
            if (denominator.Kind == TokenKind.Digits)
            {
                number.SetAttributeValue(N + "min-denominator-digits", denominator.Value.Count(IsPlaceholder).ToString(CultureInfo.InvariantCulture));
            }
            else if (int.TryParse(denominator.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var fixedDenominator) && fixedDenominator > 0)
            {
                number.SetAttributeValue(N + "min-denominator-digits", denominator.Value.Length.ToString(CultureInfo.InvariantCulture));
                number.SetAttributeValue(N + "denominator-value", fixedDenominator.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                return (string.Empty, "a fraction with this denominator");
            }

            if (whole is null)
            {
                // Without a whole part every value is a fraction (7/4, not 1 3/4).
                number.SetAttributeValue(N + "min-integer-digits", null);
            }

            last = slash + 1;
        }
        else
        {
            // Literals between digit runs ("000-00-0000") are embedded texts counted from the right of the integer part.
            last = tokens.FindLastIndex(token => token.Kind == TokenKind.Digits);
            var pattern = new StringBuilder();
            var embedded = new List<(int After, string Text)>();
            for (var index = first; index <= last; index++)
            {
                if (tokens[index].Kind == TokenKind.Digits)
                {
                    pattern.Append(tokens[index].Value);
                }
                else if (tokens[index].Kind is TokenKind.Literal)
                {
                    embedded.Add((pattern.ToString().Count(IsPlaceholder), tokens[index].Value));
                }
                else
                {
                    problem = "a percent sign between digits";
                }
            }

            var digits = pattern.ToString();
            var scale = digits.Length - digits.TrimEnd(',').Length;
            digits = digits.TrimEnd(',');
            var (integer, decimals) = Split(digits);
            if (decimals.Contains('.', StringComparison.Ordinal))
            {
                return (string.Empty, "a second decimal point");
            }

            // "0." shows the reader's decimal separator without decimals, which ODF cannot (a text "." would stay a dot).
            if (digits.EndsWith('.'))
            {
                return (string.Empty, "a decimal point without decimals");
            }
            var integerPlaces = integer.Count(IsPlaceholder);
            number = new XElement(N + "number",
                new XAttribute(N + "decimal-places", decimals.Count(IsPlaceholder).ToString(CultureInfo.InvariantCulture)),
                new XAttribute(N + "min-decimal-places", decimals.Count(c => c == '0').ToString(CultureInfo.InvariantCulture)),
                new XAttribute(N + "min-integer-digits", integer.Count(c => c == '0').ToString(CultureInfo.InvariantCulture)));
            if (integer.Contains(',', StringComparison.Ordinal))
            {
                number.SetAttributeValue(N + "grouping", "true");
            }

            if (scale > 0)
            {
                number.SetAttributeValue(N + "display-factor", Math.Pow(1000, scale).ToString(CultureInfo.InvariantCulture));
            }

            foreach (var (after, text) in embedded)
            {
                if (after >= integerPlaces || after == 0)
                {
                    return (string.Empty, "text between decimal digits");
                }

                number.Add(new XElement(N + "embedded-text", new XAttribute(N + "position", (integerPlaces - after).ToString(CultureInfo.InvariantCulture)), text));
            }
        }

        content.AddRange(tokens.Take(first).Select(token => Literal(token, currency)));
        content.Add(number);
        content.AddRange(tokens.Skip(last + 1).Select(token => Literal(token, currency)));
        return (kind, problem);
    }

    /// <summary>The section without quoted texts and escaped characters.</summary>
    private static string Unquoted(string section)
    {
        var bare = new StringBuilder(section.Length);
        for (var index = 0; index < section.Length; index++)
        {
            if (section[index] == '"')
            {
                var close = section.IndexOf('"', index + 1);
                index = close < 0 ? section.Length : close;
            }
            else if (section[index] == '\\')
            {
                index++;
            }
            else
            {
                bare.Append(section[index]);
            }
        }

        return bare.ToString();
    }

    private static XElement Literal(Token token, string? currency)
        => token.Kind == TokenKind.Literal && currency is not null && token.Value == currency
            ? new XElement(N + "currency-symbol", token.Value)
            : Text(token.Kind == TokenKind.Percent ? "%" : token.Value);

    private static (string Integer, string Decimals) Split(string digits)
    {
        var dot = digits.IndexOf('.', StringComparison.Ordinal);
        return dot < 0 ? (digits, string.Empty) : (digits[..dot], digits[(dot + 1)..]);
    }

    private static bool IsPlaceholder(char c) => c is '0' or '#' or '?';

    private static (string Kind, string? Problem) DateParts(List<Token> tokens, List<XElement> content, out XAttribute? overflow)
    {
        overflow = null;
        string? problem = null;
        var isDate = false;
        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            switch (token.Kind)
            {
                case TokenKind.Date:
                {
                    var value = token.Value;
                    var elapsed = value[0] == '[';
                    if (elapsed)
                    {
                        value = value[1..^1];
                        overflow = new XAttribute(N + "truncate-on-overflow", "false");
                    }

                    var letter = char.ToLowerInvariant(value[0]);
                    var isLong = value.Length > 1;
                    switch (letter)
                    {
                        case 'y':
                            isDate = true;
                            content.Add(Part("year", value.Length > 2));
                            break;
                        case 'd' when value.Length > 2:
                            isDate = true;
                            content.Add(Part("day-of-week", value.Length > 3));
                            break;
                        case 'd':
                            isDate = true;
                            content.Add(Part("day", isLong));
                            break;
                        case 'm' when elapsed || IsMinute(tokens, index):
                            content.Add(Part("minutes", isLong));
                            break;
                        case 'm':
                            isDate = true;
                            var month = Part("month", value.Length is 2 or 4);
                            if (value.Length >= 3)
                            {
                                month.Add(new XAttribute(N + "textual", "true"));
                                if (value.Length == 5)
                                {
                                    problem = "the first letter of the month (mmmmm)";
                                }
                            }

                            content.Add(month);
                            break;
                        case 'h':
                            content.Add(Part("hours", isLong));
                            break;
                        case 's':
                            var seconds = Part("seconds", isLong);
                            if (index + 1 < tokens.Count && tokens[index + 1].Kind == TokenKind.Digits && tokens[index + 1].Value.StartsWith('.') && tokens[index + 1].Value.Any(IsPlaceholder))
                            {
                                seconds.Add(new XAttribute(N + "decimal-places", tokens[index + 1].Value.Count(IsPlaceholder).ToString(CultureInfo.InvariantCulture)));
                                index++;
                            }

                            content.Add(seconds);
                            break;
                    }

                    break;
                }

                case TokenKind.AmPm:
                    content.Add(new XElement(N + "am-pm"));
                    break;
                case TokenKind.Literal:
                    content.Add(Text(token.Value));
                    break;
                case TokenKind.Digits when !token.Value.Any(IsPlaceholder):
                    // "dd.mm.yyyy": the tokenizer reads the dots as digit characters; in a date they are separators.
                    content.Add(Text(token.Value));
                    break;
                case TokenKind.Condition:
                    break;
                default:
                    return (string.Empty, "digits or text in a date format");
            }
        }

        return (isDate ? "date-style" : "time-style", problem);
    }

    /// <summary>
    /// A data style as an Excel format code (for the reader), its <c>style:map</c> targets looked up by name. Null when
    /// the style is no data style.
    /// </summary>
    public static string? ToExcel(XElement style, Func<string, XElement?> lookup)
    {
        var maps = style.Elements(S + "map").ToList();
        var sections = new List<string>();
        var conditions = maps.Select(map => (string?)map.Attribute(S + "condition") ?? string.Empty).ToList();
        var standard = conditions is ["value()>=0"] or ["value()>0", "value()<0"];
        foreach (var map in maps)
        {
            if (lookup((string?)map.Attribute(S + "apply-style-name") ?? string.Empty) is not { } target)
            {
                return null;
            }

            var condition = (string?)map.Attribute(S + "condition") ?? string.Empty;
            var prefix = standard || !condition.StartsWith("value()", StringComparison.Ordinal)
                ? string.Empty
                : "[" + condition["value()".Length..].Replace("!=", "<>", StringComparison.Ordinal) + "]";
            sections.Add(prefix + SectionCode(target));
        }

        sections.Add(SectionCode(style));
        return string.Join(";", sections);
    }

    private static string SectionCode(XElement style)
    {
        var code = new StringBuilder();
        if (style.Element(S + "text-properties")?.Attribute(Fo + "color")?.Value is { } hex
            && Colors.FirstOrDefault(entry => entry.Value.Equals(hex, StringComparison.OrdinalIgnoreCase)).Key is { } color)
        {
            code.Append('[').Append(color).Append(']');
        }

        var isPercent = style.Name == N + "percentage-style";
        var percentShown = false;
        var elapsedShown = false;
        var isDate = style.Name == N + "date-style" || style.Name == N + "time-style";
        var elements = style.Elements().Where(element => element.Name.Namespace == N).ToList();
        for (var index = 0; index < elements.Count; index++)
        {
            var element = elements[index];
            switch (element.Name.LocalName)
            {
                case "text":
                    // The first percent sign of a percentage style is Excel's ×100, also inside a longer text (" %").
                    var percent = isPercent && !percentShown ? element.Value.IndexOf('%', StringComparison.Ordinal) : -1;
                    if (percent >= 0)
                    {
                        code.Append(Quote(element.Value[..percent], isDate)).Append('%').Append(Quote(element.Value[(percent + 1)..], isDate));
                        percentShown = true;
                    }
                    else
                    {
                        code.Append(Quote(element.Value, isDate));
                    }

                    break;
                case "currency-symbol":
                    code.Append("[$").Append(element.Value).Append(']');
                    break;
                case "text-content":
                    code.Append('@');
                    break;
                case "number":
                    code.Append(NumberCode(element));
                    break;
                case "scientific-number":
                    code.Append(Integer(element, grouping: false)).Append(Decimals(element))
                        .Append((string?)element.Attribute(N + "forced-exponent-sign") == "false" ? "E-" : "E+")
                        .Append('0', Math.Max(1, Int(element, "min-exponent-digits")));
                    break;
                case "fraction":
                    if (element.Attribute(N + "min-integer-digits") is not null)
                    {
                        code.Append(Int(element, "min-integer-digits") > 0 ? "0" : "#").Append(' ');
                    }

                    code.Append('?', Math.Max(1, Int(element, "min-numerator-digits"))).Append('/');
                    code.Append(element.Attribute(N + "denominator-value")?.Value ?? new string('?', Math.Max(1, Int(element, "min-denominator-digits"))));
                    break;
                case "year":
                    code.Append(IsLong(element) ? "yyyy" : "yy");
                    break;
                case "month":
                    code.Append((string?)element.Attribute(N + "textual") == "true" ? (IsLong(element) ? "mmmm" : "mmm") : (IsLong(element) ? "mm" : "m"));
                    break;
                case "day":
                    code.Append(IsLong(element) ? "dd" : "d");
                    break;
                case "day-of-week":
                    code.Append(IsLong(element) ? "dddd" : "ddd");
                    break;
                case "hours":
                case "minutes":
                case "seconds":
                    var letter = element.Name.LocalName[0];
                    var unit = new string(letter, IsLong(element) ? 2 : 1);
                    // Only the first unit of an elapsed time is bracketed ([h]:mm); a colour's bracket does not count.
                    var elapsed = (string?)style.Attribute(N + "truncate-on-overflow") == "false" && !elapsedShown;
                    elapsedShown = true;
                    code.Append(elapsed ? "[" + unit + "]" : unit);
                    if (letter == 's' && Int(element, "decimal-places") is > 0 and var places)
                    {
                        code.Append('.').Append('0', places);
                    }

                    break;
                case "am-pm":
                    code.Append("AM/PM");
                    break;
            }
        }

        return code.ToString();
    }

    private static string NumberCode(XElement number)
    {
        // Without decimal places the number shows as many as it needs: LibreOffice's standard format, Excel's General.
        if (number.Attribute(N + "decimal-places") is null && !number.HasElements && number.Attribute(N + "grouping") is null)
        {
            return "General";
        }

        var integer = Integer(number, (string?)number.Attribute(N + "grouping") == "true");
        var texts = number.Elements(N + "embedded-text").ToList();
        if (texts.Count > 0)
        {
            // A text needs as many placeholders to its right as its position, and one to its left.
            var needed = texts.Max(text => Int(text, "position")) + 1;
            var placeholders = integer.Count(IsPlaceholder);
            if (placeholders < needed)
            {
                integer = new string('#', needed - placeholders) + integer;
            }
        }

        foreach (var text in texts.OrderByDescending(text => Int(text, "position")))
        {
            var position = Int(text, "position");
            var placeholders = 0;
            for (var index = integer.Length - 1; index >= 0; index--)
            {
                if (IsPlaceholder(integer[index]) && ++placeholders == position)
                {
                    integer = integer[..index] + Quote(text.Value, isDate: false) + integer[index..];
                    break;
                }
            }
        }

        var factor = double.TryParse((string?)number.Attribute(N + "display-factor"), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 1;
        var commas = factor > 1 ? (int)Math.Round(Math.Log10(factor) / 3) : 0;
        return integer + Decimals(number) + new string(',', commas);
    }

    private static string Integer(XElement number, bool grouping)
    {
        var zeros = Int(number, "min-integer-digits");
        if (!grouping)
        {
            return zeros == 0 ? "#" : new string('0', zeros);
        }

        var digits = new string('0', zeros).PadLeft(Math.Max(4, zeros), '#');
        var grouped = new StringBuilder();
        for (var index = 0; index < digits.Length; index++)
        {
            if (index > 0 && (digits.Length - index) % 3 == 0)
            {
                grouped.Append(',');
            }

            grouped.Append(digits[index]);
        }

        return grouped.ToString();
    }

    private static string Decimals(XElement number)
    {
        var places = Int(number, "decimal-places");
        var minimum = number.Attribute(N + "min-decimal-places") is null ? places : Int(number, "min-decimal-places");
        return places == 0 ? string.Empty : "." + new string('0', minimum) + new string('#', Math.Max(0, places - minimum));
    }

    /// <summary>A count of a data style (digits, decimals, a position), at most <see cref="MaxDigits"/> as in Excel.</summary>
    private static int Int(XElement element, string attribute)
        => int.TryParse((string?)element.Attribute(N + attribute), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? Math.Min(value, MaxDigits) : 0;

    /// <summary>The most digits a format code is read with: Excel's limit of decimal places.</summary>
    private const int MaxDigits = 30;

    private static bool IsLong(XElement element) => (string?)element.Attribute(N + "style") == "long";

    /// <summary>
    /// A literal in a format code: common separators bare, anything else in quotes. In a number format a dot, comma or
    /// slash would be a decimal point, grouping or fraction, so they are quoted there; a quote is escaped with a backslash.
    /// </summary>
    private static string Quote(string text, bool isDate)
    {
        if (text.All(c => c is ' ' or '-' or ':' or '(' or ')' or '+' or '$' or '€' or '£' || (isDate && c is '.' or ',' or '/')))
        {
            return text;
        }

        return text.Contains('"', StringComparison.Ordinal)
            ? string.Concat(text.Select(c => "\\" + c))
            : "\"" + text + "\"";
    }
}
