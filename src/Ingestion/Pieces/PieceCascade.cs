namespace DocLensMcp.Ingestion;

/// <summary>
/// One section's text cut into spans no larger than the size limit, each by the first rule that fits. The section is a run
/// of list items, each whole, and the paragraphs of the text around them, a paragraph with the code blocks and tables that
/// lie in it; consecutive ones are joined while they fit, except that an item that holds at least the limit over
/// <see cref="AloneShare"/>, and a document's front matter, is a span of its own, joined to nothing. A paragraph still too
/// large is cut into its sentences and its blocks, joined the same way. A block still too large is cut by what it is
/// (<see cref="Cut(BlockNode)"/>): an item or a table's row into the paragraphs of its text and the items nested in it, by the
/// same rules, a table between its rows, a code block or a front matter between its lines; and a sentence or line still too
/// large at the limit, at the last whitespace before it where there is one. So a block is cut only when it alone is larger
/// than the limit. Every rule joins from the section's start, so an edit changes the span it falls in and at most the spans
/// after it. The whitespace at a cut lies between two spans, in neither. A span that goes on with a table cut before it
/// carries the table's header.
/// How many blocks one span joins is found in a few counts (<see cref="LastJoined"/>), each no longer than its answer needs
/// (<see cref="SpanTokens"/>), so cutting costs a few times the text cut, however large one paragraph is and however many
/// blocks a section has.
/// </summary>
internal sealed class PieceCascade
{
    /// <summary>
    /// What the limit is divided by for the tokens a list item needs to be a piece of its own: an item that holds a
    /// statement of its own, as a numbered decision or step does, is found by what it says rather than by the items
    /// beside it, while the short items of a list of names or options are joined.
    /// </summary>
    public const int AloneShare = 4;

    /// <summary>
    /// What the limit is divided by for the most tokens of a table's header its later pieces carry. A first row larger than
    /// that is a row of text rather than the names of columns, and every piece would repeat it.
    /// </summary>
    public const int HeaderShare = 2;

    private readonly string _text;
    private readonly SpanTokens _tokens;
    private readonly Func<string?, int> _limit;
    private readonly List<PieceSpan> _spans = new();
    private int _maxTokens;

    /// <summary>The table being cut whose header the spans after its first carry, or null outside one.</summary>
    private OpenTable? _table;

    private PieceCascade(string text, SpanTokens tokens, Func<string?, int> limit)
    {
        _text = text;
        _tokens = tokens;
        _limit = limit;
        _maxTokens = limit(null);
    }

    /// <summary>
    /// The spans of the text from <paramref name="start"/> to <paramref name="end"/>, in order; none when it is empty.
    /// <paramref name="blocks"/> are the document's, and <paramref name="limit"/> gives the most tokens a span may hold
    /// beside the table header it carries, or beside none.
    /// </summary>
    public static List<PieceSpan> Cut(string text, int start, int end, IReadOnlyList<BlockNode> blocks, ITokenCounter counter,
        Func<string?, int> limit, CancellationToken cancellationToken)
    {
        var cascade = new PieceCascade(text, new SpanTokens(text, counter, cancellationToken), limit);
        cascade.Blocks(start, end, blocks);
        return cascade._spans;
    }

    /// <summary>A table being cut: where it starts, its header, and the table it is nested in whose header is carried where its own is not.</summary>
    private sealed record OpenTable(int Start, string Header, OpenTable? Outer);

    /// <summary>
    /// A span joined to its neighbours while they fit and cut by <paramref name="Finer"/> when it alone does not fit, or,
    /// when <paramref name="Alone"/>, joined to none.
    /// </summary>
    private readonly record struct Atom(int Start, int End, Action Finer, bool Alone = false);

    /// <summary>
    /// The text from <paramref name="start"/> to <paramref name="end"/>, whose blocks are among <paramref name="blocks"/>, cut
    /// at its items and rows and at the paragraphs between them.
    /// </summary>
    private void Blocks(int start, int end, IReadOnlyList<BlockNode> blocks)
    {
        var atoms = new List<Atom>();
        var at = start;
        // The code blocks and tables since the last item, each part of the paragraph it lies in.
        var inText = new List<BlockNode>();
        // An item is alone when it holds at least this many tokens, that is, more than one fewer.
        var alone = (_maxTokens + AloneShare - 1) / AloneShare;
        foreach (var block in BlockTree.Within(blocks, start, end))
        {
            if (block.Kind is BlockKind.Code or BlockKind.Table)
            {
                inText.Add(block);
                continue;
            }
            Paragraphs(at, block.Start, inText, atoms);
            inText.Clear();
            atoms.Add(new Atom(block.Start, block.End, () => Cut(block),
                block.Kind == BlockKind.FrontMatter || (block.Kind == BlockKind.Item && _tokens.Exceed(block.Start, block.End, alone - 1))));
            at = block.End;
        }
        Paragraphs(at, end, inText, atoms);
        Join(atoms);
    }

