namespace DocLensMcp.Providers;

/// <summary>
/// Cuts a text to what a model reads: the longest start of it that is at most a number of tokens, counted by the
/// model's own tokenizer. The model reference implementations keep the start of a long input and drop the rest,
/// and so does this, so a long passage is embedded as the model would embed it, not refused.
/// </summary>
internal static class TokenWindow
{
    /// <summary>
    /// The most characters a token is taken to cover when bounding the search: a text this many times the limit
    /// is cut there before it is counted, so a huge input is never tokenized whole and no real token is that long.
    /// </summary>
    public const int MaxCharsPerToken = 64;

    /// <summary>
    /// <paramref name="text"/> when it is at most <paramref name="limit"/> tokens, else its longest start that is,
    /// ending at a whitespace when one falls in the last <see cref="BackOff"/> characters, so a word is not cut in
    /// two; never inside a surrogate pair. The count is monotone enough in the length of a start for a binary
    /// search, and every answer is checked against the limit before it is given.
    /// </summary>
    public static string Fit(string text, int limit, Func<string, int> count)
    {
        if (text.Length <= (long)limit * MaxCharsPerToken && count(text) <= limit)
            return text;
        var bound = (int)Math.Min(text.Length, (long)limit * MaxCharsPerToken);
        var (fits, over) = (0, bound + 1);
        if (count(Start(text, bound)) <= limit)
            fits = bound;
        else
            over = bound;
        while (over - fits > 1)
        {
            var middle = fits + ((over - fits) / 2);
            if (count(Start(text, middle)) <= limit)
                fits = middle;
            else
                over = middle;
        }
        var fitted = Start(text, fits);
        var space = fitted.LastIndexOfAny(_whitespace);
        if (space > 0 && fitted.Length - space <= BackOff)
        {
            var atWord = fitted[..space];
            if (count(atWord) <= limit)
                return atWord;
        }
        return fitted;
    }

    /// <summary>How far back from the cut a whitespace is looked for.</summary>
    public const int BackOff = 32;

    /// <summary>
    /// A question as a reranker reads it with each passage, in a window of <paramref name="limit"/> tokens: cut to at most
    /// half the window, so every passage has room, and the room it leaves, which each passage is then cut to.
    /// </summary>
    public static (string Question, int Room) Question(string question, int limit, Func<string, int> count)
    {
        var asked = Fit(question, limit / 2, count);
        return (asked, limit - count(asked));
    }

    private static readonly char[] _whitespace = { ' ', '\n', '\t', '\r' };

    /// <summary>The first <paramref name="length"/> characters, one fewer when the last would be half of a surrogate pair.</summary>
    private static string Start(string text, int length)
    {
        if (length >= text.Length)
            return text;
        return length > 0 && char.IsHighSurrogate(text[length - 1]) ? text[..(length - 1)] : text[..length];
    }
}
