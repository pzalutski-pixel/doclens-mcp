namespace DocLensMcp.Domain;

/// <summary>
/// The lines of a file's text as doclens counts and cites them, from 1 by their place: CR LF, CR and LF each end a line, the
/// line ending after the last line starts none, and a byte-order mark read as text is not part of the first.
/// </summary>
internal static class FileLines
{
    public static List<string> Of(string text)
    {
        var body = text.TrimStart((char)0xFEFF);
        var lines = new List<string>();
        for (var at = 0; at < body.Length;)
        {
            var end = body.IndexOfAny(['\r', '\n'], at);
            if (end < 0)
            {
                lines.Add(body[at..]);
                break;
            }
            lines.Add(body[at..end]);
            at = end + (body[end] == '\r' && end + 1 < body.Length && body[end + 1] == '\n' ? 2 : 1);
        }
        return lines;
    }
}
