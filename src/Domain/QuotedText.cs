namespace DocLensMcp.Domain;

/// <summary>
/// Bounds the text doclens did not write that an answer quotes, so no input can make an answer as
/// long as itself. A label (a name, status, title, id, heading or caller value) is cut to
/// <see cref="Max"/> characters plus "…", and prose to <see cref="Prose"/>; a cut never splits a surrogate pair.
/// </summary>
internal static class QuotedText
{
    public const int Max = 200;

    /// <summary>The most of a piece of prose an answer carries: a passage, a reason, a message.</summary>
    public const int Prose = 2000;

    public static string Of(string text) => Of(text, Max);

    public static string Of(string text, int max)
    {
        if (text.Length <= max)
            return text;
        var cut = char.IsHighSurrogate(text[max - 1]) ? max - 1 : max;
        return text[..cut] + "…";
    }
}
