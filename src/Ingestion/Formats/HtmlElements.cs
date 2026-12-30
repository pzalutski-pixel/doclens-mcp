using AngleSharp.Dom;

namespace DocLensMcp.Ingestion;

/// <summary>What <see cref="HtmlBlocks"/> asks of an element by its name, in whatever case, or its class.</summary>
internal static class HtmlElements
{
    private static readonly HashSet<string> _unread = new(StringComparer.OrdinalIgnoreCase) { "script", "style", "noscript", "template" };

    /// <summary>
    /// The elements the HTML standard's style sheet displays as blocks, list items, and tables and their rows; and those it
    /// says nothing of that a page still shows apart from the text around them: a title, and an SVG's text.
    /// </summary>
    private static readonly HashSet<string> _blocks = new(StringComparer.OrdinalIgnoreCase)
    {
        "html", "body", "address", "article", "aside", "blockquote", "center", "details", "dialog", "div", "fieldset", "figcaption",
        "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hgroup", "hr", "legend", "listing", "main", "nav",
        "optgroup", "option", "p", "plaintext", "pre", "search", "section", "summary", "xmp",
        "dir", "menu", "ol", "ul", "li", "dl", "dt", "dd", "table", "caption", "tr",
        "title", "text", "foreignObject"
    };

    /// <summary>Whether its content is no text of the page.</summary>
    public static bool IsUnread(string name) => _unread.Contains(name);

    /// <summary>Whether the text in it stands apart from the text before it and after it.</summary>
    public static bool IsBlock(string name) => _blocks.Contains(name);

    public static bool IsList(string name) => Is(name, "ul") || Is(name, "ol") || Is(name, "menu") || Is(name, "dir");

    public static bool IsCell(string name) => Is(name, "td") || Is(name, "th");

    public static bool IsRowGroup(string name) => Is(name, "thead") || Is(name, "tbody") || Is(name, "tfoot");

    public static bool Is(string name, string html) => name.Equals(html, StringComparison.OrdinalIgnoreCase);

    /// <summary>The level of a heading, 1 to 6, or 0 for any other element.</summary>
    public static int LevelOf(string name) =>
        name.Length == 2 && (name[0] is 'h' or 'H') && name[1] >= '1' && name[1] <= '6'
            ? name[1] - '0'
            : 0;

    /// <summary>The language an element's class names as <c>language-x</c> or <c>lang-x</c>, or null when it names none.</summary>
    public static string? LanguageOf(IElement element)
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
}
