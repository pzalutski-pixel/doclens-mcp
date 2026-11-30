using System.Globalization;
using AngleSharp.Dom;

namespace DocLensMcp.Ingestion;

/// <summary>What kind of block <see cref="HtmlBlocks"/> found.</summary>
internal enum HtmlBlockKind { Heading, Paragraph, Code }

/// <summary>
/// One block of an HTML document, in document order, with the markup already
/// gone: a heading and its level, a run of prose, or a code block and the
/// language it was given, with the lines of the file each line of its text
/// holds text from (<see cref="SourceLines"/>' marks for none and untraced).
/// The walk produces these and the format lays them out; neither needs the
/// other's half.
/// </summary>
internal sealed record HtmlBlock(HtmlBlockKind Kind, int Level, string Text, string Language, IReadOnlyList<(int First, int Last)> Lines);

/// <summary>
/// The blocks of a parsed HTML document, read by one walk of its tree in document order that never
/// recurses however deep the tree. <c>h1</c>–<c>h6</c> are headings; a <c>pre</c> is one code block
/// with no structure inside: its content is its text as the page shows it, a <c>br</c> a line break,
/// and its language the first one a <c>code</c> in it names by class (<c>language-x</c> or
/// <c>lang-x</c>), or else the pre's own. Inside a heading, a heading or a pre is the heading's text.
/// Scripts, styles, noscripts and template content are not read; every other text is, as the page
/// shows it (a textarea's, a title's), and a list item is a bullet or its number on a line of its own, and, outside a
/// heading, an <see cref="HtmlItem"/>. Every text read is
/// traced to the file's lines by an <see cref="HtmlSourceCursor"/>, told of each element as it is met.
/// </summary>
internal sealed class HtmlBlocks
{
    private static readonly HashSet<string> _unread = new(StringComparer.OrdinalIgnoreCase) { "script", "style", "noscript", "template" };

    /// <summary>Elements whose end finishes a run of prose.</summary>
    private static readonly HashSet<string> _breaks = new(StringComparer.OrdinalIgnoreCase)
    { "p", "div", "ul", "ol", "table", "blockquote", "tr", "section", "article", "header", "footer" };

    private readonly TracedText _prose = new();
    private readonly TracedText _held = new();
    private readonly TracedText _code = new();
    private readonly HtmlSourceCursor _cursor;
    private readonly List<int> _traced = new();
    // The lists being read, innermost last: whether each numbers its items and how many it has
    // produced. An ordered list read as bullets would lose which step a sentence belongs to.
    private readonly List<(bool Numbered, int Count)> _lists = new();
    // The items being read, innermost last, null for one inside a heading; and the starts (false) and ends (true) of
    // items counted in lines of the prose not yet a block.
    private readonly List<HtmlItem?> _openItems = new();
    private readonly List<(HtmlItem Item, bool End)> _inProse = new();
    private IElement? _heading;
    private int _level;
    private IElement? _pre;
    private string? _language;

    private HtmlBlocks(HtmlSourceCursor cursor)
    {
        _cursor = cursor;
    }

    private List<HtmlBlock> Blocks { get; } = new();

    private List<HtmlItem> Items { get; } = new();

    /// <summary>The document's blocks and list items, checking the call's token every <see cref="Section.ReadsPerCheck"/> nodes.</summary>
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
        return new HtmlContent(blocks.Blocks, blocks.Items.Where(i => i.LastBlock >= i.FirstBlock).ToList());
    }

    private void Text(string text)
    {
        var lines = _cursor.Trace(text, _traced) ? _traced : null;
        if (_pre != null)
            _code.Append(text, lines);
        else if (_heading != null)
            _held.Append(text, lines);
        else
            _prose.Append(text, lines);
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
        }
        else if (Is(name, "pre"))
        {
            FlushProse();
            (_pre, _language) = (element, null);
            _code.Clear();
        }
        else if (Is(name, "br"))
            Append("\n");
        else if (Is(name, "ol") || Is(name, "ul"))
            _lists.Add((Is(name, "ol"), 0));
        else if (Is(name, "li"))
            Bullet();
    }

    private void Exit(IElement element)
    {
        if (_pre != null)
        {
            if (ReferenceEquals(element, _pre))
            {
                var (code, lines, _) = _code.Trimmed(lineFeedsOnly: true);
                Blocks.Add(new HtmlBlock(HtmlBlockKind.Code, 0, code, _language ?? LanguageOf(_pre) ?? "", lines));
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
            return;
        }
        var name = element.LocalName;
        if (Is(name, "li"))
            EndItem();
        else if (Is(name, "ol") || Is(name, "ul"))
        {
            if (_lists.Count > 0)
                _lists.RemoveAt(_lists.Count - 1);
            FlushProse();
        }
        else if (Is(name, "td") || Is(name, "th"))
            Append(" ");
        else if (_breaks.Contains(name))
            FlushProse();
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
    /// own. Outside a heading the item is one of the document's items, from the line its bullet starts.
    /// </summary>
    private void Bullet()
    {
        if (_prose.Length > 0)
            Append("\n");
        var numbered = _lists.Count > 0 && _lists[^1].Numbered;
        int? number = null;
        if (numbered)
        {
            var count = _lists[^1].Count + 1;
            _lists[^1] = (true, count);
            number = count;
        }
        HtmlItem? item = null;
        if (_heading == null)
        {
            item = new HtmlItem { FirstBlock = Blocks.Count, FirstLine = _prose.Line, Depth = _openItems.Count(i => i != null), Number = number };
            Items.Add(item);
            _inProse.Add((item, false));
        }
        _openItems.Add(item);
        Append(number is { } n ? n.ToString(CultureInfo.InvariantCulture) + ". " : "- ");
    }

    /// <summary>The end of the innermost item: the last line of the prose that holds text, or else the end of the last block.</summary>
    private void EndItem()
    {
        if (_openItems.Count == 0)
            return;
        var item = _openItems[^1];
        _openItems.RemoveAt(_openItems.Count - 1);
        if (item == null)
            return;
        if (_prose.LastTextLine >= 0)
        {
            (item.LastBlock, item.LastLine) = (Blocks.Count, _prose.LastTextLine);
            _inProse.Add((item, true));
        }
        else
        {
            (item.LastBlock, item.LastLine) = (Blocks.Count - 1, HtmlItem.ToTheEnd);
        }
    }

    private void FlushProse()
    {
        var (text, lines, skipped) = _prose.Trimmed(lineFeedsOnly: false);
        _prose.Clear();
        if (text.Length > 0)
        {
            // The items' lines were counted in the prose as written; the block's text starts past the lines trimmed off.
            foreach (var (item, end) in _inProse)
            {
                if (end)
                    item.LastLine -= skipped;
                else
                    item.FirstLine -= skipped;
            }
            Blocks.Add(new HtmlBlock(HtmlBlockKind.Paragraph, 0, text, "", lines));
        }
        _inProse.Clear();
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
