using System.Globalization;
using AngleSharp.Dom;
using static DocLensMcp.Ingestion.HtmlElements;

namespace DocLensMcp.Ingestion;

/// <summary>
/// The blocks of a parsed HTML document, read by one walk of its tree in document order that never
/// recurses however deep the tree. Text is parted where a browser parts it, at the start and the end of every block
/// (<see cref="HtmlElements.IsBlock"/>) and at a <c>br</c>, and never by an inline element.
/// <c>h1</c>–<c>h6</c> are headings; a <c>pre</c> is one code block, and its language the first one a <c>code</c> in it names
/// by class (<c>language-x</c> or <c>lang-x</c>), or else the pre's own. Neither has any structure inside: its content is its
/// text, parted where blocks and cells part it, by spaces in a heading and in a pre by lines.
/// Scripts, styles, noscripts and template content are not read; every other text is, as the page
/// shows it (a textarea's, a title's); a list item is a bullet or its number on a line of its own, a
/// definition list's term, with its definitions on lines under it, is an item without a bullet, and a table's row is a run
/// of its own, its cells parted by bars, as a pipe table's are, one for each column (<see cref="HtmlColumns"/>). Each item,
/// pre, table and row is an <see cref="HtmlPart"/>. Every text read is traced to the file's lines by an
/// <see cref="HtmlSourceCursor"/>, told of each element as it is met.
/// </summary>
internal sealed class HtmlBlocks
{
    private readonly TracedText _prose = new();
    private readonly TracedText _held = new();
    private readonly TracedText _code = new();
    private readonly HtmlSourceCursor _cursor;
    private readonly List<int> _traced = new();
    // The lists being read, innermost last: whether each numbers its items and how many it has
    // produced. An ordered list read as bullets would lose which step a sentence belongs to.
    private readonly List<(bool Numbered, int Count)> _lists = new();
    // The definition lists being read, innermost last: what the item being read in each has come to.
    private readonly List<Definition> _definitions = new();
    private readonly Stack<HtmlColumns> _tables = new();
    private readonly HtmlOpenParts _parts = new();
    private IElement? _heading;
    private IElement? _pre;
    private string? _language;
    private Break _break;

    private HtmlBlocks(HtmlSourceCursor cursor)
    {
        _cursor = cursor;
    }

    /// <summary>How far an item of a definition list is read: it may have several terms, and then several definitions.</summary>
    private enum Definition { None, Term, Defined }

    /// <summary>
    /// What stands between the prose read and the text that comes next. It is kept until text comes, so that a block that
    /// ends with its cell leaves the row on its line.
    /// </summary>
    private enum Break { None, Line, Paragraph }

    private List<HtmlBlock> Blocks { get; } = new();

    /// <summary>The document's blocks and parts, checking the call's token every <see cref="Section.ReadsPerCheck"/> nodes.</summary>
    public static HtmlContent Of(IDocument document, HtmlSourceCursor cursor, CancellationToken cancellationToken)
    {
        var blocks = new HtmlBlocks(cursor);
        var open = new Stack<(INode Node, int Next)>();
        open.Push((document, 0));
        var read = 0;
        while (open.TryPop(out var top))
        {
            var children = top.Node.ChildNodes;
            if (top.Next >= children.Length)
            {
                if (top.Node is IElement done)
                    blocks.Exit(done);
                continue;
            }
            open.Push((top.Node, top.Next + 1));
            if (++read % Section.ReadsPerCheck == 0)
                cancellationToken.ThrowIfCancellationRequested();
            switch (children[top.Next])
            {
                case IText text:
                    blocks.Text(text.Data);
                    break;
                case IElement element when !IsUnread(element.LocalName):
                    cursor.Anchor(element.SourceReference?.Position.Index ?? -1);
                    blocks.Enter(element);
                    open.Push((element, 0));
                    break;
                case IElement unread:
                    cursor.Anchor(unread.SourceReference?.Position.Index ?? -1);
                    cursor.Skip(unread);
                    break;
            }
        }
        blocks.FlushProse();
        return new HtmlContent(blocks.Blocks, blocks._parts.Read());
    }

    private void Text(string text)
    {
        var lines = _cursor.Trace(text, _traced) ? _traced : null;
        if (_pre == null && _heading == null && _break != Break.None && !string.IsNullOrWhiteSpace(text))
            NextLine();
        (_pre != null ? _code : _heading != null ? _held : _prose).Append(text, lines);
    }

    private void Enter(IElement element)
    {
        var name = element.LocalName;
        if (_pre != null || _heading != null)
        {
            if (Is(name, "br"))
                (_pre != null ? _code : _held).LineBreak();
            else if (_pre != null && Is(name, "code"))
                _language ??= LanguageOf(element);
            else
                Part(name);
            return;
        }
        End(BreakAt(name));
        if (LevelOf(name) > 0)
        {
            FlushProse();
            _heading = element;
            _parts.Heading();
        }
        else if (Is(name, "pre"))
        {
            FlushProse();
            Open(BlockKind.Code);
            (_pre, _language) = (element, null);
        }
        else if (Is(name, "br"))
            _prose.LineBreak();
        else if (IsList(name))
            _lists.Add((Is(name, "ol"), 0));
        else if (Is(name, "li"))
            Bullet();
        else if (Is(name, "dl"))
            _definitions.Add(Definition.None);
        else if (IsDefinition(name))
            Define(Is(name, "dt"));
        else if (Is(name, "table"))
        {
            FlushProse();
            Open(BlockKind.Table);
            _tables.Push(new HtmlColumns());
        }
        else if (IsRowGroup(name) && _tables.TryPeek(out var columns))
            columns.NextGroup();
        else if (IsRow(name))
        {
            FlushProse();
            Open(BlockKind.Row);
            _tables.Peek().NextRow();
        }
        else if (IsCell(name) && _parts.Row is { Table: not null } row)
        {
            for (var bars = _tables.Peek().Place(element); bars > 0; bars--)
                _prose.NextCell();
            row.Count++;
            row.HoldsData |= Is(name, "td");
            _break = Break.None;
        }
    }

