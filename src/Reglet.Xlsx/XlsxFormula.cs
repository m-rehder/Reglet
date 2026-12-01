using System.Globalization;
using System.Text;

namespace Reglet;

/// <summary>
/// Moves the relative A1 references of a formula, as Excel does for the cells of a shared formula: <c>A2*B2</c> one row
/// down is <c>A3*B3</c>; <c>$A$2</c> stays. Text in quotes, quoted sheet names and bracketed parts are left alone.
/// Whole-column and whole-row references (<c>A:C</c>, <c>$1:$3</c>) move along their axis. Also adds and removes the
/// <c>_xlfn.</c> prefix of Excel's newer functions, which the file needs and the model does not.
/// </summary>
internal static class XlsxFormula
{
    /// <summary>
    /// Functions newer than Excel 2007, which the file stores with the <c>_xlfn.</c> prefix (Excel's "future functions");
    /// without it Excel and LibreOffice's XLSX import show #NAME?. FILTER and SORT also carry <c>_xlws.</c>.
    /// </summary>
    // shortcut: the list is Excel's as known (Microsoft's page with the table was not reachable), checked against
    // LibreOffice 26.8's XLSX import: it reads NETWORKDAYS.INTL, WORKDAY.INTL, ISO.CEILING and the IM* hyperbolic
    // functions only without the prefix, so they are left out. LET/LAMBDA parameter names do not get _xlpm.
    private static readonly HashSet<string> FutureFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "ACOT", "ACOTH", "AGGREGATE", "ARABIC", "ARRAYTOTEXT", "BASE", "BETA.DIST", "BETA.INV", "BINOM.DIST",
        "BINOM.DIST.RANGE", "BINOM.INV", "BITAND", "BITLSHIFT", "BITOR", "BITRSHIFT", "BITXOR", "BYCOL", "BYROW",
        "CEILING.MATH", "CEILING.PRECISE", "CHISQ.DIST", "CHISQ.DIST.RT", "CHISQ.INV", "CHISQ.INV.RT", "CHISQ.TEST",
        "CHOOSECOLS", "CHOOSEROWS", "COMBINA", "CONCAT", "CONFIDENCE.NORM", "CONFIDENCE.T", "COT", "COTH",
        "COVARIANCE.P", "COVARIANCE.S", "CSC", "CSCH", "DAYS", "DECIMAL", "DROP", "ERF.PRECISE", "ERFC.PRECISE",
        "EXPAND", "EXPON.DIST", "F.DIST", "F.DIST.RT", "F.INV", "F.INV.RT", "F.TEST", "FILTER", "FILTERXML",
        "FLOOR.MATH", "FLOOR.PRECISE", "FORECAST.ETS", "FORECAST.ETS.CONFINT", "FORECAST.ETS.SEASONALITY",
        "FORECAST.ETS.STAT", "FORECAST.LINEAR", "FORMULATEXT", "GAMMA", "GAMMA.DIST", "GAMMA.INV", "GAMMALN.PRECISE",
        "GAUSS", "GROUPBY", "HSTACK", "HYPGEOM.DIST", "IFNA", "IFS", "IMAGE", "ISFORMULA", "ISOMITTED", "ISOWEEKNUM",
        "LAMBDA", "LET", "LOGNORM.DIST", "LOGNORM.INV", "MAKEARRAY", "MAP", "MAXIFS", "MINIFS", "MODE.MULT",
        "MODE.SNGL", "MUNIT", "NEGBINOM.DIST", "NORM.DIST", "NORM.INV", "NORM.S.DIST", "NORM.S.INV", "NUMBERVALUE",
        "PDURATION", "PERCENTILE.EXC", "PERCENTILE.INC", "PERCENTOF", "PERCENTRANK.EXC", "PERCENTRANK.INC",
        "PERMUTATIONA", "PHI", "PIVOTBY", "POISSON.DIST", "QUARTILE.EXC", "QUARTILE.INC", "RANDARRAY", "RANK.AVG",
        "RANK.EQ", "REDUCE", "REGEXEXTRACT", "REGEXREPLACE", "REGEXTEST", "RRI", "SCAN", "SEC", "SECH", "SEQUENCE",
        "SHEET", "SHEETS", "SINGLE", "SKEW.P", "SORT", "SORTBY", "STDEV.P", "STDEV.S", "STOCKHISTORY", "SWITCH",
        "T.DIST", "T.DIST.2T", "T.DIST.RT", "T.INV", "T.INV.2T", "T.TEST", "TAKE", "TEXTAFTER", "TEXTBEFORE",
        "TEXTJOIN", "TEXTSPLIT", "TOCOL", "TOROW", "TRIMRANGE", "UNICHAR", "UNICODE", "UNIQUE", "VALUETOTEXT",
        "VAR.P", "VAR.S", "VSTACK", "WEBSERVICE", "WEIBULL.DIST", "WRAPCOLS", "WRAPROWS", "XLOOKUP", "XMATCH", "XOR",
        "Z.TEST",
    };

    private const string FuturePrefix = "_xlfn.";
    private const string WorksheetPrefix = "_xlws.";

    /// <summary>The formula as the file stores it: each future function called with <c>_xlfn.</c> (and <c>_xlws.</c>).</summary>
    public static string ToFile(string formula) => Prefixes(formula, add: true);

    /// <summary>The formula as the model keeps it: the <c>_xlfn.</c> and <c>_xlws.</c> prefixes of function calls removed.</summary>
    public static string FromFile(string formula) => Prefixes(formula, add: false);

    private static string Prefixes(string formula, bool add)
    {
        if (!add && !formula.Contains("_xl", StringComparison.OrdinalIgnoreCase))
        {
            return formula;
        }

        var builder = new StringBuilder(formula.Length + 16);
        var index = 0;
        while (index < formula.Length)
        {
            var character = formula[index];
            if (character is '"' or '\'' or '[')
            {
                var end = QuotedEnd(formula, index);
                builder.Append(formula, index, end - index);
                index = end;
                continue;
            }

            if ((char.IsAsciiLetter(character) || character == '_') && (index == 0 || !IsNameCharacter(formula[index - 1])))
            {
                var end = index;
                while (end < formula.Length && (char.IsLetterOrDigit(formula[end]) || formula[end] is '_' or '.'))
                {
                    end++;
                }

                var name = formula[index..end];
                if (end < formula.Length && formula[end] == '(')
                {
                    var function = name;
                    foreach (var prefix in (string[])[FuturePrefix, WorksheetPrefix])
                    {
                        if (function.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        {
                            function = function[prefix.Length..];
                        }
                    }

                    if (add && FutureFunctions.Contains(function))
                    {
                        builder.Append(FuturePrefix);
                        if (function.Equals("FILTER", StringComparison.OrdinalIgnoreCase) || function.Equals("SORT", StringComparison.OrdinalIgnoreCase))
                        {
                            builder.Append(WorksheetPrefix);
                        }
                    }

                    name = add && !FutureFunctions.Contains(function) ? name : function;
                }

                builder.Append(name);
                index = end;
                continue;
            }

            builder.Append(character);
            index++;
        }

        return builder.ToString();
    }

    /// <summary>The index after a string (<c>"…"</c>), a quoted sheet name (<c>'…'</c>) or a bracketed part starting at <paramref name="start"/>.</summary>
    private static int QuotedEnd(string formula, int start)
    {
        if (formula[start] == '[')
        {
            // Structured references nest ([[#This Row],[Col]]) and escape a bracket with an apostrophe ([Q']A]).
            var depth = 0;
            for (var index = start; index < formula.Length; index++)
            {
                if (formula[index] == '\'')
                {
                    index++;
                }
                else if (formula[index] == '[')
                {
                    depth++;
                }
                else if (formula[index] == ']' && --depth == 0)
                {
                    return index + 1;
                }
            }

            return formula.Length;
        }

        var close = formula[start];
        var end = start + 1;
        while (end < formula.Length && !(formula[end] == close && (close == ']' || end + 1 >= formula.Length || formula[end + 1] != close)))
        {
            end += formula[end] == close && close != ']' ? 2 : 1;
        }

        return Math.Min(end + 1, formula.Length);
    }

    public static string Shift(string formula, int rows, int columns)
    {
        var builder = new StringBuilder(formula.Length + 8);
        var index = 0;
        while (index < formula.Length)
        {
            var character = formula[index];
            if (character is '"' or '\'' or '[')
            {
                var end = QuotedEnd(formula, index);
                builder.Append(formula, index, end - index);
                index = end;
                continue;
            }

            if ((index == 0 || !IsNameCharacter(formula[index - 1])) && TryLineRange(formula, index, rows, columns, out var lineLength, out var moved))
            {
                builder.Append(moved);
                index += lineLength;
                continue;
            }

            if ((index == 0 || !IsNameCharacter(formula[index - 1])) && TryReference(formula, index, out var length, out var reference))
            {
                builder.Append(Move(reference, rows, columns));
                index += length;
                continue;
            }

            builder.Append(character);
            index++;
        }

        return builder.ToString();
    }

    /// <summary>A whole-column (<c>A:C</c>, <c>$A:$A</c>) or whole-row (<c>1:3</c>) reference, moved.</summary>
    private static bool TryLineRange(string formula, int start, int rows, int columns, out int length, out string moved)
    {
        length = 0;
        moved = string.Empty;
        if (!TryLine(formula, start, out var firstEnd, out var firstAbsolute, out var first, out var isColumn)
            || firstEnd >= formula.Length || formula[firstEnd] != ':'
            || !TryLine(formula, firstEnd + 1, out var end, out var lastAbsolute, out var last, out var lastIsColumn)
            || lastIsColumn != isColumn
            || (end < formula.Length && (IsNameCharacter(formula[end]) || formula[end] is '(' or '!')))
        {
            return false;
        }

        var offset = isColumn ? columns : rows;
        var limit = isColumn ? CellReference.MaxColumn : CellReference.MaxRow;
        var from = firstAbsolute ? first : first + offset;
        var to = lastAbsolute ? last : last + offset;
        length = end - start;
        if (from < 1 || to < 1 || from > limit || to > limit)
        {
            moved = "#REF!";
            return true;
        }

        string Text(bool absolute, int value) => (absolute ? "$" : string.Empty)
            + (isColumn ? CellReference.ColumnName(value) : value.ToString(CultureInfo.InvariantCulture));
        moved = Text(firstAbsolute, from) + ":" + Text(lastAbsolute, to);
        return true;
    }

    /// <summary>One side of a line range: <c>$?letters</c> (a column) or <c>$?digits</c> (a row), nothing else.</summary>
    private static bool TryLine(string formula, int start, out int end, out bool absolute, out int value, out bool isColumn)
    {
        end = start;
        value = 0;
        absolute = end < formula.Length && formula[end] == '$';
        if (absolute) end++;
        var begin = end;
        isColumn = end < formula.Length && char.IsAsciiLetter(formula[end]);
        while (end < formula.Length && (isColumn ? char.IsAsciiLetter(formula[end]) : char.IsAsciiDigit(formula[end])) && end - begin < 7)
        {
            value = isColumn ? (value * 26) + (char.ToUpperInvariant(formula[end]) - 'A' + 1) : (value * 10) + (formula[end] - '0');
            end++;
        }

        var limit = isColumn ? CellReference.MaxColumn : CellReference.MaxRow;
        return end > begin && (!isColumn || end - begin <= 3) && value is >= 1 && value <= limit
            && (end >= formula.Length || !char.IsAsciiLetterOrDigit(formula[end]));
    }

    // Any letter: a name such as Umsätze2024 must not end in what looks like a reference (TZE2024).
    private static bool IsNameCharacter(char character) => char.IsLetterOrDigit(character) || character is '_' or '.' or '$';

    private readonly record struct Reference(bool AbsoluteColumn, int Column, bool AbsoluteRow, int Row);

    private static bool TryReference(string formula, int start, out int length, out Reference reference)
    {
        length = 0;
        reference = default;
        var index = start;
        var absoluteColumn = index < formula.Length && formula[index] == '$';
        if (absoluteColumn) index++;
        var letters = index;
        while (index < formula.Length && char.IsAsciiLetter(formula[index]) && index - letters < 3) index++;
        if (index == letters) return false;
        var columnText = formula[letters..index];
        var absoluteRow = index < formula.Length && formula[index] == '$';
        if (absoluteRow) index++;
        var digits = index;
        while (index < formula.Length && char.IsAsciiDigit(formula[index])) index++;
        if (index == digits || (index < formula.Length && (IsNameCharacter(formula[index]) || formula[index] is '(' or '!')))
        {
            return false;
        }

        var column = 0;
        foreach (var letter in columnText)
        {
            column = (column * 26) + (char.ToUpperInvariant(letter) - 'A' + 1);
        }

        if (!int.TryParse(formula.AsSpan(digits, index - digits), NumberStyles.None, CultureInfo.InvariantCulture, out var row)
            || column > CellReference.MaxColumn || row is < 1 or > CellReference.MaxRow)
        {
            return false;
        }

        length = index - start;
        reference = new Reference(absoluteColumn, column, absoluteRow, row);
        return true;
    }

    private static string Move(Reference reference, int rows, int columns)
    {
        var column = reference.AbsoluteColumn ? reference.Column : reference.Column + columns;
        var row = reference.AbsoluteRow ? reference.Row : reference.Row + rows;
        if (column is < 1 or > CellReference.MaxColumn || row is < 1 or > CellReference.MaxRow)
        {
            return "#REF!";
        }

        return (reference.AbsoluteColumn ? "$" : string.Empty) + CellReference.ColumnName(column)
            + (reference.AbsoluteRow ? "$" : string.Empty) + row.ToString(CultureInfo.InvariantCulture);
    }
}
