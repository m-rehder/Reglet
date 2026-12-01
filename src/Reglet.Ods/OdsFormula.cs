using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Reglet;

/// <summary>
/// Translates formulas between the model's Excel syntax (A1 references, <c>,</c> between arguments, without the leading
/// <c>=</c>) and OpenFormula as ODF stores it (<c>of:=</c>, <c>[.A1]</c>, <c>;</c>), ADR-0047 step 2. Strings, numbers,
/// operators and error values are the same in both; references, separators, booleans and the names of the newer
/// Excel functions differ.
/// </summary>
internal static partial class OdsFormula
{
    /// <summary>
    /// Excel functions ODF stores with the <c>COM.MICROSOFT.</c> prefix: the names LibreOffice 26.8 writes when it saves
    /// an XLSX as ODS (without the prefix they give #NAME?). Older names (ERROR.TYPE, DAYS360) work without and fail
    /// with it, so the prefix is not added to every dotted name.
    /// </summary>
    private static readonly HashSet<string> Microsoft = new(StringComparer.OrdinalIgnoreCase)
    {
        "AGGREGATE", "BETA.DIST", "BETA.INV", "BINOM.DIST", "BINOM.INV", "CEILING", "CEILING.MATH", "CEILING.PRECISE",
        "CHISQ.DIST", "CHISQ.DIST.RT", "CHISQ.INV", "CHISQ.INV.RT", "CHISQ.TEST", "CHOOSECOLS", "CHOOSEROWS",
        "CONCAT", "CONFIDENCE.NORM", "CONFIDENCE.T", "COVARIANCE.P", "COVARIANCE.S", "DROP", "ERF.PRECISE",
        "ERFC.PRECISE", "EXPAND", "EXPON.DIST", "F.DIST.RT", "F.INV.RT", "F.TEST", "FILTER", "FILTERXML", "FLOOR",
        "FLOOR.MATH", "FLOOR.PRECISE", "FORECAST.ETS", "FORECAST.ETS.CONFINT", "FORECAST.ETS.SEASONALITY",
        "FORECAST.ETS.STAT", "FORECAST.LINEAR", "GAMMA.DIST", "GAMMA.INV", "GAMMALN.PRECISE", "HSTACK",
        "HYPGEOM.DIST", "IFS", "ISO.CEILING", "LET", "LOGNORM.DIST", "LOGNORM.INV", "MAXIFS", "MINIFS", "MODE.MULT",
        "MODE.SNGL", "NEGBINOM.DIST", "NETWORKDAYS.INTL", "NORM.DIST", "NORM.INV", "NORM.S.DIST", "NORM.S.INV",
        "PERCENTILE.EXC", "PERCENTILE.INC", "PERCENTRANK.EXC", "PERCENTRANK.INC", "POISSON.DIST", "QUARTILE.EXC",
        "QUARTILE.INC", "RANDARRAY", "RANK.AVG", "RANK.EQ", "SEQUENCE", "SORT", "SORTBY", "STDEV.P", "STDEV.S",
        "SWITCH", "T.DIST", "T.DIST.2T", "T.DIST.RT", "T.INV", "T.INV.2T", "T.TEST", "TAKE", "TEXTAFTER",
        "TEXTBEFORE", "TEXTJOIN", "TEXTSPLIT", "TOCOL", "TOROW", "UNIQUE", "VAR.P", "VAR.S", "VSTACK", "WEBSERVICE",
        "WEIBULL.DIST", "WORKDAY.INTL", "WRAPCOLS", "WRAPROWS", "XLOOKUP", "XMATCH", "Z.TEST",
    };