    private void Exit(IElement element)
    {
        var name = element.LocalName;
        if (ReferenceEquals(element, _pre))
        {
            var (code, lines, _) = _code.Trimmed(lineFeedsOnly: true);
            Blocks.Add(new HtmlBlock(HtmlBlockKind.Code, 0, code, _language ?? LanguageOf(_pre) ?? "", lines));
            Close();
            _code.Clear();
            _pre = null;
        }
        else if (ReferenceEquals(element, _heading))
        {
            var (heading, lines, _) = _held.Trimmed(lineFeedsOnly: false);
            Blocks.Add(new HtmlBlock(HtmlBlockKind.Heading, LevelOf(name), heading, "", lines));
            _held.Clear();
            _heading = null;
        }
        else if (_pre != null || _heading != null)
            Part(name);
        else if (Is(name, "li"))
        {
            Close();
            End(BreakAt(name));
        }
        else if (Is(name, "table") || IsRow(name))
        {
            FlushProse();
            Close()?.CountIn(Is(element.ParentElement?.LocalName ?? "", "thead"));
            if (Is(name, "table"))
                _tables.Pop();
        }
        else if (IsList(name))
        {
            _lists.RemoveAt(_lists.Count - 1);
            FlushProse();
        }
        else if (Is(name, "dl"))
        {
            FlushProse();
            if (_definitions[^1] != Definition.None)
                Close();
            _definitions.RemoveAt(_definitions.Count - 1);
        }
        else
            End(BreakAt(name));
    }

    /// <summary>Where an element inside a heading or a pre starts or ends: its text is parted there when the page shows it parted.</summary>
    private void Part(string name)
    {
        var (text, by) = _pre != null ? (_code, '\n') : (_held, ' ');
        if (IsCell(name))
            text.Part(' ');
        else if (IsBlock(name))
            text.Part(by);
    }

    /// <summary>Whether it is a term or a definition of the definition list being read.</summary>
    private bool IsDefinition(string name) => _definitions.Count > 0 && (Is(name, "dt") || Is(name, "dd"));

    /// <summary>Whether it is a row of the table being read.</summary>
    private bool IsRow(string name) => _tables.Count > 0 && Is(name, "tr");

    /// <summary>What the start or the end of an element puts between the prose around it: items and lists stand on lines of one paragraph.</summary>
    private Break BreakAt(string name) => !IsBlock(name) ? Break.None
        : IsList(name) || Is(name, "li") || IsDefinition(name) ? Break.Line
        : Break.Paragraph;

    /// <summary>The prose read so far ends here, by <paramref name="by"/> or by more, when any was read since it last did.</summary>
    private void End(Break by)
    {
        if (_prose.HoldsText && _break < by)
            _break = by;
    }

    /// <summary>What comes next starts a line: of a paragraph of its own when the one read has ended, and else of that one.</summary>
    private void NextLine()
    {
        if (_break == Break.Paragraph)
            FlushProse();
        else
            _prose.NextLine();
        _break = Break.None;
    }

    /// <summary>
    /// A list item: a bullet, or its number in a numbered list, on a line of its own; a nested list keeps a count of its
    /// own. It is one of the document's parts from the line its bullet starts.
    /// </summary>
    private void Bullet()
    {
        NextLine();
        int? number = null;
        if (_lists.Count > 0 && _lists[^1].Numbered)
        {
            number = _lists[^1].Count + 1;
            _lists[^1] = (true, number.Value);
        }
        Open(BlockKind.Item, number);
        _prose.Mark(number is { } n ? n.ToString(CultureInfo.InvariantCulture) + ". " : "- ");
    }

    /// <summary>A term or a definition of a definition list: an item starts at a term after a definition, or at the list's first of either.</summary>
    private void Define(bool term)
    {
        var read = _definitions[^1];
        _definitions[^1] = term ? Definition.Term : Definition.Defined;
        if (read != Definition.None && (!term || read == Definition.Term))
        {
            NextLine();
            return;
        }
        FlushProse();
        if (read != Definition.None)
            Close();
        Open(BlockKind.Item);
    }

    private void Open(BlockKind kind, int? number = null) => _parts.Open(kind, number, Blocks.Count, _prose.Line);

    private HtmlPart? Close() => _parts.Close(Blocks.Count, _prose.LastTextLine);

    private void FlushProse()
    {
        var (text, lines, skipped) = _prose.Trimmed(lineFeedsOnly: false);
        if (!_prose.IsBlank)
            Blocks.Add(new HtmlBlock(HtmlBlockKind.Paragraph, 0, text, "", lines));
        _prose.Clear();
        _break = Break.None;
        _parts.ProseEnded(skipped);
    }
}
