namespace DocLensMcp.Ingestion;

/// <summary>
/// The paragraphs of a span of normalized text: the runs between blank lines, each with the code blocks and tables it
/// holds, a blank line inside one of those left inside it. The normalized text holds no run of blank lines and no line of
/// whitespace alone, so a blank line is exactly two line feeds. <see cref="PieceCascade"/> joins consecutive paragraphs
/// while they fit.
/// </summary>
internal static class ParagraphGrouper
{
    /// <summary>
    /// The paragraphs from <paramref name="start"/> to <paramref name="end"/>, in order, at their offsets in the whole text;
    /// <paramref name="blocks"/> are the blocks there, in order.
    /// </summary>
    public static IEnumerable<(int Start, int End, List<BlockNode> Blocks)> Paragraphs(string text, int start, int end, List<BlockNode> blocks)
    {
        var (from, at) = (start, start);
        var (first, next) = (0, 0);
        while (at < end)
        {
            var blank = text.IndexOf("\n\n", at, end - at, StringComparison.Ordinal);
            if (blank < 0)
                break;
            while (next < blocks.Count && blocks[next].End <= blank)
                next++;
            if (next < blocks.Count && blocks[next].Start < blank)
            {
                at = blocks[next].End;
                continue;
            }
            if (blank > from)
                yield return (from, blank, blocks.GetRange(first, next - first));
            from = at = blank + 2;
            first = next;
        }
        if (end > from)
            yield return (from, end, blocks.GetRange(first, blocks.Count - first));
    }
}
