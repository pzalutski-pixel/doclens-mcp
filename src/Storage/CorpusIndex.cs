namespace DocLensMcp.Storage;

/// <summary>
/// One open corpus index as everything above Storage holds it: a repository per table group, a unit of work and the
/// file. The store stays inside, so nothing outside Storage can run its own statement.
/// </summary>
internal sealed class CorpusIndex : IDisposable
{
    private readonly CorpusStore _store;

    /// <summary>The lock beside the file, held while the index is open, so no sweep deletes it.</summary>
    private readonly IndexLock _lock;

    private CorpusIndex(CorpusStore store, IndexLock held)
    {
        _store = store;
        _lock = held;
        Sources = new SourceRepository(store);
        Meta = new MetaRepository(store);
        Units = new UnitRepository(store, Meta);
        Embeddings = new EmbeddingRepository(store);
        Erasure = new TextErasure(store);
    }

    /// <summary>
    /// Opens the index at <paramref name="filePath"/> for <paramref name="build"/> of doclens, rebuilding one this build
    /// cannot answer from or whose pieces were cut otherwise than <paramref name="cut"/> says. It takes the lock beside it
    /// first, so a sweep starting meanwhile finds it in use, waiting on <paramref name="time"/> for a sweep that holds the
    /// lock alone.
    /// </summary>
    public static CorpusIndex Open(string filePath, string build, string cut, TimeProvider time, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var held = IndexLock.Keep(filePath, time, cancellationToken);
        CorpusStore? store = null;
        try
        {
            store = CorpusStore.Open(filePath, build);
            store.EnsureCut(cut);
            return new(store, held);
        }
        catch
        {
            store?.Dispose();
            held.Dispose();
            throw;
        }
    }

    /// <summary>The index file.</summary>
    public string FilePath => _store.FilePath;

    /// <summary>Why the file was discarded and built again when it was opened, or null.</summary>
    public string? RebuiltBecause => _store.RebuiltBecause;

    /// <summary>
    /// A unit of work over this index. The driver's transaction stays behind
    /// <see cref="CorpusTransaction"/>: nothing outside Storage names it.
    /// </summary>
    public CorpusTransaction BeginImmediate() => new(_store.BeginImmediate());

    public SourceRepository Sources { get; }
    public UnitRepository Units { get; }
    public MetaRepository Meta { get; }

    /// <summary>What the embedding worker reads of the pieces, and the leases it takes on them.</summary>
    public EmbeddingRepository Embeddings { get; }

    /// <summary>What takes deleted text out of the index's files.</summary>
    public TextErasure Erasure { get; }

    public void Dispose()
    {
        _store.Dispose();
        _lock.Dispose();
    }
}
