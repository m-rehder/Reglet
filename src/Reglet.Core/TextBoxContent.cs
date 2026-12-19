namespace Reglet;

/// <summary>What a reader puts into a text box, which holds paragraphs, headings, form fields, lists and tables (ADR-0022).</summary>
internal static class TextBoxContent
{
    /// <summary>
    /// The text of a box as blocks it can hold: a picture stands in a paragraph of its own, and a box inside the box gives
    /// its blocks. <paramref name="simplified"/> tells that something was flattened or left out.
    /// </summary>
    internal static List<Block> Flatten(IEnumerable<Block> blocks, out bool simplified)
    {
        var changed = false;
        var result = Add(blocks);
        simplified = changed;
        return result;

        // The same holds inside the items of a list and the cells of a table in the box.
        List<Block> Add(IEnumerable<Block> from)
        {
            ReaderGuard.EnsureStack();
            var list = new List<Block>();
            foreach (var block in from)
            {
                switch (block)
                {
                    case Paragraph or Heading or FormField:
                        list.Add(block);
                        continue;
                    case ListBlock items:
                        list.Add(new ListBlock(items.NumberingName, items.Items.Select(item => new ListItem(NotEmpty(Add(item.Blocks))))) { NestingLevel = items.NestingLevel });
                        continue;
                    case TableBlock table:
                        list.Add(table.WithRows(table.Rows.Select(row => row.WithCells(row.Cells.Select(cell => cell.WithBlocks(NotEmpty(Add(cell.Blocks))))))));
                        continue;
                    case ImageBlock image:
                        list.Add(new Paragraph([new InlineImage(image)]));
                        continue;
                    case DrawingShape { Content: { } content }:
                        list.AddRange(Add(content));
                        break;
                    case PositionedArea area:
                        list.AddRange(Add(area.Items));
                        break;
                }

                changed = true;
            }

            return list;
        }
    }

    private static List<Block> NotEmpty(List<Block> blocks)
    {
        if (blocks.Count == 0)
        {
            blocks.Add(new Paragraph(Array.Empty<Inline>()));
        }

        return blocks;
    }

    /// <summary>Whether blocks are what a text box holds: paragraphs, headings, form fields, and lists and tables of them.</summary>
    internal static bool Holds(IEnumerable<Block> blocks) => blocks.All(block => block switch
    {
        Paragraph or Heading or FormField => true,
        ListBlock list => list.Items.All(item => Holds(item.Blocks)),
        TableBlock table => table.Rows.All(row => row.Cells.All(cell => Holds(cell.Blocks))),
        _ => false,
    });
}
