using AngleSharp.Dom;
using AngleSharp.Html.Dom;

namespace DocLensMcp.Ingestion;

/// <summary>
/// The elements one HTML parse has open, as <see cref="HtmlParseGuard"/> follows them from the elements
/// the parser makes and the end tags it reads: from the root down to the newest element placed, a
/// template's content counted under its template. It approximates the parser's stack of open elements:
/// an element put in its parent's last place cuts the stack back to that parent, one put in front of a
/// table goes on top of the table, which the parser keeps open under it, and an end tag that names the
/// newest closes it.
/// </summary>
internal sealed class HtmlOpenElements
{
    private const string AsParagraphs = "it is read as paragraphs, with no headings and no code blocks";

    private readonly List<IElement> _chain = new();
    private readonly Dictionary<INode, IElement> _hosts = new(ReferenceEqualityComparer.Instance);

    /// <summary>How many elements are open.</summary>
    public int Count => _chain.Count;

    /// <summary>A template made: what sits at the top of its content sits under it.</summary>
    public void Host(IHtmlTemplateElement template) => _hosts[template.Content] = template;

    /// <summary>
    /// The newest element at its place: the open elements are cut back to its
    /// parent — or, when it was put in front of a table, to the table, which
    /// stays open under it — or walked up from that parent when the parser put
    /// it elsewhere, and it goes on top. Past
    /// <see cref="HtmlParseGuard.MaxDepth"/> the parse is refused.
    /// </summary>
    public void Place(IElement element, bool fostered)
    {
        var parent = Up(element);
        var at = _chain.Count - 1;
        while (at >= 0 && !ReferenceEquals(_chain[at], parent)
               && !(fostered && _chain[at].LocalName == "table" && ReferenceEquals(Up(_chain[at]), parent)))
            at--;
        if (at >= 0)
            _chain.RemoveRange(at + 1, _chain.Count - at - 1);
        else
        {
            _chain.Clear();
            for (var up = parent; up != null && _chain.Count <= HtmlParseGuard.MaxDepth; up = Up(up))
                _chain.Add(up);
            _chain.Reverse();
        }
        _chain.Add(element);
        if (_chain.Count > HtmlParseGuard.MaxDepth)
            throw new HtmlParseGuard.RefusedException($"the document nests its elements more than {HtmlParseGuard.MaxDepth} deep; {AsParagraphs}");
    }

    /// <summary>An end tag, which closes the newest element when it names it.</summary>
    public void Closed(string name)
    {
        if (_chain.Count > 0 && _chain[^1].LocalName == name)
            _chain.RemoveAt(_chain.Count - 1);
    }

    /// <summary>
    /// The most children an element open above the newest one named
    /// <paramref name="name"/> holds, or 0 when no such element is open or it
    /// is the newest: what the adoption agency of the HTML standard, run for a
    /// misnested formatting tag of that name, moves one at a time out of the
    /// open element above it into a copy of it.
    /// </summary>
    public int MostChildrenAbove(string name)
    {
        var at = _chain.Count - 1;
        while (at >= 0 && _chain[at].LocalName != name)
            at--;
        var most = 0;
        for (var above = at + 1; at >= 0 && above < _chain.Count; above++)
            most = Math.Max(most, _chain[above].ChildNodes.Length);
        return most;
    }

    /// <summary>The element a node sits in, the template for an element at the top of a template's content.</summary>
    private IElement? Up(INode node) =>
        node.ParentElement ?? (node.Parent is { } parent && _hosts.TryGetValue(parent, out var template) ? template : null);
}
