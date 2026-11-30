namespace DocLensMcp.Configuration;

/// <summary>
/// Which file extensions are documents, and the content type of each. The default include globs (in
/// <c>server.json</c> and the README) and the filesystem connector both use this one list, so they cannot
/// disagree. Any other file an include glob claims is <see cref="Unknown"/>, which the pipeline reports rather than skipping silently.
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
