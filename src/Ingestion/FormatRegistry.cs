namespace DocLensMcp.Ingestion;

/// <summary>
/// The formats this build can read, by content type. The registry holds
/// standard types only, the types a connector offers a document as, so nothing
/// here knows where a document came from.
/// </summary>
internal sealed class FormatRegistry
{
    private readonly Dictionary<string, IDocumentFormat> _formats;

    public FormatRegistry(IReadOnlyList<IDocumentFormat> formats)
    {
        _formats = formats.ToDictionary(f => f.ContentType, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The content types this registry can read, in the order they were registered.</summary>
    public IReadOnlyList<string> ContentTypes => _formats.Values.Select(f => f.ContentType).ToList();

    public bool Supports(string contentType) => _formats.ContainsKey(contentType);

    /// <summary>
    /// The format for a content type. The pipeline asks <see cref="Supports"/>
    /// first and states the unsupported type as a warning on the source, so
    /// reaching this with an unknown type is a bug in the pipeline, not a
    /// document doclens cannot read.
    /// </summary>
    public IDocumentFormat For(string contentType) =>
        _formats.TryGetValue(contentType, out var format)
            ? format
            : throw new InvalidOperationException($"No format is registered for content type '{contentType}'");
}
