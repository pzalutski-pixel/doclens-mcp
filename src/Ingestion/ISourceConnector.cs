namespace DocLensMcp.Ingestion;

/// <summary>
/// A source's identity and a cheap signal of its version, with no content and
/// no read. The signal is whatever the source can answer without handing over
/// the document — a file's modification time and size — so listing a corpus
/// costs one directory walk, never a read of every document.
/// </summary>
internal readonly record struct SourceItem(string Id, string Signal, string ContentType, string? Uri);

/// <summary>
/// What one listing found and says about itself, as one value the sync records: the sources; what it
/// refused to enumerate, one line each, stated by every answer since no source exists to carry them;
/// whether it could not see everything, in which case a missing source may be missing only because
/// the listing is short, so nothing may be removed on its strength; and how many entries the exclude
/// globs took out, a count because it is routinely thousands.
/// </summary>
internal sealed record SourceListing(
    IReadOnlyList<SourceItem> Items,
    IReadOnlyList<string> Warnings,
    bool Incomplete,
    int Excluded)
{
    /// <summary>
    /// The files left out because no include glob claims them, counted by extension, the most common first: all of them when
    /// the listing found no source, else those of a document type no format reads.
    /// </summary>
    public IReadOnlyList<(string Extension, int Files)> LeftOut { get; init; } = Array.Empty<(string, int)>();

    /// <summary>A listing that saw everything and refused nothing.</summary>
    public static SourceListing Of(IReadOnlyList<SourceItem> items) => new(items, Array.Empty<string>(), false, 0);
}

/// <summary>
/// One source, fetched: its bytes and their standard content type. Turning the bytes into text is the
/// format's (<see cref="IDocumentFormat.Decode"/>). <see cref="SignalTime"/> is when the source says this
/// version was made (a file's last write).
/// </summary>
internal sealed record DocumentPayload(
    string Id,
    string Signal,
    string ContentType,
    ReadOnlyMemory<byte> Content,
    string? Uri,
    DateTimeOffset? SignalTime = null);

/// <summary>
/// The connector contract: list cheaply, fetch one document, and let nothing else source-specific
/// leak past it. A listing is a value, not the connector's state: what it refused, whether it is
/// short and what was excluded travel with it for the sync to record.
/// </summary>
internal interface ISourceConnector : IDisposable
{
    /// <summary>What this connector is called in an answer: "filesystem".</summary>
    string Name { get; }

    Task<SourceListing> ListAsync(CancellationToken cancellationToken);

    Task<DocumentPayload> FetchAsync(string id, CancellationToken cancellationToken);
}
