namespace DocLensMcp.Ingestion;

/// <summary>
/// Which exceptions mean "the source could not be read", and only those: file and network I/O, a
/// permission the process lacks, a request that timed out on its own clock, a bounded pattern that
/// gave up on the source's text, and a <see cref="DocumentParseException"/>. Anything else is a defect
/// in doclens and is never blamed on a document. It also writes and reads back what a failed source
/// stores about why; that text is shown to whoever gets the document, so the corpus's absolute paths
/// are reduced to source ids and relative paths, and URL userinfo and secret query values are
/// redacted, before it is written.
/// </summary>
internal static class SourceFailure
{
    /// <summary>What a failure is called when the source could not be fetched.</summary>
    public const string ReadStage = "read";

    /// <summary>What a failure is called when the source was fetched and could not be parsed.</summary>
    public const string ParseStage = "parse";

    private const int MaxLength = 500;

    public static bool IsSourceProblem(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or HttpRequestException or TaskCanceledException
            or System.Text.RegularExpressions.RegexMatchTimeoutException or DocumentParseException;

    /// <summary>
    /// What a source that could not be read stores about why: the exception's type and message, or
    /// "could not be parsed: " and the type and message of what the parser threw.
    /// <paramref name="location"/> is where the connector found the source (a file's absolute path)
    /// and <paramref name="corpusPath"/> the corpus it belongs to.
    /// </summary>
    public static string Describe(Exception ex, string sourceId, string? location, string corpusPath)
    {
        var text = ex is DocumentParseException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}";
        text = LogText.Redact(Reduce(text, sourceId, location, corpusPath));
        return text.Length <= MaxLength ? text : text[..MaxLength] + "…";
    }

    /// <summary>A stored failure read back as the stage it happened at, the exception's type and its message.</summary>
    public static (string Stage, string Exception, string Message) Read(string stored)
    {
        var parse = stored.StartsWith(DocumentParseException.Prefix, StringComparison.Ordinal);
        var rest = parse ? stored[DocumentParseException.Prefix.Length..] : stored;
        var stage = parse ? ParseStage : ReadStage;
        var colon = rest.IndexOf(": ", StringComparison.Ordinal);
        return colon <= 0 ? (stage, "", rest) : (stage, rest[..colon], rest[(colon + 2)..]);
    }

    /// <summary>
    /// The source's own location becomes its id; anything else under a local
    /// corpus root becomes a path relative to it. A corpus path that is a URL
    /// is touched only by the redaction.
    /// </summary>
    private static string Reduce(string text, string sourceId, string? location, string corpusPath)
    {
        if (!string.IsNullOrEmpty(location) && Path.IsPathRooted(location))
        {
            foreach (var spelling in Spellings(location))
                text = text.Replace(spelling, sourceId, StringComparison.OrdinalIgnoreCase);
        }
        if (corpusPath.Contains("://", StringComparison.Ordinal) || !Path.IsPathRooted(corpusPath))
            return text;
        foreach (var root in Spellings(corpusPath.TrimEnd('/', '\\')))
        {
            text = text.Replace(root + "\\", "", StringComparison.OrdinalIgnoreCase)
                .Replace(root + "/", "", StringComparison.OrdinalIgnoreCase)
                .Replace(root, ".", StringComparison.OrdinalIgnoreCase);
        }
        return text;
    }

    /// <summary>A path as the operating system wrote it and with forward slashes, the two ways a message spells one.</summary>
    private static IEnumerable<string> Spellings(string path) =>
        new[] { path, path.Replace('\\', '/') }.Distinct(StringComparer.Ordinal);
}
