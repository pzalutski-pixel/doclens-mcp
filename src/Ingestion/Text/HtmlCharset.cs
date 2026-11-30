using System.Text;

namespace DocLensMcp.Ingestion.Text;

/// <summary>
/// The encoding an HTML page names for itself: a <c>&lt;meta charset&gt;</c>, or a
/// <c>&lt;meta http-equiv="Content-Type"&gt;</c> whose content carries a <c>charset=</c>, found in the
/// page's first <see cref="Prescan"/> bytes as a browser's prescan finds it. The bytes are read one to
/// one as characters for the look, which any encoding name written in ASCII survives. A byte-order mark
/// and the source's declaration both outrank it (that order is <see cref="DocumentText.Decode"/>'s). The
/// label is read as the HTML standard's prescan reads it: a page found by an ASCII scan is not UTF-16,
/// so a UTF-16 label means UTF-8, and x-user-defined means windows-1252; any other label is read through
/// <see cref="EncodingLabels"/>, and one the table does not hold is skipped for the next declaration. A
/// meta with a <c>charset</c> attribute is decided by that attribute alone: one that names no known
/// label is skipped whole, its <c>http-equiv</c> included.
/// </summary>
internal static class HtmlCharset
{
    /// <summary>How far into a page its own charset is looked for, as the HTML standard's prescan looks.</summary>
    public const int Prescan = 1024;

    /// <summary>The charset the page's first meta naming a known label names, or null when none names one.</summary>
    public static string? Named(ReadOnlySpan<byte> bytes)
    {
        var head = Encoding.Latin1.GetString(bytes[..Math.Min(bytes.Length, Prescan)]);
        var at = 0;
        while ((at = head.IndexOf('<', at)) >= 0)
        {
            var tag = HtmlTag.Read(head, at, out at);
            if (tag == null || tag.End || !tag.Name.Equals("meta", StringComparison.OrdinalIgnoreCase))
                continue;
            // A label the table does not hold is skipped for the next declaration, as a browser's prescan does; a charset
            // attribute decides its meta alone, so a meta whose charset names nothing known is skipped whole.
            if (tag.Attribute("charset") is { } charset)
            {
                if (EncodingLabels.Name(charset) != null)
                    return AsThePrescanReadsIt(charset.Trim());
                continue;
            }
            if (tag.Attribute("http-equiv") is { } equiv && equiv.Trim().Equals("content-type", StringComparison.OrdinalIgnoreCase)
                && tag.Attribute("content") is { } content && FromContent(content) is { } named && EncodingLabels.Name(named) != null)
                return AsThePrescanReadsIt(named);
        }
        return null;
    }

    /// <summary>The label a page's meta names, with the two the prescan reads otherwise read as it reads them.</summary>
    private static string AsThePrescanReadsIt(string label) =>
        EncodingLabels.IsUtf16(label) ? "utf-8" : EncodingLabels.IsUserDefined(label) ? "windows-1252" : label;

    /// <summary>The name after <c>charset=</c> in a Content-Type value, up to a quote, a semicolon or a blank.</summary>
    private static string? FromContent(string content)
    {
        var at = content.IndexOf("charset", StringComparison.OrdinalIgnoreCase);
        if (at < 0)
            return null;
        at += "charset".Length;
        while (at < content.Length && content[at] == ' ')
            at++;
        if (at >= content.Length || content[at] != '=')
            return null;
        at++;
        while (at < content.Length && content[at] is ' ' or '"' or '\'')
            at++;
        var end = at;
        while (end < content.Length && content[end] is not (';' or '"' or '\'' or ' '))
            end++;
        return end > at ? content[at..end] : null;
    }
}
