namespace DocLensMcp.Ingestion;

/// <summary>
/// The tokens the spans of one text hold: what a cut asks of a token counter. No question about a span reads it further
/// than its answer needs, and the call's token is checked before every count.
/// </summary>
internal sealed class SpanTokens
{
    /// <summary>
    /// How many characters a token is first taken to cover when a span is asked whether it holds more than a count: a
    /// start of the span this many characters a token long is counted first. Prose runs to four or five characters a
    /// token, so a span that holds more usually shows it in that first start.
    /// </summary>
    private const int CharsPerToken = 8;

    private readonly string _text;
    private readonly ITokenCounter _counter;
    private readonly CancellationToken _cancellationToken;

    public SpanTokens(string text, ITokenCounter counter, CancellationToken cancellationToken)
    {
        _text = text;
        _counter = counter;
        _cancellationToken = cancellationToken;
    }

    /// <summary>Whether the span from <paramref name="start"/> to <paramref name="end"/> holds more than <paramref name="tokens"/>.</summary>
    public bool Exceed(int start, int end, int tokens) => Over(start, end, tokens) >= 0;

    /// <summary>
    /// Where the longest span from <paramref name="at"/> that holds at most <paramref name="tokens"/> ends:
    /// <paramref name="end"/> when the whole of it does, else before <paramref name="end"/>; one character at the least, so
    /// every cut moves on, and never between the halves of a surrogate pair. It is a binary search over the rest of the text
    /// in which every place at or past one already known to hold too much (<see cref="Over"/>) holds too much without being
    /// counted, so only places within a few times the span found are counted.
    /// </summary>
    public int Longest(int at, int end, int tokens)
    {
        var over = Over(at, end, tokens);
        var (lo, hi) = (at + 1, end - 1);
        if (over < 0 || lo >= end)
            return end;
        if (Fits(lo))
        {
            while (lo < hi)
            {
                var mid = lo + (hi - lo + 1) / 2;
                if (Fits(mid))
                    lo = mid;
                else
                    hi = mid - 1;
            }
        }
        return char.IsLowSurrogate(_text[lo]) && lo - 1 > at ? lo - 1 : lo;

        bool Fits(int stop) => stop < over && Count(at, stop) <= tokens;
    }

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

    /// <summary>The tokens of the span from <paramref name="start"/> to <paramref name="end"/>.</summary>
    private int Count(int start, int end) => Count(_text.AsSpan(start, end - start));

    /// <summary>The tokens of <paramref name="text"/>, once the call's token has been checked.</summary>
    public int Count(ReadOnlySpan<char> text)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        return _counter.Count(text);
    }
}
