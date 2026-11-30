namespace DocLensMcp.Ingestion;

/// <summary>
/// The spans of a normalized text its code blocks occupy, from the opening fence's line to the closing
/// fence's (to the block's last line when the document never closes it), in document order: where a
/// piece is never cut unless one block alone is larger than a piece may be.
/// </summary>
internal sealed class CodeRegions
{
    private readonly List<(int Start, int End)> _spans = new();

    public CodeRegions(string text, IReadOnlyList<CodeBlock> blocks)
    {
        if (blocks.Count == 0)
            return;
        var lines = new TextLines(text);
        foreach (var block in blocks.OrderBy(b => b.CharStart))
        {
            // A block's content starts on the line after its opening fence, and an empty one ends where it starts.
            var start = lines.Start(lines.LineOf(Math.Max(0, block.CharStart - 1)));
            var last = lines.LineOf(block.CharEnd);
            var end = block.Closed && block.CharEnd > block.CharStart ? lines.End(last + 1) : lines.End(last);
            if (_spans.Count > 0 && start < _spans[^1].End)
                _spans[^1] = (_spans[^1].Start, Math.Max(end, _spans[^1].End));
            else
                _spans.Add((start, end));
        }
    }

    /// <summary>Whether a cut at <paramref name="at"/> would fall inside a code block.</summary>
    public bool Inside(int at)
    {
        var i = LastStartingBefore(at);
        return i >= 0 && at < _spans[i].End;
    }

    /// <summary>Whether the text from <paramref name="start"/> to <paramref name="end"/> lies inside one code block.</summary>
    public bool Holds(int start, int end)
    {
        var i = LastStartingBefore(start + 1);
        return i >= 0 && end <= _spans[i].End;
    }

    /// <summary>The code blocks the text from <paramref name="start"/> to <paramref name="end"/> holds, each cut to that text, in order.</summary>
    public IEnumerable<(int Start, int End)> Within(int start, int end)
    {
        for (var i = Math.Max(0, LastStartingBefore(start + 1)); i < _spans.Count && _spans[i].Start < end; i++)
        {
            if (_spans[i].End > start)
                yield return (Math.Max(start, _spans[i].Start), Math.Min(end, _spans[i].End));
        }
    }

    /// <summary>The index of the last span that starts before <paramref name="at"/>, or -1 when none does.</summary>
    private int LastStartingBefore(int at)
    {
        var (lo, hi) = (0, _spans.Count - 1);
        var found = -1;
        while (lo <= hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (_spans[mid].Start < at)
                (found, lo) = (mid, mid + 1);
            else
                hi = mid - 1;
        }
        return found;
    }
}
