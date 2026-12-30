namespace DocLensMcp.Configuration;

/// <summary>
/// Which file extensions are documents, and the content type of each. The default include globs (in
/// <c>server.json</c> and the README) and the filesystem connector both use this one list, so they cannot
/// disagree. Any other file an include glob claims is <see cref="Unknown"/>, which the pipeline reports rather than skipping silently.
/// The extensions of documents in formats doclens does not read are listed too, so a corpus that holds some can say so.
/// </summary>
internal static class DocumentExtensions
{
    /// <summary>What a file matched by an include glob is called when its extension names no format.</summary>
    public const string Unknown = "application/octet-stream";

    /// <summary>Extension to standard content type, in the order the defaults are written.</summary>
    public static IReadOnlyList<(string Extension, string ContentType)> Known { get; } = new[]
    {
        (".md", "text/markdown"),
        (".markdown", "text/markdown"),
        (".txt", "text/plain"),
        (".html", "text/html"),
        (".htm", "text/html"),
    };

    /// <summary>
    /// The extensions of files people write documents in that no format reads: other Markdown dialects, other markup, saved
    /// pages, word processing, slides and print. Code, images and data are none: a code repository is full of them.
    /// </summary>
    private static readonly HashSet<string> _unread = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mdx", ".mdown", ".mdwn", ".mkd", ".mkdn", ".qmd", ".rmd",
        ".adoc", ".asciidoc", ".mediawiki", ".org", ".pod", ".rdoc", ".rst", ".tex", ".textile", ".wiki",
        ".mht", ".mhtml", ".xhtml",
        ".doc", ".docx", ".epub", ".odp", ".odt", ".pages", ".pdf", ".ppt", ".pptx", ".rtf"
    };

    /// <summary>Whether a file is a document of a type no format reads, by its extension.</summary>
    public static bool IsUnread(string path) => _unread.Contains(Path.GetExtension(path));

    /// <summary>The include glob that claims one extension: <c>.md</c> becomes <c>**/*.md</c>.</summary>
    public static string GlobFor(string extension) => "**/*" + extension;

    /// <summary>
    /// The content type an extension names, or <see cref="Unknown"/>. Case is ignored, as in the globs, so a
    /// corpus holds the same documents on Windows and on Linux.
    /// </summary>
    public static string ContentTypeOf(string path)
    {
        var extension = Path.GetExtension(path);
        foreach (var (known, contentType) in Known)
        {
            if (string.Equals(known, extension, StringComparison.OrdinalIgnoreCase))
                return contentType;
        }
        return Unknown;
    }
}
