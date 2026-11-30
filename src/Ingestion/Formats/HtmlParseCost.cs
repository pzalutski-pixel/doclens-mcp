using AngleSharp.Dom;

namespace DocLensMcp.Ingestion;

/// <summary>
/// What one parse of an HTML text has cost, as <see cref="HtmlParseGuard"/> sees it, and what it may
/// cost: a count past its bound stops the parse with <see cref="HtmlParseGuard.RefusedException"/>,
/// and the document is read as paragraphs. Each count follows a walk or copy AngleSharp makes: the
/// elements open above each tag it reads; the text it copies appending a run to the run before; the
/// children of a table's parent it walks to put something in front of the table; the attributes
/// already on the html or body element it walks to add a repeated tag's; the page it walks for the
/// address a base element names; the children of one element it moves into another, one at a time
/// from the first. It also counts consecutive pre or listing start tags, each read by a call nested
/// in the one before.
/// </summary>
internal sealed class HtmlParseCost
{
    /// <summary>
    /// The most nodes the parse may walk: the elements open above each tag it
    /// reads, the children ahead of a table it puts something in front of and
    /// the attributes on an html or body element it adds to.
    /// </summary>
    public const long MaxWalked = 100_000_000;

    /// <summary>The most nodes the parse may walk for the address its base elements name, each base element a walk of the page.</summary>
    public const long MaxBased = 10_000_000;

    /// <summary>
    /// The most the parse may shift moving the children of one element into another one at a time from
    /// the first: half the square of their number for each move. A template of 80,000 children,
    /// 3,200,000,000 shifts, parses and closes in under a second on a Debug build.
    /// </summary>
    public const long MaxMoved = 4_000_000_000;

    /// <summary>
    /// The most characters the parse may copy appending runs of text to the
    /// text before them: a run broken by markup the parse drops — a stray
    /// <c>&lt;</c>, an ignored tag — or put in front of a table is copied whole
    /// at every append. A page of half a megabyte of code with a <c>&lt;</c>
    /// on every line copies about 2,350,000,000.
    /// </summary>
    public const long MaxAppended = 4_000_000_000;

    private const string AsParagraphs = "it is read as paragraphs, with no headings and no code blocks";

    private const string Fostered = $"the document puts more of its content in front of its tables than is parsed in bounded time; {AsParagraphs}";

    // The templates open, innermost last.
    private readonly List<IElement> _templates = new();
    private long _walked;
    private long _based;
    private long _moved;
    private long _appended;
    private long _run;
    private bool _textBroken = true;
    private int _chained;
    // What a table's parent may hold ahead of it: the most any table had when
    // it was made, children and the text right before it, and all that has
    // been put in front of a table since.
    private long _aheadOfTables;
    private long _textAheadOfTables;
    private long _fostered;
    private long _fosteredText;
    private long _htmlAttributes;
    private long _bodyAttributes;

    /// <summary>A node made: the text after it is a run of its own.</summary>
    public void Broken() => _textBroken = true;

    /// <summary>
    /// A run of text that follows another with no node made between them is
    /// appended to it, and the parser copies the whole run to append it; a
    /// run after a node made is counted as one of its own.
    /// </summary>
    public void Text(int length)
    {
        if (_textBroken)
        {
            (_run, _textBroken) = (length, false);
            return;
        }
        _run += length;
        Copied(_run, $"the document breaks its text with more stray markup than is parsed in bounded time; {AsParagraphs}");
    }

    /// <summary>A tag, read with <paramref name="open"/> elements open above it.</summary>
    public void Tag(int open) =>
        Walked(open, $"the document reads more tags under more open elements than are parsed in bounded time; {AsParagraphs}");

    /// <summary>
    /// A token, which is a pre or listing start tag or not: the parser reads
    /// the token after such a tag by a call nested in the one that read it,
    /// so a run of them nests one call per tag, and any other token ends it.
    /// </summary>
    public void Chained(bool preOrListing)
    {
        _chained = preOrListing ? _chained + 1 : 0;
        if (_chained > HtmlTree.MaxPreChain)
            throw new HtmlParseGuard.RefusedException($"the document opens more than {HtmlTree.MaxPreChain} pre or listing elements in a row; {AsParagraphs}");
    }

