namespace DocLensMcp.Ingestion;

/// <summary>
/// Documents are files under a root directory. Ids are forward-slash relative paths and the signal is
/// the file's modification time and size, so a listing walks the directory and opens nothing. What
/// counts as a document is the user's choice (<c>DOCLENS_INCLUDE</c> / <c>DOCLENS_EXCLUDE</c>), and
/// nothing is skipped for its directory's name; the extension decides only the content type a file is
/// offered as, and an unknown one is offered as <c>application/octet-stream</c> so the pipeline says
/// it is unreadable rather than skipping it in silence.
/// </summary>
internal sealed class FileSystemConnector : ISourceConnector
{
    private readonly ConnectorSettings _settings;
    private readonly FileSystemWalk _walk;

    public string Root { get; }

    public string Name => "filesystem";

    public FileSystemConnector(string root, ConnectorSettings settings)
    {
        Root = Path.GetFullPath(root);
        _settings = settings;
        _walk = new FileSystemWalk(Root, settings);
    }

    /// <summary>Nothing is held open; the walk reads metadata and the fetch closes what it opened.</summary>
    public void Dispose() { }

    /// <summary>
    /// One walk and everything it says about itself: what it skipped, whether a directory refused to be
    /// enumerated, how many files the exclude globs took out. The walk is made for this listing and
    /// dropped with it, so nothing of one listing carries into the next.
    /// </summary>
    public Task<SourceListing> ListAsync(CancellationToken cancellationToken)
    {
        var walk = new FileSystemWalk(Root, _settings);
        var result = new List<SourceItem>();
        foreach (var file in walk.Enumerate(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            result.Add(new SourceItem(walk.ToSourceId(file.Path), Signal(file.Version),
                ContentTypeOf(file.Path), file.Path));
        }
        result.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
        return Task.FromResult(new SourceListing(result, walk.Warnings.ToList(), walk.Incomplete, walk.Excluded) { LeftOut = walk.LeftOut });
    }

    /// <summary>
    /// A file's version without reading it: when it was last written and how
    /// long it is. Two edits inside one filesystem timestamp tick that keep the
    /// length are the known blind spot, and <c>load_corpus</c> with <c>force</c> is the way past it.
    /// </summary>
    public static string Signal(FileInfo file) =>
        $"mtime:{file.LastWriteTimeUtc.Ticks};size:{file.Length}";

    /// <summary>
    /// How many times a file that changed while it was read is read again before the fetch gives up on it for this
    /// sync. A save replaces a file in a moment, so a second read almost always finds it settled.
    /// </summary>
    public const int Rereads = 3;

    /// <summary>
    /// Reads one source as the bytes the file holds: a file declares no encoding, so what its bytes mean
    /// as text is the format's to say. The id is resolved through <see cref="ToPath"/> alone, so the
    /// containment check runs here too, since an id can arrive straight from a tool argument.
    /// DOCLENS_MAX_FILE_BYTES is checked again against what the read finds: a file that grew past it
    /// since it was listed fails its read, which reads no further than the cap.
    /// The version is taken before the read and again after it, from the file a link leads to, as the listing takes
    /// it. The bytes are returned with that version only when the two agree and the read found as many bytes as the
    /// file holds, so a save that lands during the read is never stored under the version it made. A file that changed
    /// while it was read is read again, up to <see cref="Rereads"/> times, and then fails its read, which the next sync
    /// tries again. The file is opened sharing read, write and delete, so an editor that saves it while it is read, in
    /// place or by replacing it, is not refused.
    /// </summary>
    public async Task<DocumentPayload> FetchAsync(string id, CancellationToken cancellationToken)
    {
        var path = ToPath(id);
        if (!File.Exists(path))
            throw new FileNotFoundException($"Source not found: {id}", path);
        for (var read = 0; ; read++)
        {
            var before = FileSystemWalk.VersionOf(path);
            var signal = Signal(before);
            var bytes = await ReadAtMostAsync(path, _settings.MaxFileBytes, cancellationToken)
                        ?? throw new IOException($"{id} is more than {_settings.MaxFileBytes} bytes (DOCLENS_MAX_FILE_BYTES); it was not read past it");
            if (bytes.Length == before.Length && Signal(FileSystemWalk.VersionOf(path)) == signal)
            {
                return new DocumentPayload(id, signal, ContentTypeOf(path), bytes,
                    Uri: path, SignalTime: new DateTimeOffset(before.LastWriteTimeUtc, TimeSpan.Zero));
            }
            if (read == Rereads)
                throw new IOException($"{id} changed while it was read, {Rereads + 1} times in a row; it is read again on the next sync");
        }
    }

    /// <summary>A file's bytes when it holds at most <paramref name="cap"/> of them, or null when it holds more, found without reading past the cap.</summary>
    private static async Task<byte[]?> ReadAtMostAsync(string path, long cap, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 4096, useAsync: true);
        if (stream.Length > cap)
            return null;
        using var held = new MemoryStream((int)Math.Min(stream.Length, Array.MaxLength));
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            held.Write(chunk, 0, read);
            // A file that grew while it was read is as long as what the read found.
            if (held.Length > cap)
                return null;
        }
        return held.ToArray();
    }

    public string ToSourceId(string fullPath) => _walk.ToSourceId(fullPath);

    /// <summary>
    /// The absolute path a source id names, and the boundary that makes an id safe to hand to the file
    /// system. An id written as a full path names that path on every OS, where folding its leading / away
    /// would read <c>/etc/passwd</c> as a file of the corpus; <c>Path.Combine</c> also answers a rooted
    /// second argument with that argument alone. The resolved path is therefore checked against the corpus root.
    /// </summary>
    public string ToPath(string sourceId)
    {
        var trimmed = sourceId.Trim();
        var full = Path.GetFullPath(Path.IsPathFullyQualified(trimmed)
            ? trimmed
            : Path.Combine(Root, SourceKey.NormalizeSourceId(sourceId)));
        if (!_walk.IsInsideRoot(full))
            throw new ArgumentException($"A source id must resolve inside the corpus root: '{sourceId}' resolves to {full}");
        return full;
    }

    private static string ContentTypeOf(string path) => DocumentExtensions.ContentTypeOf(path);
}

/// <summary>Every corpus path that is a directory on this machine.</summary>
internal sealed class FileSystemConnectorFactory : IConnectorFactory
{
    public string Scheme => "file";

    public string Describes => "a directory";

    public bool CanHandle(SourceSpec spec) => string.Equals(spec.Scheme, "file", StringComparison.Ordinal);

    public ISourceConnector Create(SourceSpec spec, ConnectorSettings settings) =>
        new FileSystemConnector(spec.Location, settings);
}
