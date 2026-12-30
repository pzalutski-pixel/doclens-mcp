using Microsoft.Data.Sqlite;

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

    private CorpusIndex(CorpusStore store, IndexLock held, string? rebuiltBecause = null)
    {
        _store = store;
        _lock = held;
        RebuiltBecause = rebuiltBecause;
        Sources = new SourceRepository(store);
        Meta = new MetaRepository(store);
        Units = new UnitRepository(store, Meta);
        Embeddings = new EmbeddingRepository(store);
        Erasure = new TextErasure(store);
    }

    /// <summary>
    /// Opens the index at <paramref name="filePath"/>, which holds what <paramref name="identity"/> says, and builds it again
    /// when the file is damaged, now or as <paramref name="known"/> says it was found to be, or is no such index. It takes
    /// the lock beside it first, so a sweep starting meanwhile finds it in use, waiting on <paramref name="time"/> for a
    /// server that holds a lock alone. A file that cannot be emptied, as when a server that still reads it keeps it, is left as
    /// it is and refused with <see cref="UnusableFileException"/>.
    /// </summary>
    public static CorpusIndex Open(string filePath, string identity, IndexDamage? known, TimeProvider time, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var held = IndexLock.Keep(filePath, time, cancellationToken);
        try
        {
            try
            {
                return new(CorpusStore.Open(filePath, identity, known), held);
            }
            catch (UnusableFileException)
            {
                return Anew(filePath, identity, known, held, time, cancellationToken);
            }
        }
        catch
        {
            held.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The index of a file that could not be used, built again by one server at a time: a server that waited for another
    /// finds the file whole.
    /// </summary>
    private static CorpusIndex Anew(string filePath, string identity, IndexDamage? known, IndexLock held, TimeProvider time,
        CancellationToken cancellationToken)
    {
        var alone = IndexLock.KeepAnew(filePath, time, cancellationToken);
        try
        {
            return new(CorpusStore.Open(filePath, identity, known), held);
        }
        catch (UnusableFileException why)
        {
            try
            {
                return new(CorpusStore.Open(filePath, identity, anew: true), held, why.Message);
            }
            catch (SqliteException ex)
            {
                throw new UnusableFileException(why.Message, ex);
            }
        }
        finally
        {
            alone.ReleaseAndDelete();
        }
    }

    /// <summary>The index file.</summary>
    public string FilePath => _store.FilePath;

    /// <summary>Why the file was emptied and built again when it was opened, or null.</summary>
    public string? RebuiltBecause { get; }

    /// <summary>The damage a statement met since the index was opened, or null.</summary>
    public IndexDamage? Damage => _store.Damage;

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
