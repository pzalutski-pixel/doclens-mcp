namespace DocLensMcp.Ingestion;

/// <summary>
/// The paragraphs of a span of normalized text, the first cut of every section whatever its format: the
/// runs between blank lines, a blank line inside a code block left inside its block. The normalized text
/// holds no run of blank lines and no line of whitespace alone, so a blank line is exactly two line feeds.
/// <see cref="PieceCascade"/> joins consecutive paragraphs while they fit.
/// </summary>
internal static class ParagraphGrouper
{
    /// <summary>The paragraphs from <paramref name="start"/> to <paramref name="end"/>, in order, at their offsets in the whole text.</summary>
    public static List<(int Start, int End)> Paragraphs(string text, int start, int end, CodeRegions code)
    {
        var paragraphs = new List<(int Start, int End)>();
        var from = start;
        var at = start;
        while (at < end)
        {
            var blank = text.IndexOf("\n\n", at, end - at, StringComparison.Ordinal);
            if (blank < 0)
                break;
            if (code.Inside(blank))
            {
                at = blank + 1;
                continue;
            }
            if (blank > from)
                paragraphs.Add((from, blank));
            from = at = blank + 2;
        }
        if (end > from)
            paragraphs.Add((from, end));
        return paragraphs;
    }
}
