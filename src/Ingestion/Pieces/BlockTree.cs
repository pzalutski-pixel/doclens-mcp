namespace DocLensMcp.Ingestion;

/// <summary>A <see cref="DocumentBlock"/> with the blocks nested in it, in document order.</summary>
internal sealed record BlockNode(DocumentBlock Block, List<BlockNode> Inner)
{
    public BlockKind Kind => Block.Kind;

    public int Start => Block.Start;

    public int End => Block.End;
}

/// <summary>The blocks of a document nested by their spans, and what a cut asks of them by offset.</summary>
internal static class BlockTree
{
    /// <summary>
    /// The outermost of <paramref name="blocks"/>, which are in document order, each before the ones nested in it. A block
    /// that starts with its line lies before the marker of an item on that line, so a nested block is kept to its parent's span.
    /// </summary>
    public static List<BlockNode> Of(IReadOnlyList<DocumentBlock> blocks)
    {
        var outermost = new List<BlockNode>();
        var open = new Stack<BlockNode>();
        foreach (var block in blocks)
        {
            while (open.Count > 0 && open.Peek().End <= block.Start)
                open.Pop();
            var node = new BlockNode(open.TryPeek(out var parent)
                ? block with { Start = Math.Max(parent.Start, block.Start), End = Math.Min(parent.End, block.End) }
                : block, new List<BlockNode>());
            (parent?.Inner ?? outermost).Add(node);
            open.Push(node);
        }
        return outermost;
    }

    /// <summary>
    /// The outermost blocks that start from <paramref name="start"/> to before <paramref name="end"/>, in order, each kept
    /// to <paramref name="end"/>. A section may start inside a block and end inside another: of a block that starts before it,
    /// the blocks nested in that one are looked at.
    /// </summary>
    public static IEnumerable<BlockNode> Within(IReadOnlyList<BlockNode> blocks, int start, int end)
    {
        for (var i = FirstEndingAfter(blocks, start); i < blocks.Count && blocks[i].Start < end; i++)
        {
            if (blocks[i].Start >= start)
            {
                yield return blocks[i].End <= end ? blocks[i] : blocks[i] with { Block = blocks[i].Block with { End = end } };
                continue;
            }
            foreach (var inner in Within(blocks[i].Inner, start, end))
                yield return inner;
        }
    }

    /// <summary>The index of the first of <paramref name="blocks"/>, none of which overlap, that ends after <paramref name="at"/>, or the count when none does.</summary>
    public static int FirstEndingAfter(IReadOnlyList<BlockNode> blocks, int at)
    {
        var (lo, hi) = (0, blocks.Count);
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (blocks[mid].End <= at)
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo;
    }
}
