namespace DocLensMcp.Ingestion;

/// <summary>
/// One <c>li</c> outside any heading and pre: the block its bullet starts and the line of that block's text it is on,
/// the block and line its text ends on (that block's last, when <see cref="LastLine"/> is <see cref="ToTheEnd"/>), how
/// many items it is nested in and its number in a numbered list, or null in a bulleted one. The walk sets its end when
/// the item ends and counts its lines in the text of its blocks as they are trimmed.
/// </summary>
internal sealed class HtmlItem
{
    /// <summary>The last line of a block, for an item whose text ends with a block the walk has already finished.</summary>
    public const int ToTheEnd = int.MaxValue;

    public int FirstBlock { get; init; }
    public int FirstLine { get; set; }
    public int LastBlock { get; set; } = -1;
    public int LastLine { get; set; } = ToTheEnd;
    public int Depth { get; init; }
    public int? Number { get; init; }
}

/// <summary>What the walk read: the document's blocks, and its list items, in document order, an item before those in it.</summary>
internal sealed record HtmlContent(IReadOnlyList<HtmlBlock> Blocks, IReadOnlyList<HtmlItem> Items);

/// <summary>
/// The list items of an HTML document placed in the text its blocks are laid out as, told of each block as it is laid
/// out: an item starts at the start of the line its bullet is on and ends at the end of its last line, each line of a
/// block's text found among the lines its normalized text kept. An item in a block that is never laid out is left out.
/// </summary>
internal sealed class HtmlItemPlacer
{
    private readonly IReadOnlyList<HtmlItem> _items;
    private readonly List<int> _byEnd;
    private readonly int[] _starts;
    private readonly int[] _ends;
    private int _nextStart;
    private int _nextEnd;

    public HtmlItemPlacer(IReadOnlyList<HtmlItem> items)
    {
        _items = items;
        _byEnd = Enumerable.Range(0, items.Count).OrderBy(i => items[i].LastBlock).ToList();
        _starts = Enumerable.Repeat(-1, items.Count).ToArray();
        _ends = Enumerable.Repeat(-1, items.Count).ToArray();
    }

    /// <summary>
    /// Block <paramref name="block"/>, laid out from <paramref name="at"/> to <paramref name="end"/>, its normalized text
    /// <paramref name="content"/> from <paramref name="contentAt"/>; <paramref name="origins"/> gives the line of the
    /// block's text each of its lines was read from.
    /// </summary>
    public void Laid(int block, int at, int end, string content, int contentAt, IReadOnlyList<int> origins)
    {
        List<int>? lineStarts = null;
        for (; _nextStart < _items.Count && _items[_nextStart].FirstBlock <= block; _nextStart++)
        {
            if (_items[_nextStart].FirstBlock == block)
                _starts[_nextStart] = contentAt + Start(LineFrom(origins, _items[_nextStart].FirstLine));
        }
        for (; _nextEnd < _byEnd.Count && _items[_byEnd[_nextEnd]].LastBlock <= block; _nextEnd++)
        {
            var item = _items[_byEnd[_nextEnd]];
            if (item.LastBlock != block)
                continue;
            _ends[_byEnd[_nextEnd]] = item.LastLine == HtmlItem.ToTheEnd ? end : contentAt + End(LineTo(origins, item.LastLine));
        }

        int Start(int line) => (lineStarts ??= LineStarts(content))[Math.Min(line, lineStarts.Count - 1)];

        int End(int line)
        {
            lineStarts ??= LineStarts(content);
            return line + 1 < lineStarts.Count ? lineStarts[line + 1] - 1 : content.Length;
        }
    }

    /// <summary>The items laid out, in document order, an item before those in it.</summary>
    public List<ListItem> Placed()
    {
        var placed = new List<ListItem>();
        for (var i = 0; i < _items.Count; i++)
        {
            if (_starts[i] >= 0 && _ends[i] > _starts[i])
                placed.Add(new ListItem(_starts[i], _ends[i], _items[i].Depth, _items[i].Number));
        }
        return placed;
    }

    /// <summary>The first line of the normalized text read from <paramref name="line"/> of the block's text or a later one.</summary>
    private static int LineFrom(IReadOnlyList<int> origins, int line) => Math.Min(FirstAbove(origins, line - 1), origins.Count - 1);

    /// <summary>The last line of the normalized text read from <paramref name="line"/> of the block's text or an earlier one.</summary>
    private static int LineTo(IReadOnlyList<int> origins, int line) => Math.Max(FirstAbove(origins, line) - 1, 0);

    /// <summary>The first index whose origin is past <paramref name="line"/>, or the count when none is; the origins only ever rise.</summary>
    private static int FirstAbove(IReadOnlyList<int> origins, int line)
    {
        var (lo, hi) = (0, origins.Count);
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (origins[mid] <= line)
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo;
    }

    private static List<int> LineStarts(string content)
    {
        var starts = new List<int> { 0 };
        for (var i = content.IndexOf('\n', StringComparison.Ordinal); i >= 0; i = content.IndexOf('\n', i + 1))
            starts.Add(i + 1);
        return starts;
    }
}