    /// <summary>
    /// Excel functions whose ODF name differs (as LibreOffice 26.8 saves them); the reader maps them back. Excel's old
    /// statistics functions are ODF's <c>LEGACY.</c> ones, and their newer names take the plain ODF names.
    /// </summary>
    private static readonly Dictionary<string, string> Renamed = new(StringComparer.OrdinalIgnoreCase)
    {
        ["FORMULATEXT"] = "FORMULA", ["F.DIST"] = "FDIST", ["F.INV"] = "FINV", ["SKEW.P"] = "SKEWP",
        ["FDIST"] = "LEGACY.FDIST", ["FINV"] = "LEGACY.FINV", ["CHIDIST"] = "LEGACY.CHIDIST", ["CHIINV"] = "LEGACY.CHIINV",
        ["CHITEST"] = "LEGACY.CHITEST", ["NORMSDIST"] = "LEGACY.NORMSDIST", ["NORMSINV"] = "LEGACY.NORMSINV",
        ["TDIST"] = "LEGACY.TDIST",
    };

    /// <summary>ODF functions without the prefix that are not Excel's function of the same name.</summary>
    private static readonly Dictionary<string, string> OdfOnly = new(StringComparer.OrdinalIgnoreCase)
    {
        ["CEILING"] = "CEILING.MATH", ["FLOOR"] = "FLOOR.MATH",
    };

