namespace DocLensMcp.Ingestion;

/// <summary>
/// What a corpus path turned out to be: a scheme that selects a connector, the
/// location that connector is given, and the text the caller actually wrote,
/// which is what an error message has to quote back.
/// </summary>
internal sealed record SourceSpec(string Scheme, string Location, string Original);

/// <summary>
/// Reads <c>DOCLENS_CORPUS_PATH</c> (or the <c>load_corpus</c> argument) into a
/// <see cref="SourceSpec"/>. The rule is the scheme and nothing else: an
/// <c>http</c> or <c>https</c> URL is a URL, read only by a connector that
/// claims it; anything else is a path on this machine; and a URL in any other
/// scheme is refused by name rather than treated as a directory called "ftp:".
/// </summary>
internal static class SourceSpecParser
{
    public static SourceSpec Parse(string corpusPath)
    {
        var trimmed = corpusPath.Trim();
        if (trimmed.Length == 0)
            throw new ArgumentException("A corpus path must not be empty", nameof(corpusPath));

        // A string that says it is an http(s) URL is one, whether or not it parses. Falling back to a
        // directory would put a malformed URL, and any credential in it, into an error message and the
        // log; Uri's own refusal names no URL.
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            var url = new Uri(trimmed);
            return new SourceSpec(url.Scheme, trimmed, corpusPath);
        }

        // A path parses as an absolute URI of this scheme too, so the scheme is read from the text itself.
        if (trimmed.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"A corpus path must be a directory written as a path, not a 'file' URL: {LogText.Redact(corpusPath)}.");

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && uri.Scheme is not "file")
        {
            if (uri.Scheme is "http" or "https")
                return new SourceSpec(uri.Scheme, trimmed, corpusPath);
            // A single-letter scheme is a Windows drive, not a URL: "C:/docs" parses as an absolute
            // Uri whose scheme is "c". The refused path is quoted without the credential it may carry.
            if (uri.Scheme.Length > 1)
                throw new ArgumentException($"A corpus path must be a directory, not a '{uri.Scheme}' URL: {LogText.Redact(corpusPath)}.");
        }

        return new SourceSpec("file", Path.GetFullPath(trimmed), corpusPath);
    }
}
