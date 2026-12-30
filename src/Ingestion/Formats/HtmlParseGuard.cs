using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using AngleSharp.Html.Parser.Tokens;
using AngleSharp.Mathml.Dom;
using AngleSharp.Svg.Dom;
using AngleSharp.Text;

namespace DocLensMcp.Ingestion;

/// <summary>
/// One parse of an HTML text, watched as AngleSharp reads it. AngleSharp cannot be stopped from outside
/// a parse, but it hands every token to <see cref="OnToken"/> before acting on it and makes every element
/// through the factories this guard counts or announces it to <see cref="OnCreated"/>, so the call's token
/// and each bound are checked once per token, and a call that ends or a bound passed stops the parse with
/// an exception. The bounds are the nodes made, the depth of the newest element, the pre and listing tags
/// read in a row, each by a call nested in the one before, and the text copied. Markup AngleSharp reads in
/// more than linear time otherwise, such as what it puts in front of a table, is bounded by the call's time. The guard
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

    /// <summary>
    /// The most characters the parse may copy appending runs of text to the text before them: a run broken by markup the
    /// parser drops, such as a stray <c>&lt;</c> or an ignored tag, is copied whole at every append. A page of half a
    /// megabyte of code with a <c>&lt;</c> on every line copies about 2,350,000,000, in seconds; a page ten times as long
    /// copies a hundred times as much.
    /// </summary>
    public const long MaxCopied = 4_000_000_000;

    private const string AsParagraphs = "it is read as paragraphs, with no headings and no code blocks";

    private static readonly IElementFactory<Document, HtmlElement> _html = Default<HtmlElement>();
    private static readonly IElementFactory<Document, SvgElement> _svg = Default<SvgElement>();
    private static readonly IElementFactory<Document, MathElement> _math = Default<MathElement>();

    private readonly string _text;
    private readonly CancellationToken _cancellationToken;
    private IDocument? _document;
    // The newest element, until the next token finds it where the parser put it.
    private IElement? _newest;
    private long _nodes;
    private int _preChain;
    // The length of the text the next run would be appended to, 0 when a node made since ended it; and all copied so far.
    private long _run;
    private long _copied;
    private (string Name, int At)? _unread;
    private int _templates;
    private int _templateAt;
    private int _commentAt = -1;
    private int _commentEnd = -1;

    /// <param name="text">The text parsed: what a comment the document never closes runs to.</param>
    /// <param name="cancellationToken">The call's token.</param>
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

    /// <summary>Whether a comment that runs to the end of the text was opened as one and never closed, by <c>--&gt;</c> or <c>--!&gt;</c>.</summary>
    private static bool Unclosed(ReadOnlySpan<char> comment) =>
        comment.StartsWith("<!--", StringComparison.Ordinal) && !comment.EndsWith("-->", StringComparison.Ordinal)
        && !comment.EndsWith("--!>", StringComparison.Ordinal);

    private static string Swallowed(string what, int at) => $"unterminated {what} at offset {at}; the rest of the document was ignored";

    private void OnToken(HtmlToken token, TextRange range)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (_newest is { } newest && TooDeep(newest))
            throw new RefusedException($"the document nests its elements more than {MaxDepth} deep; {AsParagraphs}");
        _newest = null;
        if (_nodes > MaxNodes)
            throw new CutException(_document!, range.Start.Index);
        _preChain = token.Type == HtmlTokenType.StartTag && token.Name is "pre" or "listing" ? _preChain + 1 : 0;
        if (_preChain > HtmlTree.MaxPreChain)
            throw new RefusedException($"the document opens more than {HtmlTree.MaxPreChain} pre or listing elements in a row; {AsParagraphs}");
        switch (token.Type)
        {
            case HtmlTokenType.Character:
                _nodes++;
                Appended(token.Data.Length);
                if (token.Data.Length > 0)
                    Characters.Add((range.Start.Index, range.End.Index, token.Data));
                break;
            case HtmlTokenType.Comment:
                _nodes++;
                _run = 0;
                _unread = null;
                (_commentAt, _commentEnd) = (range.Start.Index, range.End.Index);
                break;
            case HtmlTokenType.StartTag:
                Opened(token.Name, range.Start.Index);
                break;
            case HtmlTokenType.EndTag:
                Closed(token.Name);
                break;
        }
    }

    /// <summary>A run of text: one that follows another with no node made between them is appended to it, by a copy of the whole.</summary>
    private void Appended(int length)
    {
        if (_run > 0)
            _copied += _run + length;
        _run += length;
        if (_copied > MaxCopied)
            throw new RefusedException($"the document breaks its text with more stray markup than is parsed in bounded time; {AsParagraphs}");
    }

    /// <summary>An element the parser announces: one its factory made, counted there, or a template, which no factory makes.</summary>
    private void OnCreated(IElement element, TextPosition position)
    {
        if (element is IHtmlTemplateElement)
            Made(element);
    }

    /// <summary>One more element made, and the text after it is a run of its own.</summary>
    private void Made(IElement element)
    {
        _document ??= element.Owner;
        _nodes++;
        _newest = element;
        _run = 0;
    }

    /// <summary>Whether an element lies more than <see cref="MaxDepth"/> deep in the tree, itself counted.</summary>
    private static bool TooDeep(IElement element)
    {
        var depth = 0;
        for (INode? up = element; up is IElement; up = up.Parent)
        {
            if (++depth > MaxDepth)
                return true;
        }
        return false;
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

    /// <summary>An end tag, which closes a script, style or noscript, or the innermost template.</summary>
    private void Closed(string name)
    {
        if (_unread?.Name == name)
            _unread = null;
        if (name == "template" && _templates > 0)
            _templates--;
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
