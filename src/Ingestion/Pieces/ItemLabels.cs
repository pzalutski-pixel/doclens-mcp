using System.Globalization;

namespace DocLensMcp.Ingestion;

/// <summary>
/// The label a piece of a numbered list item carries in search answers and the map: the item's number and the start of
/// its first sentence, <c>135. A behavior named like a library one.</c> A piece that starts in a numbered item is labelled
/// by it, by the outermost one where numbered items nest; any other by the first of the least nested numbered items that
/// start in it. When the piece also holds the items numbered on from that one in the same list, the label's number is
/// the range they make, <c>3–7.</c> A piece that holds no numbered item has no label.
/// </summary>
internal static class ItemLabels
{
    /// <summary>The most characters of an item's first sentence a label holds; a longer one is cut at a space and marked.</summary>
    public const int LeadLength = 60;

    /// <summary>How far past its marker an item is read for its first sentence.</summary>
    private const int LeadScan = 4 * LeadLength;

    /// <summary>
    /// The label of the piece from <paramref name="start"/> to <paramref name="end"/> of <paramref name="text"/>, whose
    /// blocks are <paramref name="blocks"/>, or null when it has none.
    /// </summary>
    public static string? Of(string text, IReadOnlyList<BlockNode> blocks, int start, int end)
    {
        var (beside, first) = Holding(blocks, start);
        if (first < 0)
            (beside, first, _) = Starting(blocks, start, end, depth: 0);
        if (first < 0)
            return null;

        var number = beside[first].Block.Number!.Value;
        var last = number;
        for (var i = first + 1; i < beside.Count && beside[i].Start < end; i++)
        {
            if (beside[i].Kind != BlockKind.Item)
                continue;
            if (beside[i].Block.Number != last + 1)
                break;
            last++;
        }
        var numbers = last > number
            ? string.Create(CultureInfo.InvariantCulture, $"{number}–{last}.")
            : string.Create(CultureInfo.InvariantCulture, $"{number}.");
        var lead = Lead(text, beside[first].Block);
        return lead.Length == 0 ? numbers : numbers + " " + lead;
    }

    /// <summary>The outermost numbered item <paramref name="at"/> lies in, by its index among the blocks beside it, which is -1 when it lies in none.</summary>
    private static (IReadOnlyList<BlockNode> Beside, int Index) Holding(IReadOnlyList<BlockNode> blocks, int at)
    {
        while (true)
        {
            var i = BlockTree.FirstEndingAfter(blocks, at);
            if (i == blocks.Count || blocks[i].Start > at)
                return (blocks, -1);
            if (blocks[i].Block.Number != null)
                return (blocks, i);
            blocks = blocks[i].Inner;
        }
    }

    /// <summary>
    /// The first of the least nested numbered items that start from <paramref name="start"/> to before <paramref name="end"/>,
    /// by its index among the blocks beside it, which is -1 when none does, and how many items it is nested in, where
    /// <paramref name="blocks"/> are nested in <paramref name="depth"/>.
    /// </summary>
    private static (IReadOnlyList<BlockNode> Beside, int Index, int Depth) Starting(IReadOnlyList<BlockNode> blocks, int start, int end, int depth)
    {
        var found = (Beside: blocks, Index: -1, Depth: int.MaxValue);
        for (var i = BlockTree.FirstEndingAfter(blocks, start); i < blocks.Count && blocks[i].Start < end && found.Depth > depth; i++)
        {
            if (blocks[i].Block.Number != null && blocks[i].Start >= start)
                return (blocks, i, depth);
            var inner = Starting(blocks[i].Inner, start, end, blocks[i].Kind == BlockKind.Item ? depth + 1 : depth);
            if (inner.Depth < found.Depth)
                found = inner;
        }
        return found;
    }

    /// <summary>The start of an item's first sentence after its marker, on one line, cut at a space and marked when it is long.</summary>
    private static string Lead(string text, DocumentBlock item)
    {
        var at = item.Start;
        var end = Math.Min(item.End, text.Length);
        while (at < end && text[at] is ' ' or '>')
            at++;
        while (at < end && char.IsAsciiDigit(text[at]))
            at++;
        if (at < end && text[at] is '.' or ')')
            at++;
        var scan = Math.Min(end, at + LeadScan);
        var sentences = SentenceBreaks.Sentences(text, at, scan);
        if (sentences.Count == 0)
            return "";
        var (from, to) = sentences[0];
        var sentence = string.Join(' ', text[from..to].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (sentence.Length <= LeadLength)
            return sentence;
        var stop = sentence.LastIndexOf(' ', LeadLength);
        if (stop < LeadLength / 2)
            stop = char.IsHighSurrogate(sentence[LeadLength - 1]) ? LeadLength - 1 : LeadLength;
        return sentence[..stop] + "…";
    }
}
