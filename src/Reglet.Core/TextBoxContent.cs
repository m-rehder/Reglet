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

}