    /// <summary>
    /// The paragraphs from <paramref name="start"/> to <paramref name="end"/>, each without the line feeds before it, which
    /// end the item before it, or the whitespace after it, which indents the item after it.
    /// </summary>
    private void Paragraphs(int start, int end, List<BlockNode> blocks, List<Atom> atoms)
    {
        foreach (var (from, to, held) in ParagraphGrouper.Paragraphs(_text, start, end, blocks))
        {
            var (first, last) = (from, to);
            while (first < last && _text[first] == '\n')
                first++;
            while (last > first && char.IsWhiteSpace(_text[last - 1]))
                last--;
            if (first < last)
                atoms.Add(new Atom(first, last, () => Sentences(first, last, held)));
        }
    }

    /// <summary>A paragraph from <paramref name="start"/> to <paramref name="end"/> cut at its sentences and at the blocks that lie in it.</summary>
    private void Sentences(int start, int end, List<BlockNode> blocks)
    {
        var atoms = new List<Atom>();
        var at = start;
        foreach (var block in blocks)
        {
            atoms.AddRange(Prose(at, block.Start));
            atoms.Add(new Atom(block.Start, block.End, () => Cut(block)));
            at = block.End;
        }
        atoms.AddRange(Prose(at, end));
        Join(atoms);
    }

    private IEnumerable<Atom> Prose(int start, int end) => AtTheLimit(SentenceBreaks.Sentences(_text, start, end));

    private IEnumerable<Atom> AtTheLimit(IEnumerable<(int Start, int End)> spans) =>
        spans.Select(s => new Atom(s.Start, s.End, () => Limit(s.Start, s.End)));

    /// <summary>A block too large for one span, cut by what it is.</summary>
    private void Cut(BlockNode block)
    {
        if (block.Kind is BlockKind.Code or BlockKind.FrontMatter)
        {
            Join(AtTheLimit(SentenceBreaks.Lines(_text, block.Start, block.End)).ToList());
            return;
        }
        var (table, maxTokens) = (_table, _maxTokens);
        if (block.Block.Header is { } header && _tokens.Count(header) <= maxTokens / HeaderShare)
            (_table, _maxTokens) = (new OpenTable(block.Start, header, table), Math.Min(maxTokens, _limit(header)));
        Blocks(block.Start, block.End, block.Inner);
        (_table, _maxTokens) = (table, maxTokens);
    }

    /// <summary>The atoms joined while they fit, from the first on; an atom too large alone is cut by its finer rule.</summary>
    private void Join(List<Atom> atoms)
    {
        // Where the run of atoms that may be joined, from the current one on, ends.
        var run = 0;
        for (var i = 0; i < atoms.Count; i++)
        {
            if (_tokens.Exceed(atoms[i].Start, atoms[i].End, _maxTokens))
            {
                atoms[i].Finer();
                continue;
            }
            if (i >= run)
            {
                run = i + 1;
                while (!atoms[i].Alone && run < atoms.Count && !atoms[run].Alone)
                    run++;
            }
            var last = LastJoined(atoms, i, run);
            Add(atoms[i].Start, atoms[last].End);
            i = last;
        }
    }

    /// <summary>
    /// The last of the atoms before <paramref name="run"/> that fits one span with the atom at <paramref name="first"/> and
    /// all between them. A longer span holds no fewer tokens, so it is found by steps that double until a span does not fit
    /// and then by halving what is left, rather than by counting the span again for each atom in it.
    /// </summary>
    private int LastJoined(List<Atom> atoms, int first, int run)
    {
        var (fits, over, step) = (first, run, 1);
        while (fits + 1 < over)
        {
            var at = step > 0 ? Math.Min(fits + step, over - 1) : fits + (over - fits) / 2;
            if (_tokens.Exceed(atoms[first].Start, atoms[at].End, _maxTokens))
                (over, step) = (at, 0);
            else
                (fits, step) = (at, step * 2);
        }
        return fits;
    }

    /// <summary>A span found, with the header of the innermost table it goes on with that has one.</summary>
    private void Add(int start, int end)
    {
        var table = _table;
        while (table != null && start <= table.Start)
            table = table.Outer;
        _spans.Add(new PieceSpan(start, end, table?.Header));
    }

    /// <summary>
    /// Text with no break left to cut at, cut at the limit: each span as long as fits, ended at the last
    /// whitespace in it when there is any after its first character, and else at the limit itself.
    /// </summary>
    private void Limit(int start, int end)
    {
        var at = start;
        while (at < end)
        {
            var cut = _tokens.Longest(at, end, _maxTokens);
            if (cut >= end)
            {
                Add(at, end);
                return;
            }
            var space = cut;
            while (space > at && !char.IsWhiteSpace(_text[space]))
                space--;
            var stop = space;
            while (stop > at && char.IsWhiteSpace(_text[stop - 1]))
                stop--;
            if (stop == at)
                (stop, space) = (cut, cut);
            Add(at, stop);
            at = space;
            while (at < end && char.IsWhiteSpace(_text[at]))
                at++;
        }
    }
}
