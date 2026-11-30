namespace DocLensMcp.Ingestion.Text;

/// <summary>
/// One <c>&lt;…&gt;</c> the prescan that finds a page's own charset stepped
/// over: what it was called, whether it closed something, and the
/// attributes it carried. Reading one never
/// throws and never runs past the end of the text — a tag the document never
/// closes ends at the end of the document, which is exactly what a tolerant
/// reader does with it.
/// </summary>
internal sealed class HtmlTag
{
    private readonly Dictionary<string, string> _attributes = new(StringComparer.OrdinalIgnoreCase);

    private HtmlTag(string name) => Name = name;

    public string Name { get; private set; } = "";

    public bool End { get; private set; }

    public string? Attribute(string name) => _attributes.GetValueOrDefault(name);

    /// <summary>
    /// Reads whatever begins at <paramref name="start"/> (which is a
    /// <c>&lt;</c>), and says where the scan continues. A comment, a CDATA
    /// section, a doctype or a processing instruction is stepped over and
    /// read as a tag with no name. Null means the <c>&lt;</c> opened nothing:
    /// it is one character of ordinary text.
    /// </summary>
    public static HtmlTag? Read(string html, int start, out int next)
    {
        next = start + 1;
        if (next >= html.Length)
            return null;

        if (html.AsSpan(next).StartsWith("!--", StringComparison.Ordinal))
            return Skipped(html, html.IndexOf("-->", next, StringComparison.Ordinal), 3, out next);
        if (html.AsSpan(next).StartsWith("![CDATA[", StringComparison.Ordinal))
            return Skipped(html, html.IndexOf("]]>", next + "![CDATA[".Length, StringComparison.Ordinal), 3, out next);
        if (html[next] is '!' or '?')
            return Skipped(html, html.IndexOf('>', next), 1, out next);

        var end = html[next] == '/';
        if (end)
            next++;
        if (next >= html.Length || !IsNameStart(html[next]))
        {
            next = start + 1;
            return null;
        }

        var nameStart = next;
        while (next < html.Length && IsNameChar(html[next]))
            next++;
        var tag = new HtmlTag(html[nameStart..next]) { End = end };
        ReadAttributes(html, tag, ref next);
        return tag;
    }

    /// <summary>
    /// A construct stepped over to the end of its <paramref name="width"/>-character close at <paramref name="close"/>.
    /// One the document never closes runs to the end of the text: everything after it is inside it as far as any
    /// reader is concerned, so the scan ends there.
    /// </summary>
    private static HtmlTag Skipped(string html, int close, int width, out int next)
    {
        next = close < 0 ? html.Length : close + width;
        return new HtmlTag("");
    }

    private static void ReadAttributes(string html, HtmlTag tag, ref int i)
    {
        while (i < html.Length && html[i] != '>')
        {
            if (char.IsWhiteSpace(html[i]) || html[i] == '/')
            {
                i++;
                continue;
            }

            var nameStart = i;
            while (i < html.Length && html[i] != '=' && html[i] != '>' && !char.IsWhiteSpace(html[i]))
                i++;
            var name = html[nameStart..i];
            while (i < html.Length && char.IsWhiteSpace(html[i]))
                i++;
            if (i >= html.Length || html[i] != '=')
            {
                tag._attributes.TryAdd(name, "");
                continue;
            }

            i++;
            while (i < html.Length && char.IsWhiteSpace(html[i]))
                i++;
            tag._attributes.TryAdd(name, ReadValue(html, ref i));
        }
        if (i < html.Length)
            i++;
    }

    private static string ReadValue(string html, ref int i)
    {
        if (i < html.Length && (html[i] == '"' || html[i] == '\''))
        {
            var quote = html[i++];
            var from = i;
            while (i < html.Length && html[i] != quote)
                i++;
            var value = html[from..i];
            if (i < html.Length)
                i++;
            return value;
        }
        var start = i;
        while (i < html.Length && html[i] != '>' && !char.IsWhiteSpace(html[i]))
            i++;
        return html[start..i];
    }

    // A colon is a name character: an XML namespace prefix belongs to the name
    // it qualifies, and a scanner that stopped at the colon would read the
    // prefix as the element and the rest as an attribute.
    private static bool IsNameStart(char c) => char.IsLetter(c) || c == '_';

    private static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c is '-' or '_' or ':' or '.';
}
