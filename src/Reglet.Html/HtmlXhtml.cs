using System.Text;
using System.Xml;

namespace Reglet;

/// <summary>
/// Writes HTML as XHTML (ADR-0050): the tree the tolerant parser builds (implied end tags, void elements, unquoted
/// attributes, any case) in XML syntax, so an XML parser reads it.
/// </summary>
internal static class HtmlXhtml
{
    internal static string Write(string html, bool utf8 = false)
    {
        var root = HtmlParser.Parse(html);
        if (utf8)
        {
            MarkUtf8(root);
        }

        var output = new StringBuilder("<!DOCTYPE html>\n");
        // XML has one root: what stands beside the html element (text after </html>, a fragment) goes into the body, as
        // a browser puts it there.
        var document = root.Children.FirstOrDefault(child => child.Name == "html");
        var stray = root.Children.Where(child => child != document && !(child.IsText && string.IsNullOrWhiteSpace(child.Text))).ToList();
        if (document is null)
        {
            output.Append("<html><body>");
            foreach (var child in stray)
            {
                Write(child, output, raw: false);
            }

            return output.Append("</body></html>").ToString();
        }

        (document.Children.FirstOrDefault(child => child.Name == "body") ?? document).Children.AddRange(stray);
        Write(document, output, raw: false);
        return output.ToString();
    }

    // Recursion is bounded by the parser's depth limit (256).
    private static void Write(HtmlNode node, StringBuilder output, bool raw)
    {
        if (node.IsText)
        {
            Escape(node.Text, output, attribute: false, raw);
            return;
        }

        var name = node.Name!;
        if (name == "script")
        {
            return; // a template runs no script, and its content is not kept by the parser
        }

        // A name XML cannot take (o:p from Word, a prefix without a namespace) keeps its content and loses the tag.
        var valid = IsName(name);
        if (valid)
        {
            output.Append('<').Append(name);
            foreach (var (attribute, value) in node.Attributes)
            {
                if (IsName(attribute) && attribute != "xmlns") // the template's elements stay in no namespace
                {
                    output.Append(' ').Append(attribute).Append("=\"");
                    Escape(value, output, attribute: true, raw: false);
                    output.Append('"');
                }
            }

            if (HtmlParser.Void.Contains(name))
            {
                output.Append(" />");
                return;
            }

            output.Append('>');
        }

        foreach (var child in node.Children)
        {
            Write(child, output, raw || name == "style");
        }

        if (valid)
        {
            output.Append("</").Append(name).Append('>');
        }
    }

    /// <summary>The meta tags name UTF-8 (<c>charset</c>, or the <c>charset</c> in a content type), as the text is saved.</summary>
    private static void MarkUtf8(HtmlNode root)
    {
        var stack = new Stack<HtmlNode>([root]);
        while (stack.TryPop(out var node))
        {
            foreach (var child in node.Children)
            {
                stack.Push(child);
            }

            if (node.Name != "meta")
            {
                continue;
            }

            if (node.Attribute("charset") is not null)
            {
                node.Attributes["charset"] = "utf-8";
            }

            if (node.Attribute("content") is { } content && content.Contains("charset", StringComparison.OrdinalIgnoreCase))
            {
                node.Attributes["content"] = System.Text.RegularExpressions.Regex.Replace(content, @"charset\s*=\s*[^;\s""']+", "charset=utf-8",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            }
        }
    }

    private static bool IsName(string name)
    {
        try
        {
            XmlConvert.VerifyNCName(name);
            return true;
        }
        catch (XmlException)
        {
            return false;
        }
    }

    /// <summary>
    /// Escapes for XML and leaves out characters XML does not allow. In a style sheet <c>&gt;</c> stays as it is: it is
    /// the child combinator, and XML needs only <c>&lt;</c> and <c>&amp;</c> escaped.
    /// </summary>
    private static void Escape(string text, StringBuilder output, bool attribute, bool raw)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                output.Append(c).Append(text[++i]);
                continue;
            }

            switch (c)
            {
                case '&': output.Append("&amp;"); break;
                case '<': output.Append("&lt;"); break;
                // In a style sheet > stays raw (the child combinator), but "]]>" may not stand in XML text.
                case '>' when !raw || (i >= 2 && text[i - 1] == ']' && text[i - 2] == ']'): output.Append("&gt;"); break;
                case '"' when attribute: output.Append("&quot;"); break;
                case '\t' or '\n' or '\r' when attribute: output.Append("&#").Append((int)c).Append(';'); break;
                default:
                    if (XmlConvert.IsXmlChar(c))
                    {
                        output.Append(c);
                    }

                    break;
            }
        }
    }
}