    /// <summary>
    /// A table made, its parent's last child: what its parent holds ahead of
    /// it, the most the parser may walk to put something in front of it, and
    /// the text right in front of it, which what it puts there is appended to.
    /// </summary>
    public void Table(IElement table)
    {
        if (table.Parent?.ChildNodes is not { Length: > 0 } children)
            return;
        _aheadOfTables = Math.Max(_aheadOfTables, children.Length);
        if (children.Length > 1 && ReferenceEquals(children[^1], table) && children[^2] is ICharacterData text)
            _textAheadOfTables = Math.Max(_textAheadOfTables, text.Length);
    }

    /// <summary>An element put in front of a table, among the <paramref name="children"/> the parser walked to find the table.</summary>
    public void FosteredElement(int children)
    {
        _fostered++;
        Walked(children, Fostered);
    }

    /// <summary>
    /// A run of text put in front of a table: the parser walks the table's
    /// parent to find it, and appends the run to the text right in front of it.
    /// </summary>
    public void FosteredText(int length)
    {
        _fostered++;
        _fosteredText += length;
        Walked(_aheadOfTables + _fostered, Fostered);
        Copied(_textAheadOfTables + _fosteredText, Fostered);
    }

    /// <summary>
    /// A start tag named html or body with <paramref name="attributes"/>: the
    /// parser adds each to the element the first such tag made, unless it is
    /// there already, which it finds by a walk of those there.
    /// </summary>
    public void Merged(string name, int attributes)
    {
        var html = name == "html";
        var there = html ? _htmlAttributes : _bodyAttributes;
        if (html)
            _htmlAttributes += attributes;
        else
            _bodyAttributes += attributes;
        Walked(attributes * there, $"the document repeats its html or body tag with more attributes than are parsed in bounded time; {AsParagraphs}");
    }

    /// <summary>
    /// A base element made, among <paramref name="nodes"/> nodes: the parser
    /// walks the document's nodes for the base element that names its address,
    /// a walk that costs about ten times as much a node as those
    /// <see cref="MaxWalked"/> bounds, so it has a bound of its own.
    /// </summary>
    public void Based(long nodes)
    {
        _based += nodes;
        if (_based > MaxBased)
            throw new HtmlParseGuard.RefusedException($"the document makes more base elements over more of the page than are parsed in bounded time; {AsParagraphs}");
    }

    /// <summary>A template made: the parser moves what it holds into its content at its end tag.</summary>
    public void TemplateOpened(IElement template) => _templates.Add(template);

    /// <summary>A template's end tag, read before the parser acts on it: the template made last, if one is open, has its children moved.</summary>
    public void TemplateClosing()
    {
        if (_templates.Count == 0)
            return;
        Moved(_templates[^1].ChildNodes.Length);
        _templates.RemoveAt(_templates.Count - 1);
    }

    /// <summary>The end of the text: every template still open has its children moved.</summary>
    public void TemplatesEnding()
    {
        while (_templates.Count > 0)
            TemplateClosing();
    }

    /// <summary>
    /// The children of one element the parser moves into another — a
    /// template's into its content, the element's above a misnested
    /// formatting element into a copy of it — each taken from the first place,
    /// so the move costs the square of their number.
    /// </summary>
    public void Moved(long children)
    {
        _moved += children * children / 2;
        if (_moved > MaxMoved)
            throw new HtmlParseGuard.RefusedException($"the document moves more of its content from one element to another than is parsed in bounded time; {AsParagraphs}");
    }

    private void Walked(long elements, string why)
    {
        _walked += elements;
        if (_walked > MaxWalked)
            throw new HtmlParseGuard.RefusedException(why);
    }

    private void Copied(long characters, string why)
    {
        _appended += characters;
        if (_appended > MaxAppended)
            throw new HtmlParseGuard.RefusedException(why);
    }
}
