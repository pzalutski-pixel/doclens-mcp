namespace DocLensMcp.Ingestion;

/// <summary>
/// The sections, code blocks and list items of a Markdown document, built as its headings, fences and items are met in
/// document order. A section is the text from the line after its heading to the line before the next,
/// blank lines at either end left out, at its offsets in the whole text, with where its heading starts;
/// the text before the first heading is a section with an empty path and no heading when it holds anything. A heading too long to be an address
/// is text of the section it sits in, with a warning, and a document is read to
/// <see cref="Section.MaxSections"/> sections and no further.
/// </summary>
internal sealed class MarkdownOutline
{
    private readonly TextLines _lines;
    private readonly List<string> _warnings;
    private readonly List<(int Level, string Title)> _open = new();
    private int _bodyLine;
    private int _headingStart = -1;
    private string _path = "";
    private int _refusals;
    private int _flushedTo;

    public MarkdownOutline(TextLines lines, int bodyLine, List<string> warnings)
    {
        _lines = lines;
        _bodyLine = bodyLine;
        _warnings = warnings;
    }

    public List<Section> Sections { get; } = new();

    public List<CodeBlock> Blocks { get; } = new();

    /// <summary>The list items, in document order, an item before the items nested in it.</summary>
    public List<ListItem> Items { get; } = new();

    /// <summary>
    /// The text of the document's first non-empty level-1 heading that addresses a section and sits in
    /// no list item or block quote: a heading there is part of what the item or quote says, not the
    /// document's name.
    /// </summary>
    public string? Title { get; private set; }

    /// <summary>Whether any heading opened a section.</summary>
    public bool HasHeadings { get; private set; }

    /// <summary>Whether the document was read to <see cref="Section.MaxSections"/> sections and no further.</summary>
    public bool Capped { get; private set; }

    /// <summary>
    /// A heading on lines <paramref name="first"/> to <paramref name="last"/>,
    /// at the top level of the document or in a container: the section above
    /// it ends, and its own begins on the line after. False when the document
    /// is read no further.
    /// </summary>
    public bool Heading(int level, string heading, int first, int last, bool topLevel)
    {
        if (Section.Refuses(heading, $"the heading on line {first + 1}", _warnings, ref _refusals))
            return true;
        Flush(first);
        if (Sections.Count >= Section.MaxSections)
        {
            _warnings.Add(Section.Capped($"on line {_flushedTo}"));
            Capped = true;
            return false;
        }
        HasHeadings = true;
        if (level == 1 && topLevel && Title == null && heading.Length > 0)
            Title = heading;
        while (_open.Count > 0 && _open[^1].Level >= level)
            _open.RemoveAt(_open.Count - 1);
        _open.Add((level, heading));
        _path = Section.PathOf(_open.Select(s => s.Title).ToList(), _warnings);
        _headingStart = _lines.Start(first);
        _bodyLine = last + 1;
        return true;
    }

    /// <summary>A fenced code block, in the section open where it sits.</summary>
    public void Fence(string language, string content, int start, int end, bool closed) =>
        Blocks.Add(new CodeBlock(language, content, _path, start, end, closed));

    /// <summary>The section open, ending before line <paramref name="end"/>.</summary>
    public void Flush(int end)
    {
        var text = _lines.Text;
        var from = _lines.Start(_bodyLine);
        var to = Math.Max(from, end < _lines.Count ? _lines.Start(end) - 1 : text.Length);
        while (from < to && text[from] == '\n')
            from++;
        while (to > from && text[to - 1] == '\n')
            to--;
        if (from == to && _path.Length == 0)
            return; // an empty preamble is not a section
        Sections.Add(new Section(_path, text[from..to], from, to) { HeadingStart = _headingStart });
        _flushedTo = end;
    }

    /// <summary>The warning that counts the headings read as text past those named, if any were.</summary>
    public void Finish()
    {
        if (Section.MoreRefused(_refusals) is { } more)
            _warnings.Add(more);
    }
}