    private static readonly Dictionary<string, string> RenamedBack = Renamed.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.OrdinalIgnoreCase);

    private const string MicrosoftPrefix = "COM.MICROSOFT.";

    /// <summary>A sheet prefix (<c>'My sheet'!</c> or <c>Data!</c>) and a cell, area, column or row reference.</summary>
    [GeneratedRegex(@"\G(?:(?<sheet>'(?:[^']|'')+'|[A-Za-z_À-￿][\w.À-￿]*)!)?(?<ref>\$?[A-Za-z]{1,3}\$?[0-9]{1,7}(?::\$?[A-Za-z]{1,3}\$?[0-9]{1,7})?|\$?[A-Za-z]{1,3}:\$?[A-Za-z]{1,3}|\$?[0-9]{1,7}:\$?[0-9]{1,7})(?![\w.(!À-￿])")]
    private static partial Regex ExcelReference();

    [GeneratedRegex(@"\G[A-Za-z_À-￿][\w.À-￿]*")]
    private static partial Regex Name();

    [GeneratedRegex(@"^(?:[Rr][0-9]*[Cc]?[0-9]*|[Cc][0-9]*)$")]
    private static partial Regex R1C1();

    /// <summary>Whether a cell, area, column or row reference (with or without <c>$</c>) lies inside the sheet: columns up to XFD, rows up to 1 048 576.</summary>
    private static bool InSheet(string reference)
        => reference.Replace("$", string.Empty, StringComparison.Ordinal).Split(':').All(part =>
            part.All(char.IsAsciiDigit) ? int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var row) && row is >= 1 and <= CellReference.MaxRow
            : part.All(char.IsAsciiLetter) ? CellReference.TryParse(part + "1", out _, out _)
            : CellReference.TryParse(part, out _, out _));

    [GeneratedRegex(@"\G(?:[0-9]+\.?[0-9]*|\.[0-9]+)(?:[eE][+-]?[0-9]+)?")]
    private static partial Regex NumberToken();

    [GeneratedRegex(@"\G#(?:N/A|DIV/0!|VALUE!|REF!|NAME\?|NUM!|NULL!|GETTING_DATA)")]
    private static partial Regex ErrorToken();

    /// <summary>Excel's formula as OpenFormula (<c>of:=…</c>); null and the reason when it uses something not translated.</summary>
    public static (string? Formula, string? Problem) ToOpenFormula(string excel)
    {
        if (string.IsNullOrWhiteSpace(excel))
        {
            return (null, "an empty formula");
        }

        var output = new StringBuilder("of:=");
        var groups = new Stack<bool>(); // true: the parentheses of a function call
        var index = 0;
        while (index < excel.Length)
        {
            var c = excel[index];
            if (c == '"')
            {
                var end = StringEnd(excel, index);
                if (end < 0)
                {
                    return (null, "an unterminated string");
                }

                output.Append(excel, index, end - index);
                index = end;
            }
            else if (c == '#' && ErrorToken().Match(excel, index) is { Success: true } error)
            {
                output.Append(error.Value);
                index += error.Length;
            }
            else if (c == '#')
            {
                return (null, "the spill operator (#) or an unknown error value");
            }
            else if (ExcelReference().Match(excel, index) is { Success: true } reference)
            {
                // Beyond XFD or row 1 048 576 it is a name in Excel (XFE1), not a cell.
                if (!InSheet(reference.Groups["ref"].Value))
                {
                    return (null, $"the name '{reference.Groups["ref"].Value}' (defined names are not translated)");
                }

                output.Append(OpenReference(reference.Groups["sheet"].Value, reference.Groups["ref"].Value));
                index += reference.Length;
            }
            else if (char.IsAsciiDigit(c) || (c == '.' && index + 1 < excel.Length && char.IsAsciiDigit(excel[index + 1])))
            {
                var number = NumberToken().Match(excel, index);
                output.Append(number.Value);
                index += number.Length;
            }
            else if (Name().Match(excel, index) is { Success: true } name)
            {
                index += name.Length;
                var isCall = index < excel.Length && excel[index] == '(';
                var upper = name.Value.ToUpperInvariant();
                if (isCall)
                {
                    var function = StripExcelPrefix(name.Value);
                    output.Append(Renamed.TryGetValue(function, out var renamed) ? renamed
                        : Microsoft.Contains(function) ? MicrosoftPrefix + function.ToUpperInvariant() : function);
                }
                else if (upper is "TRUE" or "FALSE")
                {
                    output.Append(upper).Append("()");
                }
                else
                {
                    return (null, $"the name '{name.Value}' (defined names are not translated)");
                }
            }
            else
            {
                switch (c)
                {
                    case '(':
                        // A call's parenthesis follows its name directly; anything else groups an expression.
                        groups.Push(index > 0 && output.Length > 0 && Name().IsMatch(LastWord(output)));
                        output.Append(c);
                        break;
                    case ')':
                        if (groups.Count == 0)
                        {
                            return (null, "an unbalanced parenthesis");
                        }

                        groups.Pop();
                        output.Append(c);
                        break;
                    case ',':
                        if (groups.Count == 0 || !groups.Peek())
                        {
                            return (null, "the union operator (a comma outside a function call)");
                        }

                        output.Append(';');
                        break;
                    case '{' or '}':
                        return (null, "an array constant");
                    case '[':
                        return (null, "a structured table reference");
                    case '!' or '\'':
                        return (null, "a reference to another workbook or an invalid sheet reference");
                    case ';':
                        return (null, "a semicolon (Excel separates arguments with commas)");
                    default:
                        // shortcut: a space between two references (Excel's intersection) is copied as a space; translate
                        // it to OpenFormula's '!' when a workbook needs it.
                        output.Append(c);
                        break;
                }

                index++;
            }
        }

        return groups.Count == 0 ? (output.ToString(), null) : (null, "an unbalanced parenthesis");
    }

    /// <summary>OpenFormula as Excel's syntax (for the reader); null and the reason when it cannot be translated.</summary>
    public static (string? Formula, string? Problem) ToExcel(string openFormula)
    {
        var body = openFormula.StartsWith("of:", StringComparison.Ordinal) ? openFormula[3..] : openFormula;
        if (body.StartsWith('='))
        {
            body = body[1..];
        }

        var output = new StringBuilder();
        var groups = new Stack<bool>();
        var index = 0;
        while (index < body.Length)
        {
            var c = body[index];
            if (c == '"')
            {
                var end = StringEnd(body, index);
                if (end < 0)
                {
                    return (null, "an unterminated string");
                }

                output.Append(body, index, end - index);
                index = end;
            }
            else if (c == '[')
            {
                var end = ReferenceEnd(body, index);
                if (end < 0 || ExcelReferenceOf(body[(index + 1)..(end - 1)]) is not { } reference)
                {
                    return (null, "a reference that is not a cell, area, column or row of this workbook");
                }

                output.Append(reference);
                index = end;
            }
            else if (c == '#' && ErrorToken().Match(body, index) is { Success: true } error)
            {
                output.Append(error.Value);
                index += error.Length;
            }
            else if (char.IsAsciiDigit(c) || (c == '.' && index + 1 < body.Length && char.IsAsciiDigit(body[index + 1])))
            {
                var number = NumberToken().Match(body, index);
                output.Append(number.Value);
                index += number.Length;
            }
            else if (Name().Match(body, index) is { Success: true } name)
            {
                index += name.Length;
                var isMicrosoft = name.Value.StartsWith(MicrosoftPrefix, StringComparison.OrdinalIgnoreCase);
                var function = isMicrosoft ? name.Value[MicrosoftPrefix.Length..] : name.Value;
                if (function.ToUpperInvariant() is "TRUE" or "FALSE" && body.AsSpan(index).StartsWith("()"))
                {
                    output.Append(function.ToUpperInvariant());
                    index += 2;
                }
                else if (index < body.Length && body[index] == '(')
                {
                    // LibreOffice keeps a function it does not know with Excel's prefix, in lower case (_xlfn.regextest).
                    var unknown = StripExcelPrefix(function);
                    // ODF's own CEILING and FLOOR round as Excel's CEILING.MATH and FLOOR.MATH (as LibreOffice saves them).
                    output.Append(!isMicrosoft && OdfOnly.TryGetValue(function, out var math) ? math
                        : RenamedBack.TryGetValue(function, out var excel) ? excel
                        : unknown.Length != function.Length ? unknown.ToUpperInvariant() : function);
                }
                else
                {
                    return (null, $"the name '{name.Value}' (named ranges are not translated)");
                }
            }
            else
            {
                switch (c)
                {
                    case '(':
                        groups.Push(Name().IsMatch(LastWord(output)));
                        output.Append(c);
                        break;
                    case ')':
                        if (groups.Count == 0)
                        {
                            return (null, "an unbalanced parenthesis");
                        }

                        groups.Pop();
                        output.Append(c);
                        break;
                    case ';':
                        if (groups.Count == 0 || !groups.Peek())
                        {
                            return (null, "a separator outside a function call");
                        }

                        output.Append(',');
                        break;
                    case '{' or '}' or '!' or '~':
                        return (null, "an array constant or a reference operator");
                    default:
                        output.Append(c);
                        break;
                }

                index++;
            }
        }

        return groups.Count == 0 ? (output.ToString(), null) : (null, "an unbalanced parenthesis");
    }

    /// <summary>The index after the closing quote of a string literal (<c>""</c> inside is an escaped quote); -1 if none.</summary>
    private static int StringEnd(string text, int start)
    {
        for (var index = start + 1; index < text.Length; index++)
        {
            if (text[index] != '"')
            {
                continue;
            }

            if (index + 1 < text.Length && text[index + 1] == '"')
            {
                index++;
                continue;
            }

            return index + 1;
        }

        return -1;
    }

    /// <summary>The index after the <c>]</c> of an OpenFormula reference, skipping quoted sheet names; -1 if none.</summary>
    private static int ReferenceEnd(string text, int start)
    {
        var quoted = false;
        for (var index = start + 1; index < text.Length; index++)
        {
            if (text[index] == '\'')
            {
                quoted = !quoted;
            }
            else if (text[index] == ']' && !quoted)
            {
                return index + 1;
            }
        }

        return -1;
    }

    /// <summary>The word that ends the output so far (a function name before its parenthesis).</summary>
    private static string LastWord(StringBuilder output)
    {
        var end = output.Length;
        var start = end;
        while (start > 0 && (char.IsLetterOrDigit(output[start - 1]) || output[start - 1] is '_' or '.'))
        {
            start--;
        }

        return output.ToString(start, end - start);
    }

    private static string StripExcelPrefix(string name)
    {
        var start = 0;
        while (name.AsSpan(start).StartsWith("_xlfn.", StringComparison.OrdinalIgnoreCase) || name.AsSpan(start).StartsWith("_xlws.", StringComparison.OrdinalIgnoreCase))
        {
            start += 6;
        }

        return name[start..];
    }

    /// <summary><c>'Sheet 2'</c>/<c>Data</c> and <c>A1:B2</c> as <c>['Sheet 2'.A1:.B2]</c>; a sheet name is always quoted.</summary>
    private static string OpenReference(string sheet, string reference)
    {
        var prefix = sheet.Length == 0 ? string.Empty : sheet[0] == '\'' ? sheet : "'" + sheet + "'";
        var parts = reference.Split(':');
        return parts.Length == 1 ? $"[{prefix}.{parts[0]}]" : $"[{prefix}.{parts[0]}:.{parts[1]}]";
    }

    /// <summary>The inside of an OpenFormula reference (<c>.A1</c>, <c>$'Sheet 2'.A1:.B2</c>) in Excel's syntax; null if it is no local reference.</summary>
    private static string? ExcelReferenceOf(string inside)
    {
        var parts = SplitArea(inside);
        if (parts is null)
        {
            return null;
        }

        string? sheet = null;
        var cells = new List<string>();
        var first = true;
        foreach (var part in parts)
        {
            var dot = LastDotOutsideQuotes(part);
            if (dot < 0)
            {
                return null;
            }

            var partSheet = part[..dot].TrimStart('$');
            // 'file:///x.ods'#$Sheet1 (another file) and #REF! (a deleted sheet): a '#' outside quotes is no sheet of this workbook.
            if (HasHashOutsideQuotes(partSheet))
            {
                return null;
            }

            if (partSheet.Length > 0)
            {
                // An area's second part may repeat the sheet; another sheet (a 3-D reference), or a sheet only on the
                // second part ([.A1:$Sheet1.B2], whose first part is on the formula's own sheet), is not translated.
                if ((sheet is not null && partSheet != sheet) || (sheet is null && !first))
                {
                    return null;
                }

                sheet = partSheet;
            }

            first = false;
            cells.Add(part[(dot + 1)..]);
        }

        var reference = string.Join(":", cells);
        if (!ExcelReference().Match(reference).Success || ExcelReference().Match(reference).Length != reference.Length || !InSheet(reference))
        {
            return null;
        }

        return sheet is null ? reference : ExcelSheet(sheet) + "!" + reference;
    }

    private static bool HasHashOutsideQuotes(string text)
    {
        var quoted = false;
        foreach (var c in text)
        {
            if (c == '\'')
            {
                quoted = !quoted;
            }
            else if (c == '#' && !quoted)
            {
                return true;
            }
        }

        return false;
    }

    private static List<string>? SplitArea(string inside)
    {
        var quoted = false;
        for (var index = 0; index < inside.Length; index++)
        {
            if (inside[index] == '\'')
            {
                quoted = !quoted;
            }
            else if (inside[index] == ':' && !quoted)
            {
                return [inside[..index], inside[(index + 1)..]];
            }
        }

        return [inside];
    }

    private static int LastDotOutsideQuotes(string part)
    {
        var quoted = false;
        var last = -1;
        for (var index = 0; index < part.Length; index++)
        {
            if (part[index] == '\'')
            {
                quoted = !quoted;
            }
            else if (part[index] == '.' && !quoted)
            {
                last = index;
            }
        }

        return last;
    }

    /// <summary>A sheet name as Excel writes it: bare when it is a plain word that is no cell reference, quoted otherwise.</summary>
    private static string ExcelSheet(string sheet)
    {
        var name = sheet.Length >= 2 && sheet[0] == '\'' && sheet[^1] == '\'' ? sheet[1..^1].Replace("''", "'", StringComparison.Ordinal) : sheet;
        // A name Excel would read as a cell (A1, R1C1, R, C) or a boolean is quoted.
        var plain = name.Length > 0 && (char.IsAsciiLetter(name[0]) || name[0] == '_') && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
            && !ExcelReference().IsMatch(name) && !R1C1().IsMatch(name)
            && !name.Equals("TRUE", StringComparison.OrdinalIgnoreCase) && !name.Equals("FALSE", StringComparison.OrdinalIgnoreCase);
        return plain ? name : "'" + name.Replace("'", "''", StringComparison.Ordinal) + "'";
    }
}
