using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Dom.Events;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Dom.Events;
using AngleSharp.Html.Parser;
using AngleSharp.Html.Parser.Tokens;
using AngleSharp.Mathml.Dom;
using AngleSharp.Svg.Dom;
using AngleSharp.Text;

namespace DocLensMcp.Ingestion;

/// <summary>
/// One parse of an HTML text, watched as AngleSharp reads it. AngleSharp cannot be stopped from outside
/// a parse, but it hands every token to <see cref="OnToken"/> before acting on it, makes every element
/// through the factories this guard counts or announces it to <see cref="OnCreated"/>, and reports each
/// parse error to <see cref="OnError"/>, so each bound is checked once per token and a bound passed
/// stops the parse with an exception. The bounds are the nodes made, the depth of the newest element
/// among those <see cref="HtmlOpenElements"/> follows, and what <see cref="HtmlParseCost"/> counts. It
/// also notes what the document ends inside (a comment, or an element whose content is not read) so the
/// format can say what was lost, and keeps every run of text the tokenizer reads with where it lies, so
/// <see cref="HtmlSourceCursor"/> can trace the text of the tree to the lines it came from.
/// </summary>
internal sealed class HtmlParseGuard
{
    /// <summary>The most nodes a parse makes: elements, the copies of formatting elements it reopens, comments and runs of text.</summary>
    public const int MaxNodes = 1_000_000;

    /// <summary>How deep the parse may nest one element, a template's content counted under the template.</summary>
    public const int MaxDepth = 256;

    /// <summary>The formatting elements, whose end tag runs the HTML standard's adoption agency when it is misnested.</summary>
    private static readonly HashSet<string> _formatting = new(StringComparer.Ordinal)
    { "a", "b", "big", "code", "em", "font", "i", "nobr", "s", "small", "strike", "strong", "tt", "u" };

    private static readonly IElementFactory<Document, HtmlElement> _html = Default<HtmlElement>();
    private static readonly IElementFactory<Document, SvgElement> _svg = Default<SvgElement>();
    private static readonly IElementFactory<Document, MathElement> _math = Default<MathElement>();

    private readonly string _text;
    private readonly CancellationToken _cancellationToken;
    private readonly HtmlParseCost _cost = new();
    private readonly HtmlOpenElements _open = new();
    // The elements made since the last token, each looked at where the parser put it.
    private readonly List<IElement> _madeSince = new();
    private IDocument? _document;
    private IElement? _factoryMade;
    private long _nodes;
    private long _tokens;
    private int _characters;
    private (string Name, int At)? _unread;
    private int _templates;
    private int _templateAt;
    private int _commentAt = -1;
    private int _commentEnd = -1;

    /// <param name="text">The text parsed: what a comment the document never closes runs to.</param>
    /// <param name="cancellationToken">The call's token, checked every <see cref="Section.ReadsPerCheck"/> tokens.</param>
    public HtmlParseGuard(string text, CancellationToken cancellationToken)
    {
        _text = text;
        _cancellationToken = cancellationToken;
    }

    /// <summary>The default factories of the three kinds of element, each wrapped so every element it makes is counted.</summary>
    public IConfiguration Configuration() => AngleSharp.Configuration.Default
        .WithOnly<IElementFactory<Document, HtmlElement>>(new Counted<HtmlElement>(this, _html))
        .WithOnly<IElementFactory<Document, SvgElement>>(new Counted<SvgElement>(this, _svg))
        .WithOnly<IElementFactory<Document, MathElement>>(new Counted<MathElement>(this, _math));

    /// <summary>
    /// The parser's options: scripting on, as a browser reads a page, so a
    /// noscript's content is text; a script's text is never read, so it is
    /// never kept; every element keeps where its tag starts; every token
    /// passes <see cref="OnToken"/> first.
    /// </summary>
    public HtmlParserOptions Options() =>
        new() { IsScripting = true, SkipScriptText = true, IsKeepingSourceReferences = true, OnToken = OnToken, OnCreated = OnCreated };

    /// <summary>Every run of text the tokenizer read, in the order it read them: where it starts and ends in the text parsed, and its characters.</summary>
    public List<(int Start, int End, string Data)> Characters { get; } = new();

    /// <summary>What the document ends inside, each a warning: the rest of it is in a comment or in an element whose content is not read.</summary>
    public IEnumerable<string> Unterminated()
    {
        if (_commentEnd == _text.Length && Unclosed(_text.AsSpan(_commentAt)))
            yield return Swallowed("comment", _commentAt);
        if (_unread is { } unread)
            yield return Swallowed(unread.Name, unread.At);
        else if (_templates > 0)
            yield return Swallowed("template", _templateAt);
    }

    /// <summary>
    /// A parse error the parser reports. The one it reports for a run of text
    /// a table may not hold, as it puts the run in front of the table, is the
    /// only sign of that the parse gives; it is counted as text fostered, which
    /// overstates the cost of the same error reported elsewhere.
    /// </summary>
    public void OnError(object sender, Event error)
    {
        if (error is HtmlErrorEvent { Code: (int)HtmlParseError.TokenNotPossible } && _characters > 0)
            _cost.FosteredText(_characters);
    }

    /// <summary>Whether a comment that runs to the end of the text was opened as one and never closed, by <c>--&gt;</c> or <c>--!&gt;</c>.</summary>
    private static bool Unclosed(ReadOnlySpan<char> comment) =>
        comment.StartsWith("<!--", StringComparison.Ordinal) && !comment.EndsWith("-->", StringComparison.Ordinal)
        && !comment.EndsWith("--!>", StringComparison.Ordinal);

    private static string Swallowed(string what, int at) => $"unterminated {what} at offset {at}; the rest of the document was ignored";

