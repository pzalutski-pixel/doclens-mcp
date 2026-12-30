using System.Globalization;
using AngleSharp.Dom;

namespace DocLensMcp.Ingestion;

/// <summary>
/// The blocks of a parsed HTML document, read by one walk of its tree in document order that never
/// recurses however deep the tree. <c>h1</c>–<c>h6</c> are headings; a <c>pre</c> is one code block
/// with no structure inside: its content is its text as the page shows it, a <c>br</c> a line break,
/// and its language the first one a <c>code</c> in it names by class (<c>language-x</c> or
/// <c>lang-x</c>), or else the pre's own. Inside a heading, a heading or a pre is the heading's text.
/// Scripts, styles, noscripts and template content are not read; every other text is, as the page
/// shows it (a textarea's, a title's); a list item is a bullet or its number on a line of its own, a
/// definition list's term, with its definitions on lines under it, is an item without a bullet, and a table's row is a run
/// of its own, its cells parted by bars, as a pipe table's are. Outside a heading each item, pre, table and row is an
/// <see cref="HtmlPart"/>. Every text read is traced to the file's lines by an <see cref="HtmlSourceCursor"/>, told of each
/// element as it is met.
/// </summary>
internal sealed class HtmlBlocks
{
    private static readonly HashSet<string> _unread = new(StringComparer.OrdinalIgnoreCase) { "script", "style", "noscript", "template" };

    /// <summary>Elements whose end finishes a run of prose.</summary>
    private static readonly HashSet<string> _breaks = new(StringComparer.OrdinalIgnoreCase)
    { "p", "div", "blockquote", "section", "article", "header", "footer", "caption" };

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
    private readonly HtmlOpenParts _parts = new();
    private IElement? _heading;
    private int _level;
    private IElement? _pre;
    private string? _language;
    // Whether a paragraph of the cell being read has ended: the cell's next text is a paragraph of its own, and the next cell is not.
    private bool _paragraphEnded;

    private HtmlBlocks(HtmlSourceCursor cursor)
    {
        _cursor = cursor;
    }

    /// <summary>How far an item of a definition list is read: it may have several terms, and then several definitions.</summary>
    private enum Definition { None, Term, Defined }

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
                case IElement element when !_unread.Contains(element.LocalName):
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
        if (_pre != null)
            _code.Append(text, lines);
        else if (_heading != null)
            _held.Append(text, lines);
        else
        {
            if (_paragraphEnded && !string.IsNullOrWhiteSpace(text))
                FlushProse();
            _prose.Append(text, lines);
        }
    }

    private void Enter(IElement element)
    {
        var name = element.LocalName;
        if (_pre != null)
        {
            if (Is(name, "br"))
                _code.Write("\n");
            else if (Is(name, "code") && _language == null)
                _language = LanguageOf(element);
            return;
        }
        var level = LevelOf(name);
        if (_heading != null && (level > 0 || Is(name, "pre")))
            return;
        if (level > 0)
        {
            FlushProse();
            _held.Clear();
            (_heading, _level) = (element, level);
            _parts.Heading(open: true);
        }
        else if (Is(name, "pre"))
        {
            FlushProse();
            Open(BlockKind.Code);
            (_pre, _language) = (element, null);
            _code.Clear();
        }
        else if (Is(name, "br"))
            Append("\n");
        else if (Is(name, "ol") || Is(name, "ul"))
            _lists.Add((Is(name, "ol"), 0));
        else if (Is(name, "li"))
            Bullet();
        else if (Is(name, "dl"))
            _definitions.Add(Definition.None);
        else if (_definitions.Count > 0 && (Is(name, "dt") || Is(name, "dd")))
            Define(Is(name, "dt"));
        else if (Is(name, "table") || Is(name, "tr"))
        {
            FlushProse();
            Open(Is(name, "tr") ? BlockKind.Row : BlockKind.Table);
        }
        else if ((Is(name, "td") || Is(name, "th")) && _parts.Row is { } row)
        {
            if (row.Count++ > 0)
                _prose.NextCell();
            row.HoldsData |= Is(name, "td");
            _paragraphEnded = false;
        }
    }

    private void Exit(IElement element)
    {
        if (_pre != null)
        {
            if (ReferenceEquals(element, _pre))
            {
                var (code, lines, _) = _code.Trimmed(lineFeedsOnly: true);
                Blocks.Add(new HtmlBlock(HtmlBlockKind.Code, 0, code, _language ?? LanguageOf(_pre) ?? "", lines));
                Close();
                _code.Clear();
                _pre = null;
            }
            return;
        }
        if (ReferenceEquals(element, _heading))
        {
            var (heading, lines, _) = _held.Trimmed(lineFeedsOnly: false);
            Blocks.Add(new HtmlBlock(HtmlBlockKind.Heading, _level, heading, "", lines));
            _held.Clear();
            _heading = null;
            _parts.Heading(open: false);
            return;
        }
        var name = element.LocalName;
        if (Is(name, "li"))
            Close();
        else if (Is(name, "table") || Is(name, "tr"))
        {
            FlushProse();
            Close()?.CountIn(Is(element.ParentElement?.LocalName ?? "", "thead"));
        }
        else if (Is(name, "ol") || Is(name, "ul"))
        {
            if (_lists.Count > 0)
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
        else if (_heading != null && (Is(name, "td") || Is(name, "th")))
            Append(" ");
        else if (_breaks.Contains(name))
        {
            if (_parts.Row != null)
                _paragraphEnded = true;
            else
                FlushProse();
        }
    }

    /// <summary>A mark the walk writes itself, into the heading or the prose being read.</summary>
    private void Append(string text)
    {
        if (_heading != null)
            _held.Write(text);
        else
            _prose.Write(text);
    }

    /// <summary>
    /// A list item: a bullet, or its number in a numbered list, on a line of its own; a nested list keeps a count of its
    /// own. It is one of the document's parts from the line its bullet starts.
    /// </summary>
    private void Bullet()
    {
        if (_paragraphEnded)
            FlushProse();
        if (_prose.Length > 0)
            Append("\n");
        int? number = null;
        if (_lists.Count > 0 && _lists[^1].Numbered)
        {
            number = _lists[^1].Count + 1;
            _lists[^1] = (true, number.Value);
        }
        Open(BlockKind.Item, number);
        Append(number is { } n ? n.ToString(CultureInfo.InvariantCulture) + ". " : "- ");
    }

    /// <summary>A term or a definition of a definition list: an item starts at a term after a definition, or at the list's first of either.</summary>
    private void Define(bool term)
    {
        var read = _definitions[^1];
        _definitions[^1] = term ? Definition.Term : Definition.Defined;
        if (read != Definition.None && (!term || read == Definition.Term))
        {
            if (!_prose.AtLineStart)
                Append("\n");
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
        _paragraphEnded = false;
        _parts.ProseEnded(skipped);
    }

    /// <summary>The language an element's class names as <c>language-x</c> or <c>lang-x</c>, or null when it names none.</summary>
    private static string? LanguageOf(IElement element)
    {
        if (element.GetAttribute("class") is not { } classes)
            return null;
        foreach (var token in classes.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var prefix in new[] { "language-", "lang-" })
            {
                if (token.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return token[prefix.Length..];
            }
        }
        return null;
    }

    private static bool Is(string name, string html) => name.Equals(html, StringComparison.OrdinalIgnoreCase);

    private static int LevelOf(string name) =>
        name.Length == 2 && (name[0] is 'h' or 'H') && name[1] >= '1' && name[1] <= '6'
            ? name[1] - '0'
            : 0;
}
