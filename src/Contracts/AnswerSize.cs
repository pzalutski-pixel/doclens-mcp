namespace DocLensMcp.Contracts;

/// <summary>
/// An answer's size, stated in its envelope: about how many tokens of an agent's context the answer takes, counted
/// by the rule pieces are sized by when no tokenizer counts them, one token for every four characters of the answer
/// as written, rounded up. <see cref="Counted"/> states the rule in the answer itself.
/// </summary>
internal sealed record AnswerSize(int Tokens)
{
    /// <summary>How many characters of an answer are counted as one token.</summary>
    public const int CharactersPerToken = 4;

    /// <summary>How <see cref="Tokens"/> was counted, as the answer states it.</summary>
    public string Counted { get; } = "approximately: one token per 4 characters of this answer";

    /// <summary>How many tokens <paramref name="characters"/> characters of an answer are counted as.</summary>
    public static int TokensOf(int characters) => (characters + CharactersPerToken - 1) / CharactersPerToken;

    /// <summary>
    /// How many characters <paramref name="text"/> takes as a string of an answer as the wire writes it: its two
    /// quotes, and an escape for each character the wire escapes, two characters for a quote, a backslash, a line
    /// feed, a carriage return, a tab, a backspace or a form feed, and six for any other control character and for
    /// each half of a character beyond the Basic Multilingual Plane. A null takes four, as <c>null</c>.
    /// </summary>
    public static int Characters(string? text)
    {
        if (text == null)
            return 4;
        var length = text.Length + 2;
        foreach (var c in text)
        {
            if (c is '"' or '\\' or '\n' or '\r' or '\t' or '\b' or '\f')
                length += 1;
            else if (c < ' ' || char.IsSurrogate(c))
                length += 5;
        }
        return length;
    }
}
