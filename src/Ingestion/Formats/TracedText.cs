using System.Text;

namespace DocLensMcp.Ingestion;

/// <summary>
/// The text an HTML block is built of, with the lines of the file each of its lines holds text from: the
/// text of the page's nodes, traced by <see cref="HtmlSourceCursor"/>, and the marks the walk writes itself
/// (a bullet, a line break, the space between cells), which hold none. A line holding any node text that
/// could not be traced is untraced as a whole. Its lines end where <see cref="TextNormalizer"/> ends them,
/// at CR LF, CR or LF, since a character reference can write a CR into the text.
/// </summary>
internal sealed class TracedText
{
    private readonly StringBuilder _text = new();
    private readonly List<(int First, int Last)> _lines = new() { (SourceLines.None, SourceLines.None) };

    public int Length => _text.Length;

    /// <summary>The index of the line being written, counted from 0.</summary>
    public int Line => _lines.Count - 1;

    /// <summary>The index of the last line that holds anything but whitespace, or -1 when none does.</summary>
    public int LastTextLine { get; private set; } = -1;

    /// <summary>Text the walk writes itself.</summary>
    public void Write(string text)
    {
        foreach (var c in text)
            Add(c);
    }

    /// <summary>A node's text, with the file's line of each of its characters, or null when it could not be traced.</summary>
    public void Append(string text, IReadOnlyList<int>? lines)
    {
        for (var i = 0; i < text.Length; i++)
        {
            Add(text[i]);
            if (text[i] is '\n' or '\r' || _lines[^1].First == SourceLines.Untraced)
                continue;
            if (lines == null)
            {
                if (!char.IsWhiteSpace(text[i]))
                    _lines[^1] = (SourceLines.Untraced, SourceLines.Untraced);
            }
            else if (lines[i] != SourceLines.None)
            {
                var (first, last) = _lines[^1];
                _lines[^1] = first == SourceLines.None ? (lines[i], lines[i]) : (Math.Min(first, lines[i]), Math.Max(last, lines[i]));
            }
        }
    }

    public void Clear()
    {
        _text.Clear();
        _lines.Clear();
        _lines.Add((SourceLines.None, SourceLines.None));
        LastTextLine = -1;
    }

    /// <summary>
    /// The text trimmed of whitespace at both ends (of line feeds alone when <paramref name="lineFeedsOnly"/>),
    /// the lines of the file each of its lines holds text from, and how many lines the trim took off its start.
    /// </summary>
    public (string Text, List<(int First, int Last)> Lines, int Skipped) Trimmed(bool lineFeedsOnly)
    {
        var text = _text.ToString();
        var (start, end) = (0, text.Length);
        while (start < end && Trims(text[start], lineFeedsOnly))
            start++;
        while (end > start && Trims(text[end - 1], lineFeedsOnly))
            end--;
        var first = Breaks(text, 0, start);
        return (text[start..end], _lines.GetRange(first, Breaks(text, start, end) + 1), first);
    }

    private void Add(char c)
    {
        if (Ends(c, _text.Length > 0 ? _text[^1] : '\0'))
            _lines.Add((SourceLines.None, SourceLines.None));
        _text.Append(c);
        if (!char.IsWhiteSpace(c))
            LastTextLine = Line;
    }

    /// <summary>Whether <paramref name="c"/>, after <paramref name="before"/>, ends a line: a CR, or an LF not after a CR.</summary>
    private static bool Ends(char c, char before) => c == '\r' || (c == '\n' && before != '\r');

    /// <summary>How many lines end from <paramref name="start"/> to <paramref name="end"/> of <paramref name="text"/>.</summary>
    private static int Breaks(string text, int start, int end)
    {
        var breaks = 0;
        for (var i = start; i < end; i++)
        {
            if (Ends(text[i], i > 0 ? text[i - 1] : '\0'))
                breaks++;
        }
        return breaks;
    }

    private static bool Trims(char c, bool lineFeedsOnly) => lineFeedsOnly ? c == '\n' : char.IsWhiteSpace(c);
}
