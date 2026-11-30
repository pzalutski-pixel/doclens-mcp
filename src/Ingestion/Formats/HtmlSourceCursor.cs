using AngleSharp.Dom;
using AngleSharp.Html.Dom;

namespace DocLensMcp.Ingestion;

/// <summary>
/// Where the text of a parsed HTML page lies in the file. AngleSharp keeps where each element's tag starts
/// (its source reference) and reports where each run of text its tokenizer reads lies, but a text node keeps
/// neither, so the walk matches each node's text, character by character, against the runs the tokenizer
/// read, in source order, from the start of the element it met last. Whitespace and NUL are left out of the
/// match, since the parser drops and moves them. A character the parser moved out of source order (text a
/// table cannot hold, put in front of it) finds no match, and its node is untraced: its lines are never
/// guessed. A run whose character references make it shorter than its source is traced by its line feeds,
/// when the references add none. Lines are the file's, counted from 1.
/// </summary>
internal sealed class HtmlSourceCursor
{
    private readonly IReadOnlyList<(int Start, int End, string Data)> _runs;
    private readonly TextLines _parsed;
    private readonly IReadOnlyList<int> _origins;
    private readonly List<int> _skipped = new();
    private int _run;
    private int _offset;
    // For a run whose data is shorter than its source: the run, how far into its data its line feeds are
    // counted, the line of the parsed text that reaches, and whether its line feeds are its source's.
    private int _countedRun = -1;
    private int _countedTo;
    private int _countedLine;
    private bool _countable;

    /// <param name="runs">The runs of text the tokenizer read, in order, at their offsets in the parsed text.</param>
    /// <param name="parsed">The lines of the text the parser was given.</param>
    /// <param name="origins">For each line of the parsed text, the index from 0 of the file's line it was read from.</param>
    public HtmlSourceCursor(IReadOnlyList<(int Start, int End, string Data)> runs, TextLines parsed, IReadOnlyList<int> origins)
    {
        _runs = runs;
        _parsed = parsed;
        _origins = origins;
    }

    /// <summary>
    /// An element whose tag starts at <paramref name="index"/> of the parsed text (-1 for one the parser made
    /// with no tag of its own): the text after it in the tree lies after it in the file. The cursor only moves on.
    /// </summary>
    public void Anchor(int index)
    {
        while (index >= 0 && _run < _runs.Count && _runs[_run].End <= index)
            (_run, _offset) = (_run + 1, 0);
    }

    /// <summary>
    /// The file's line of each character of a text node's <paramref name="data"/>, into <paramref name="lines"/>,
    /// <see cref="SourceLines.None"/> for whitespace and NUL. False, the cursor left where it was, when the text
    /// cannot be traced.
    /// </summary>
    public bool Trace(string data, List<int> lines)
    {
        lines.Clear();
        var (run, offset) = (_run, _offset);
        foreach (var c in data)
        {
            var line = Counted(c) ? Next(c) : SourceLines.None;
            if (line == SourceLines.Untraced)
            {
                (_run, _offset) = (run, offset);
                return false;
            }
            lines.Add(line);
        }
        return true;
    }

    /// <summary>An element whose content is not read (a script, a style, a template): its text is passed over.</summary>
    public void Skip(IElement element) =>
        Trace(element is IHtmlTemplateElement template ? template.Content.TextContent : element.TextContent, _skipped);

    private static bool Counted(char c) => c != '\0' && !char.IsWhiteSpace(c);

    /// <summary>The line of the next character the tokenizer read that counts, when it is <paramref name="c"/>; else untraced.</summary>
    private int Next(char c)
    {
        while (_run < _runs.Count)
        {
            var data = _runs[_run].Data;
            while (_offset < data.Length && !Counted(data[_offset]))
                _offset++;
            if (_offset < data.Length)
                break;
            (_run, _offset) = (_run + 1, 0);
        }
        if (_run >= _runs.Count || _runs[_run].Data[_offset] != c)
            return SourceLines.Untraced;
        var line = LineOf(_run, _offset);
        _offset++;
        return line;
    }

    private int LineOf(int run, int offset)
    {
        var (start, end, data) = _runs[run];
        if (data.Length == end - start)
            return _origins[_parsed.LineOf(start + offset)] + 1;
        if (run != _countedRun)
        {
            (_countedRun, _countedTo, _countedLine) = (run, 0, _parsed.LineOf(start));
            _countable = data.Count(ch => ch == '\n') == _parsed.Text.AsSpan(start, end - start).Count('\n');
        }
        for (; _countedTo < offset; _countedTo++)
        {
            if (data[_countedTo] == '\n')
                _countedLine++;
        }
        return _countable ? _origins[_countedLine] + 1 : SourceLines.Untraced;
    }
}
