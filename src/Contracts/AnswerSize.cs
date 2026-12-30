using System.Globalization;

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

    /// <summary>
    /// How many characters a field left out when it is null takes of an answer: its name, its punctuation, the comma
    /// after it and <paramref name="value"/>, or none.
    /// </summary>
    public static int Field(string name, string? value) => value == null ? 0 : name.Length + 4 + Characters(value);

    /// <summary>
    /// How many characters a field that holds a number, or null when there is none, takes of an answer, the comma after it
    /// included.
    /// </summary>
    public static int Number(string name, int? value) => name.Length + 4 + (value?.ToString(CultureInfo.InvariantCulture).Length ?? 4);

    /// <summary>How many characters a field that holds a range of lines, or null, takes of an answer, the comma after it included.</summary>
    public static int Lines(string name, LineRange? range) =>
        name.Length + 4 + (range == null ? 4 : Number("first", range.First) + Number("last", range.Last) + 1);

    /// <summary>
    /// How many characters a field that holds a list, or values by name, takes of an answer, the comma after it included,
    /// when each of its <paramref name="items"/> takes that many with the comma after it.
    /// </summary>
    public static int List(string name, IEnumerable<int> items) => name.Length + 6 + items.Sum();

    /// <summary>
    /// How many characters an object of a list takes of an answer, the comma after it included, when each of its
    /// <paramref name="fields"/> takes that many with the comma after it.
    /// </summary>
    public static int Item(params int[] fields) => 2 + fields.Sum();

    /// <summary>How many characters <paramref name="facts"/> take of an answer.</summary>
    public static int Facts(DocumentFacts facts) =>
        Field("status", facts.Status) + Field("date", facts.Date) + Field("modified", facts.Modified);
}
