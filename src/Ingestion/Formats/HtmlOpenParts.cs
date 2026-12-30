namespace DocLensMcp.Ingestion;

/// <summary>
/// The items, tables, rows and pres of a page as <see cref="HtmlBlocks"/> meets them: the ones being read, innermost last,
/// and all of them, in document order. One inside a heading is the heading's text and no part.
/// </summary>
internal sealed class HtmlOpenParts
{
    private readonly List<HtmlPart> _read = new();

    // The parts being read, null for one inside a heading.
    private readonly List<HtmlPart?> _open = new();

    // The starts (false) and ends (true) of parts counted in lines of the prose not yet a block.
    private readonly List<(HtmlPart Part, bool End)> _inProse = new();
    private bool _inHeading;

    /// <summary>The parts that hold text, in document order, a part before those in it.</summary>
    public List<HtmlPart> Read() => _read.Where(p => p.LastBlock >= p.FirstBlock).ToList();

    /// <summary>The row whose cell is being read, or null in no cell, in a list inside a cell, or in a heading.</summary>
    public HtmlPart? Row => !_inHeading && _open.Count > 0 && _open[^1] is { Kind: BlockKind.Row } row ? row : null;

    /// <summary>A heading that starts, or ends when <paramref name="open"/> is false: a table that holds one lays out the page.</summary>
    public void Heading(bool open)
    {
        _inHeading = open;
        foreach (var part in _open)
        {
            if (part is { Kind: BlockKind.Table })
                part.LaysOutThePage = true;
        }
    }

    /// <summary>A part that starts on line <paramref name="line"/> of the prose that block <paramref name="block"/> is made of.</summary>
    public void Open(BlockKind kind, int? number, int block, int line)
    {
        HtmlPart? part = null;
        if (!_inHeading)
        {
            part = new HtmlPart
            {
                Kind = kind,
                FirstBlock = block,
                FirstLine = line,
                Number = number,
                Table = kind == BlockKind.Row ? _open.FindLast(p => p is { Kind: BlockKind.Table }) : null
            };
            _read.Add(part);
            _inProse.Add((part, false));
        }
        _open.Add(part);
    }

    /// <summary>
    /// The end of the innermost part, which it returns: on <paramref name="lastTextLine"/>, the last line that holds text of
    /// the prose that block <paramref name="block"/> is made of, or, when that is -1, at the end of the block before it.
    /// </summary>
    public HtmlPart? Close(int block, int lastTextLine)
    {
        if (_open.Count == 0)
            return null;
        var part = _open[^1];
        _open.RemoveAt(_open.Count - 1);
        if (part == null)
            return null;
        if (lastTextLine < 0)
        {
            (part.LastBlock, part.LastLine) = (block - 1, HtmlPart.ToTheEnd);
            return part;
        }
        (part.LastBlock, part.LastLine) = (block, lastTextLine);
        _inProse.Add((part, true));
        return part;
    }

    /// <summary>
    /// The prose is a block: the lines counted in it as it was written are counted from the block's first, past the
    /// <paramref name="skipped"/> lines trimmed off its start.
    /// </summary>
    public void ProseEnded(int skipped)
    {
        foreach (var (part, end) in _inProse)
        {
            if (end)
                part.LastLine -= skipped;
            else
                part.FirstLine -= skipped;
        }
        _inProse.Clear();
    }
}
