namespace DocLensMcp.Ingestion;

/// <summary>
/// Where each line of a document's normalized text came from in the file as written, so any span of that
/// text is cited by the file's own line numbers, counted from 1. A line holds text from a range of the
/// file's lines (exactly one, for a format whose text is the file's own lines), from none (a blank line,
/// or a line the format wrote itself, such as the fence around an HTML <c>pre</c>), or from lines that
/// cannot be traced.
/// </summary>
internal sealed class SourceLines
{
    /// <summary>The first line of a line that holds no text of the file.</summary>
    public const int None = 0;

    /// <summary>The first line of a line whose text cannot be traced to the file's lines.</summary>
    public const int Untraced = -1;

    private readonly TextLines _lines;
    private readonly IReadOnlyList<int> _first;
    private readonly IReadOnlyList<int> _last;

    /// <param name="lines">The normalized text's lines.</param>
    /// <param name="first">Per line of the text, the first line of the file its text came from, or <see cref="None"/> or <see cref="Untraced"/>.</param>
    /// <param name="last">Per line of the text, the last line of the file its text came from.</param>
    public SourceLines(TextLines lines, IReadOnlyList<int> first, IReadOnlyList<int> last)
    {
        _lines = lines;
        _first = first;
        _last = last;
    }

    /// <summary>
    /// The lines of a normalized text that are each one line of the file: <paramref name="origins"/> holds, per
    /// line, the index from 0 of the file's line it was read from, as <see cref="TextNormalizer"/> reports it. A
    /// blank line holds none.
    /// </summary>
    public static SourceLines OneToOne(TextLines lines, IReadOnlyList<int> origins)
    {
        var first = new int[lines.Count];
        for (var line = 0; line < lines.Count; line++)
            first[line] = lines.Span(line).IsEmpty ? None : origins[line] + 1;
        return new SourceLines(lines, first, first);
    }

    /// <summary>
    /// The lines of the file the text from <paramref name="start"/> to <paramref name="end"/> occupies, from
    /// the first any of it came from to the last. A span that starts or ends inside a line of the text has
    /// that whole line's range. Null when the span holds no text of the file, or any of it cannot be traced.
    /// </summary>
    public LineRange? Of(int start, int end)
    {
        if (end <= start)
            return null;
        var (first, last) = (int.MaxValue, None);
        for (var line = _lines.LineOf(start); line <= _lines.LineOf(end - 1); line++)
        {
            if (_first[line] == Untraced)
                return null;
            if (_first[line] == None)
                continue;
            first = Math.Min(first, _first[line]);
            last = Math.Max(last, _last[line]);
        }
        return last == None ? null : new LineRange(first, last);
    }
}
