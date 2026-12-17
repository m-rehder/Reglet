namespace Reglet;

/// <summary>What a reader puts into a text box, which holds paragraphs, headings and form fields only (ADR-0022).</summary>
internal static class TextBoxContent
{
    /// <summary>
    /// The text of a box as blocks it can hold: a picture stands in a paragraph of its own, and a list, a table or a box
    /// inside the box gives its paragraphs. <paramref name="simplified"/> tells that something was flattened or left out.
    /// </summary>
    internal static List<Block> Flatten(IEnumerable<Block> blocks, out bool simplified)
    {
        var result = new List<Block>();
        var changed = false;
        Add(blocks);
        simplified = changed;
        return result;

        void Add(IEnumerable<Block> from)
        {
            ReaderGuard.EnsureStack();
            foreach (var block in from)
            {
                switch (block)
                {
                    case Paragraph or Heading or FormField:
                        result.Add(block);
                        continue;
                    case ImageBlock image:
                        result.Add(new Paragraph([new InlineImage(image)]));
                        continue;
                    case ListBlock list:
                        Add(list.Items.SelectMany(item => item.Blocks));
                        break;
                    case TableBlock table:
                        Add(table.Rows.SelectMany(row => row.Cells).SelectMany(cell => cell.Blocks));
                        break;
                    case DrawingShape { Content: { } content }:
                        Add(content);
                        break;
                    case PositionedArea area:
                        Add(area.Items);
                        break;
                }

                changed = true;
            }
        }
    }

    /// <summary>
    /// The height in points the content of a box needs at this width, for a box that grows with it.
    /// </summary>
    // shortcut: estimated (half an em a character, 1.2 em a line); measure it when text in such boxes is cut off.
    internal static double EstimateHeight(IEnumerable<Block> content, double width, Length fontSize)
    {
        var height = 0.0;
        foreach (var block in content)
        {
            var (inlines, style) = block switch
            {
                Paragraph paragraph => (paragraph.Inlines, paragraph.Style),
                Heading heading => (heading.Inlines, heading.Style),
                _ => ([], ParagraphStyle.Default),
            };
            var size = style.FontSize ?? fontSize;
            var line = inlines.OfType<TextRun>().Select(run => run.FontSize ?? size).Append(size).Max(each => each.Points);
            var text = inlines.OfType<TextRun>().Sum(run => run.Text.Length * (run.FontSize ?? size).Points / 2);
            height += (Math.Ceiling(Math.Max(1, text / Math.Max(1, width))) * 1.2 * line)
                + inlines.OfType<InlineImage>().Sum(picture => picture.Image.Height?.Points ?? 0)
                + (style.SpaceBefore?.Points ?? 0) + (style.SpaceAfter?.Points ?? 0);
        }

        return height;
    }
}
