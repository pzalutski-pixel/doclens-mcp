namespace DocLensMcp.Ingestion;

/// <summary>
/// Where each line of a normalized text starts, read once: a line's bounds,
/// its text, and the line an offset falls on. Sections and blocks are
/// addressed by whole lines, so every offset a format hands over is one of
/// these bounds.
/// </summary>
internal sealed class TextLines
{
    private readonly string _text;
    private readonly List<int> _starts = new() { 0 };

    public TextLines(string text)
    {
        _text = text;
        for (var at = text.IndexOf('\n', StringComparison.Ordinal); at >= 0; at = text.IndexOf('\n', at + 1))
            _starts.Add(at + 1);
    }

    /// <summary>The text the lines are of.</summary>
    public string Text => _text;

    /// <summary>How many lines the text holds; an empty text is one empty line.</summary>
    public int Count => _starts.Count;

    /// <summary>Where line <paramref name="line"/> starts, counting from 0; past the last line, the end of the text.</summary>
    public int Start(int line) => line < _starts.Count ? _starts[line] : _text.Length;

    /// <summary>Where line <paramref name="line"/> ends, before its line feed; past the last line, the end of the text.</summary>
    public int End(int line) => line + 1 < _starts.Count ? _starts[line + 1] - 1 : _text.Length;

    /// <summary>The text of line <paramref name="line"/>.</summary>
    public string this[int line] => _text[Start(line)..End(line)];

    /// <summary>The characters of line <paramref name="line"/>, read in place.</summary>
    public ReadOnlySpan<char> Span(int line) => _text.AsSpan(Start(line), End(line) - Start(line));

    /// <summary>The line an offset falls on; a line feed belongs to the line it ends.</summary>
    public int LineOf(int offset)
    {
        var found = _starts.BinarySearch(offset);
        return found >= 0 ? found : ~found - 1;
    }
}
