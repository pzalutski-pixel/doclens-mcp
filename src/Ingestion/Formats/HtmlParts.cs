namespace DocLensMcp.Ingestion;

/// <summary>
/// One list item, table, row or pre of the page, outside any heading: the block its text starts in and the line of that
/// block's text it starts on, the block and line its text ends on (that block's last, when <see cref="LastLine"/> is
/// <see cref="ToTheEnd"/>), and, for an item, its number in a numbered list. The walk sets its end when the element ends
/// and counts its lines in the text of its blocks as they are trimmed; laying the blocks out gives its span.
/// </summary>
internal sealed class HtmlPart
{
    /// <summary>The last line of a block, for a part whose text ends with a block the walk has already finished.</summary>
    public const int ToTheEnd = int.MaxValue;

    public required BlockKind Kind { get; init; }
    public int FirstBlock { get; init; }
    public int FirstLine { get; set; }
    public int LastBlock { get; set; } = -1;
    public int LastLine { get; set; } = ToTheEnd;
    public int? Number { get; init; }

    /// <summary>A row's table; null for every other part.</summary>
    public HtmlPart? Table { get; init; }

    /// <summary>How many cells a row holds, or rows a table.</summary>
    public int Count { get; set; }

    /// <summary>Whether a row holds a cell that is no <c>th</c>.</summary>
    public bool HoldsData { get; set; }

    /// <summary>A table's rows that say what its columns are.</summary>
    public List<HtmlPart> HeaderRows { get; } = new();

    /// <summary>
    /// A row read to its end, counted in its table. It says what the columns are when it is in the table's thead, which
    /// <paramref name="inHead"/> says, with no row before that one's, or is the table's first and holds no cell but th.
    /// </summary>
    public void CountIn(bool inHead)
    {
        if (Table == null)
            return;
        if (Table.HeaderRows.Count == Table.Count && (inHead || (Table.Count == 0 && Count > 0 && !HoldsData)))
            Table.HeaderRows.Add(this);
        Table.Count++;
    }

    /// <summary>Whether a table holds a heading: it lays out the page rather than listing anything, so neither it nor its rows are blocks.</summary>
    public bool LaysOutThePage { get; set; }

    public int Start { get; set; } = -1;
    public int End { get; set; } = -1;
}

/// <summary>
/// The parts of an HTML document placed in the text its blocks are laid out as, told of each block as it is laid out: a
/// part starts at the start of its first line and ends at the end of its last, each line of a block's text found among the
/// lines its normalized text kept. A part in a block that is never laid out is left out.
/// </summary>
internal sealed class HtmlPartPlacer
{
    private readonly IReadOnlyList<HtmlPart> _parts;
    private readonly List<HtmlPart> _byEnd;
    private int _nextStart;
    private int _nextEnd;

    public HtmlPartPlacer(IReadOnlyList<HtmlPart> parts)
    {
        _parts = parts;
        _byEnd = parts.OrderBy(p => p.LastBlock).ToList();
    }

    /// <summary>
    /// Block <paramref name="block"/>, laid out from <paramref name="at"/> to <paramref name="end"/>, its normalized text
    /// <paramref name="content"/>; <paramref name="origins"/> gives the line of the block's text each of its lines was read
    /// from. A part that starts on a block's first line, or ends with the block, takes in the fences a pre is laid out in.
    /// </summary>
    public void Laid(int block, int at, int end, string content, IReadOnlyList<int> origins)
    {
        List<int>? lineStarts = null;
        for (; _nextStart < _parts.Count && _parts[_nextStart].FirstBlock <= block; _nextStart++)
        {
            var part = _parts[_nextStart];
            if (part.FirstBlock == block)
                part.Start = at + (part.FirstLine <= 0 ? 0 : Start(LineFrom(origins, part.FirstLine)));
        }
        for (; _nextEnd < _byEnd.Count && _byEnd[_nextEnd].LastBlock <= block; _nextEnd++)
        {
            var part = _byEnd[_nextEnd];
            if (part.LastBlock == block)
                part.End = part.LastLine == HtmlPart.ToTheEnd ? end : at + End(LineTo(origins, part.LastLine));
        }

        int Start(int line) => (lineStarts ??= LineStarts(content))[Math.Min(line, lineStarts.Count - 1)];

        int End(int line)
        {
            lineStarts ??= LineStarts(content);
            return line + 1 < lineStarts.Count ? lineStarts[line + 1] - 1 : content.Length;
        }
    }

    /// <summary>The parts laid out in <paramref name="text"/>, in document order, a part before those in it.</summary>
    public List<DocumentBlock> Placed(string text) => _parts
        .Where(p => p.Start >= 0 && p.End > p.Start && !(p.Table ?? p).LaysOutThePage)
        .Select(p => new DocumentBlock(p.Kind, p.Start, p.End)
        {
            Number = p.Number,
            Header = DocumentBlock.HeaderOf(p.HeaderRows.Where(r => r.Start >= 0 && r.End > r.Start).Select(r => text[r.Start..r.End]))
        })
        .ToList();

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
