namespace DocLensMcp.Ingestion;

/// <summary>
/// The text a piece is embedded from: its document's title, its heading path and the header of the table it goes on with,
/// each on a line of its own and left out when it has none, then its text. A piece's vector is kept under <see cref="Key"/>,
/// the hash of that text, so a piece moved or restored keeps its vector and a piece whose title, heading, table header or
/// text changed gets a new one. A piece with no text has no key.
/// </summary>
internal static class EmbeddedText
{
    /// <summary>The lines a piece's text is embedded under.</summary>
    public static string Header(string title, string headingPath, string? tableHeader)
    {
        var lines = new[] { title, headingPath, tableHeader }.Where(line => !string.IsNullOrEmpty(line)).ToList();
        return lines.Count == 0 ? "" : string.Join('\n', lines) + "\n";
    }

    public static string Of(string title, string headingPath, string? tableHeader, string text) =>
        Header(title, headingPath, tableHeader) + text;

    /// <summary>The key the piece's vector is kept under; empty for a piece with no text, which is never embedded.</summary>
    public static string Key(string title, string headingPath, string? tableHeader, string text) =>
        text.Length == 0 ? "" : ContentHash.Of(Of(title, headingPath, tableHeader, text));
}