    private void OnToken(HtmlToken token, TextRange range)
    {
        // The call's token is checked as the tokens are read.
        if (_tokens++ % Section.ReadsPerCheck == 0)
            _cancellationToken.ThrowIfCancellationRequested();
        if (_madeSince.Count > 0)
            Settle();
        if (_nodes > MaxNodes)
            throw new CutException(_document!, range.Start.Index);
        _characters = 0;
        _cost.Chained(token.Type == HtmlTokenType.StartTag && token.Name is "pre" or "listing");
        switch (token.Type)
        {
            case HtmlTokenType.Character:
                _nodes++;
                _characters = token.Data.Length;
                _cost.Text(token.Data.Length);
                if (token.Data.Length > 0)
                    Characters.Add((range.Start.Index, range.End.Index, token.Data));
                break;
            case HtmlTokenType.Comment:
                _nodes++;
                _cost.Broken();
                _unread = null;
                (_commentAt, _commentEnd) = (range.Start.Index, range.End.Index);
                break;
            case HtmlTokenType.StartTag:
                _cost.Tag(_open.Count);
                Opened(token.Name, range.Start.Index);
                if (token.Name is "html" or "body" && token is HtmlTagToken { Attributes.Count: > 0 } tag)
                    _cost.Merged(token.Name, tag.Attributes.Count);
                if (token.Name is "a" or "nobr")
                    _cost.Moved(_open.MostChildrenAbove(token.Name));
                break;
            case HtmlTokenType.EndTag:
                _cost.Tag(_open.Count);
                if (_formatting.Contains(token.Name))
                    _cost.Moved(_open.MostChildrenAbove(token.Name));
                Closed(token.Name);
                break;
            case HtmlTokenType.EndOfFile:
                _cost.TemplatesEnding();
                break;
        }
    }

    /// <summary>An element the parser announces: one its factory made, counted there, or a template, which no factory makes.</summary>
    private void OnCreated(IElement element, TextPosition position)
    {
        if (!ReferenceEquals(element, _factoryMade))
            Made(element);
        if (element is IHtmlTemplateElement template)
        {
            _open.Host(template);
            _cost.TemplateOpened(template);
        }
    }

    /// <summary>One more element made, and the text after it is a run of its own.</summary>
    private void Made(IElement element)
    {
        _document ??= element.Owner;
        _nodes++;
        _madeSince.Add(element);
        _cost.Broken();
    }

    /// <summary>
    /// The elements made since the last token, where the parser put them: an
    /// element that is not its parent's last child was put in front of a
    /// table, one that holds children had them moved into it, a table is one
    /// the parser may put things in front of, and the newest is placed among
    /// the open elements. The node next to a node is found by a walk of its
    /// parent's children, so only the parent's last child is looked at.
    /// </summary>
    private void Settle()
    {
        var fostered = false;
        foreach (var element in _madeSince)
        {
            fostered = element.Parent?.ChildNodes is { Length: > 0 } children && !ReferenceEquals(children[^1], element);
            if (fostered)
                _cost.FosteredElement(element.Parent!.ChildNodes.Length);
            if (element.ChildNodes.Length > 0)
                _cost.Moved(element.ChildNodes.Length);
            if (element.LocalName == "table")
                _cost.Table(element);
            else if (element is IHtmlBaseElement)
                _cost.Based(_nodes);
        }
        _open.Place(_madeSince[^1], fostered);
        _madeSince.Clear();
    }

    /// <summary>
    /// A start tag: a script, a style or a noscript reads the text after it
    /// as its content up to its own end tag, so another tag means it did not;
    /// a template's content is its own until its end tag.
    /// </summary>
    private void Opened(string name, int at)
    {
        _unread = name is "script" or "style" or "noscript" ? (name, at) : null;
        if (name == "template" && _templates++ == 0)
            _templateAt = at;
    }

    /// <summary>An end tag, which closes the newest element when it names it, and a template's moves what the template holds.</summary>
    private void Closed(string name)
    {
        _open.Closed(name);
        if (_unread?.Name == name)
            _unread = null;
        if (name != "template")
            return;
        if (_templates > 0)
            _templates--;
        _cost.TemplateClosing();
    }

    /// <summary>AngleSharp's own factory of one kind of element, read once.</summary>
    private static IElementFactory<Document, TElement> Default<TElement>()
        where TElement : Element
    {
        using var context = BrowsingContext.New(AngleSharp.Configuration.Default);
        return context.GetService<IElementFactory<Document, TElement>>()!;
    }

    /// <summary>
    /// A factory of one kind of element that counts every element it makes:
    /// the parser makes each element but a template through it, and so every
    /// copy of a formatting element it reopens, which no other hook sees.
    /// </summary>
    private sealed class Counted<TElement>(HtmlParseGuard guard, IElementFactory<Document, TElement> inner) : IElementFactory<Document, TElement>
        where TElement : Element
    {
        public TElement Create(Document document, string localName, string? prefix = null, NodeFlags flags = NodeFlags.None)
        {
            var element = inner.Create(document, localName, prefix, flags);
            guard._factoryMade = element;
            guard.Made(element);
            return element;
        }
    }

    /// <summary>
    /// What stops a parse at <see cref="MaxNodes"/>: the document as the
    /// parser had built it, every token before the one at <paramref name="at"/>
    /// read and none after.
    /// </summary>
    public sealed class CutException(IDocument document, int at) : Exception
    {
        public IDocument Document { get; } = document;

        public int At { get; } = at;
    }

    /// <summary>What stops a parse that would cost more than it may; the document is read as paragraphs, and the message says why.</summary>
    public sealed class RefusedException(string message) : Exception(message)
    {
    }
}
