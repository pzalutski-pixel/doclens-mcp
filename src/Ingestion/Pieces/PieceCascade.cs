namespace DocLensMcp.Ingestion;

/// <summary>
/// One section's text cut into spans no larger than the size limit, each by the first rule that fits. The section's
/// blocks are its list items, each whole, and the paragraphs of the text around them; consecutive blocks are joined
/// while they fit, except that an item that holds at least the limit over <see cref="AloneShare"/> is a span of its own,
/// joined to nothing. A paragraph still too large is cut into its sentences and code blocks (<see cref="SentenceBreaks"/>), joined
/// the same way; an item still too large into its own blocks, the paragraphs of its text and the items nested in it, by
/// the same rules; a code block still too large into its lines, joined the same way; and a sentence or line still too
/// large at the limit, at the last whitespace before it where there is one. So an item is cut only when it alone is
/// larger than the limit. Every rule joins from the section's start, so an edit changes the span it falls in and at most
/// the spans after it. The whitespace at a cut lies between two spans, in neither.
/// No question about a span reads it further than its answer needs (<see cref="Over"/>), so cutting costs a few times
/// the text cut, however large one paragraph is, and the call's token is checked before every count.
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
    /// How many characters a token is first taken to cover when a span is asked whether it holds more than a count: a
    /// start of the span this many characters a token long is counted first. Prose runs to four or five characters a
    /// token, so a span that holds more usually shows it in that first start.
    /// </summary>
    private const int CharsPerToken = 8;

    private readonly string _text;
    private readonly CodeRegions _code;
    private readonly ListRegions _lists;
    private readonly ITokenCounter _counter;
    private readonly int _maxTokens;
    private readonly CancellationToken _cancellationToken;
    private readonly List<(int Start, int End)> _spans = new();

    private PieceCascade(string text, CodeRegions code, ListRegions lists, ITokenCounter counter, int maxTokens,
        CancellationToken cancellationToken)
    {
        _text = text;
        _code = code;
        _lists = lists;
        _counter = counter;
        _maxTokens = maxTokens;
        _cancellationToken = cancellationToken;
    }

    /// <summary>The spans of the text from <paramref name="start"/> to <paramref name="end"/>, in order; none when it is empty.</summary>
    public static List<(int Start, int End)> Cut(string text, int start, int end, CodeRegions code, ListRegions lists, ITokenCounter counter,
        int maxTokens, CancellationToken cancellationToken)
    {
        var cascade = new PieceCascade(text, code, lists, counter, maxTokens, cancellationToken);
        cascade.Blocks(start, end, depth: 0);
        return cascade._spans;
    }

    /// <summary>
    /// A block: a span joined to its neighbours while they fit and cut by <paramref name="Finer"/> when it alone does
    /// not fit, or, when <paramref name="Alone"/>, joined to none.
    /// </summary>
    private readonly record struct Atom(int Start, int End, Action<int, int> Finer, bool Alone);

    /// <summary>
    /// The blocks from <paramref name="start"/> to <paramref name="end"/>, joined: the outermost items there nested at least
    /// <paramref name="depth"/> deep, each to its end or the span's, and the paragraphs of the text between them.
    /// </summary>
    private void Blocks(int start, int end, int depth)
    {
        var atoms = new List<Atom>();
        var at = start;
        // An item is alone when it holds at least this many tokens, that is, more than one fewer.
        var alone = (_maxTokens + AloneShare - 1) / AloneShare;
        foreach (var index in _lists.Outermost(start, end, depth))
        {
            var item = _lists[index];
            Paragraphs(at, item.CharStart, atoms);
            var stop = Math.Min(item.CharEnd, end);
            var inner = item.Depth + 1;
            atoms.Add(new Atom(item.CharStart, stop, (s, e) => Blocks(s, e, inner), Over(item.CharStart, stop, alone - 1) >= 0));
            at = stop;
        }
        Paragraphs(at, end, atoms);
        Join(atoms);
    }

    /// <summary>
    /// The paragraphs from <paramref name="start"/> to <paramref name="end"/>, each without the line feeds before it, which
    /// end the item before it, or the whitespace after it, which indents the item after it.
    /// </summary>
    private void Paragraphs(int start, int end, List<Atom> atoms)
    {
        foreach (var (from, to) in ParagraphGrouper.Paragraphs(_text, start, end, _code))
        {
            var (first, last) = (from, to);
            while (first < last && _text[first] == '\n')
                first++;
            while (last > first && char.IsWhiteSpace(_text[last - 1]))
                last--;
            if (first < last)
                atoms.Add(new Atom(first, last, Sentences, Alone: false));
        }
    }

    private void Sentences(int start, int end) => Join(SentenceBreaks.Sentences(_text, start, end, _code), CodeOrLimit);

    private void CodeOrLimit(int start, int end)
    {
        if (_code.Holds(start, end))
            Join(SentenceBreaks.Lines(_text, start, end), Limit);
        else
            Limit(start, end);
    }

    private void Join(List<(int Start, int End)> atoms, Action<int, int> finer) =>
        Join(atoms.ConvertAll(a => new Atom(a.Start, a.End, finer, Alone: false)));

    /// <summary>The atoms joined while they fit, from the first on; an atom too large alone is cut by its finer rule.</summary>
    private void Join(List<Atom> atoms)
    {
        var (from, to) = (-1, -1);
        var takesMore = false;
        foreach (var atom in atoms)
        {
            if (from >= 0 && takesMore && !atom.Alone && Fits(from, atom.End))
            {
                to = atom.End;
                continue;
            }
            if (from >= 0)
                _spans.Add((from, to));
            (from, to) = (-1, -1);
            if (Fits(atom.Start, atom.End))
                (from, to, takesMore) = (atom.Start, atom.End, !atom.Alone);
            else
                atom.Finer(atom.Start, atom.End);
        }
        if (from >= 0)
            _spans.Add((from, to));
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
            var cut = Longest(at, end);
            if (cut >= end)
            {
                _spans.Add((at, end));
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
            _spans.Add((at, stop));
            at = space;
            while (at < end && char.IsWhiteSpace(_text[at]))
                at++;
        }
    }

    /// <summary>
    /// Where the longest span from <paramref name="at"/> that fits ends: <paramref name="end"/> when the whole of it
    /// fits, else before <paramref name="end"/>; one character at the least, so every cut moves on, and never between
    /// the halves of a surrogate pair. It is a binary search over the rest of the text in which every place at or past
    /// one already known to hold too much (<see cref="Over"/>) holds too much without being counted, so only places
    /// within a few times the span found are counted.
    /// </summary>
    private int Longest(int at, int end)
    {
        var over = Over(at, end, _maxTokens);
        var (lo, hi) = (at + 1, end - 1);
        if (over < 0 || lo >= end)
            return end;
        if (FitsBefore(at, lo, over))
        {
            while (lo < hi)
            {
                var mid = lo + (hi - lo + 1) / 2;
                if (FitsBefore(at, mid, over))
                    lo = mid;
                else
                    hi = mid - 1;
            }
        }
        return char.IsLowSurrogate(_text[lo]) && lo - 1 > at ? lo - 1 : lo;
    }

    /// <summary>Whether the span from <paramref name="at"/> to <paramref name="stop"/> fits, where every span from <paramref name="at"/> to <paramref name="over"/> or further does not.</summary>
    private bool FitsBefore(int at, int stop, int over) => stop < over && Count(at, stop) <= _maxTokens;

    private bool Fits(int start, int end) => Over(start, end, _maxTokens) < 0;

    /// <summary>
    /// Where a start of the span from <paramref name="start"/> to <paramref name="end"/> that holds more than
    /// <paramref name="tokens"/> ends, or -1 when the whole span holds no more. A start that ends just before a
    /// whitespace holds no more tokens than the whole span does, since a tokenizer reads each word on its own, so the span
    /// is read no further than the first such start that holds more: starts of <see cref="CharsPerToken"/> characters a
    /// token, each four times as long as the one before, ending before the last whitespace in their reach where there is
    /// one, and then the whole span. What is counted is a few times the start that answers.
    /// </summary>
    private int Over(int start, int end, int tokens)
    {
        for (var reach = (long)(tokens + 1) * CharsPerToken; start + reach < end; reach *= 4)
        {
            var stop = BeforeSpace(start, (int)(start + reach));
            if (Count(start, stop) > tokens)
                return stop;
        }
        return Count(start, end) > tokens ? end : -1;
    }

    /// <summary>
    /// The last place after <paramref name="start"/> and at most <paramref name="limit"/> where a run of whitespace
    /// begins, or <paramref name="limit"/> itself when there is none, never between the halves of a surrogate pair.
    /// </summary>
    private int BeforeSpace(int start, int limit)
    {
        for (var at = limit; at > start; at--)
        {
            if (!char.IsWhiteSpace(_text[at]))
                continue;
            while (at - 1 > start && char.IsWhiteSpace(_text[at - 1]))
                at--;
            return at;
        }
        return char.IsLowSurrogate(_text[limit]) && limit - 1 > start ? limit - 1 : limit;
    }

    /// <summary>The tokens of the span from <paramref name="start"/> to <paramref name="end"/>, once the call's token has been checked.</summary>
    private int Count(int start, int end)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        return _counter.Count(_text.AsSpan(start, end - start));
    }
}
