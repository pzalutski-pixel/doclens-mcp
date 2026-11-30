namespace DocLensMcp.Ingestion;

/// <summary>
/// Plain text: no headings to address sections by, so the document is one
/// section, exactly as a Markdown file with no headings is, and each line of
/// its normalized text is one line of the file. A short first line standing alone as
/// its own paragraph is the document's title — that is what a title looks like
/// in a text file — and anything else has none, so the document is called by its
/// file name, as a Markdown or HTML document with no title of its own is. Plain
/// text holds no code blocks.
/// </summary>
internal sealed class PlainTextFormat : IDocumentFormat
{
    /// <summary>
    /// The most characters a first line may hold and be read as the title. A title is a few words: the lines titles
    /// are held to elsewhere, a page title shown whole or a commit's subject, are 50 to 72 characters, and this is
    /// enough above them for a long title. A text file that does not wrap its lines puts each paragraph on one, and
    /// such a paragraph, a sentence or more of prose, runs past it; that line is text, not a title.
    /// </summary>
    public const int MaxTitleChars = 120;

    public string ContentType => "text/plain";

    public StructuredDocument Parse(string text, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var origins = new List<int>();
        var normalized = TextNormalizer.Normalize(text, origins);
        return new StructuredDocument(TitleOf(normalized), Section.Whole(normalized, 0, normalized.Length), Array.Empty<CodeBlock>(), normalized)
        {
            Lines = SourceLines.OneToOne(new TextLines(normalized), origins)
        };
    }

    /// <summary>
    /// The first line, when the first paragraph is that line and nothing else and it is at most
    /// <see cref="MaxTitleChars"/> long.
    /// </summary>
    private static string? TitleOf(string normalized)
    {
        var feed = normalized.IndexOf('\n', StringComparison.Ordinal);
        var length = feed < 0 ? normalized.Length : feed;
        var alone = feed < 0 || (feed + 1 < normalized.Length && normalized[feed + 1] == '\n');
        return alone && length is > 0 and <= MaxTitleChars ? normalized[..length] : null;
    }
}
