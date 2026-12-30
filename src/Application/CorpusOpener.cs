using DocLensMcp.Contracts;
using DocLensMcp.Ingestion;
using DocLensMcp.Providers;
using DocLensMcp.Storage;
using Microsoft.Data.Sqlite;

namespace DocLensMcp.Application;

/// <summary>
/// Makes an <see cref="OpenedCorpus"/> of a corpus's location, or the error that says what is in the way: its connector, its
/// index for this build, cut and settings, built again when the file cannot be used, its ingestion pipeline and its vectors.
/// It publishes nothing and reads no document; <see cref="CorpusCatalog"/> does both.
/// </summary>
internal sealed class CorpusOpener
{
    private readonly ProviderSet _providers;
    private readonly Func<string, ISourceConnector> _connectorFactory;
    private readonly string _whatACorpusPathMayBe;
    private readonly FormatRegistry _formats;
    private readonly TimeProvider _time;
    private readonly DocLensConfig _config;
    private readonly ILog _log;

    public CorpusOpener(ProviderSet providers, Func<string, ISourceConnector> connectorFactory, string whatACorpusPathMayBe,
        FormatRegistry formats, TimeProvider time, DocLensConfig config, ILog log)
    {
        _providers = providers;
        _connectorFactory = connectorFactory;
        _whatACorpusPathMayBe = whatACorpusPathMayBe;
        _formats = formats;
        _time = time;
        _config = config;
        _log = log;
    }

    /// <summary>
    /// Where the corpus <paramref name="corpusPath"/> names lies, its folder in the data directory named by
    /// <paramref name="corpusId"/> when given.
    /// </summary>
    public (CorpusLocation? Location, DocLensError? Error) Locate(string corpusPath, string? corpusId)
    {
        if (string.IsNullOrWhiteSpace(corpusPath))
            return (null, Problem(ErrorCodes.InvalidParameter, "corpusPath must not be empty"));
        var (location, error) = CorpusLocation.Resolve(corpusPath, corpusId, _config.DataDir);
        return (location, error == null ? null : error with { Hint = error.Hint ?? _whatACorpusPathMayBe });
    }

    /// <summary>What a load cuts and embeds with; a local model is loaded here, since its tokenizer sizes the pieces the sync cuts.</summary>
    public Task<EmbeddingPlan> PlanAsync(CancellationToken cancellationToken) =>
        EmbeddingPlan.ForLoadAsync(_providers, _config, cancellationToken);

    /// <summary>The index file of the corpus at <paramref name="location"/> under <paramref name="plan"/>.</summary>
    public string IndexFile(CorpusLocation location, EmbeddingPlan plan) =>
        Path.Combine(location.Folder, location.Index(_config, plan.Sizing.Cut).FileName);

    /// <summary>
    /// Opens the corpus at <paramref name="location"/> to cut and embed as <paramref name="plan"/> says. An index that is
    /// damaged, now or as <paramref name="known"/> says it was found to be, is built again, and one warning names it. If
    /// opening fails, the connector is disposed too, since nothing else holds it yet.
    /// </summary>
    public (OpenedCorpus? Corpus, DocLensError? Error) Open(CorpusLocation location, EmbeddingPlan plan, IndexDamage? known,
        CancellationToken cancellationToken)
    {
        ISourceConnector connector;
        try
        {
            connector = _connectorFactory(location.CorpusPath);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // No connector reads the path, as for a URL: the argument is what cannot be used.
            return (null, Problem(ErrorCodes.InvalidParameter, ex.Message, _whatACorpusPathMayBe));
        }
        var identity = location.Index(_config, plan.Sizing.Cut);
        var file = Path.Combine(location.Folder, identity.FileName);
        TidyFolder(location, identity.FileName);
        CorpusIndex? index = null;
        try
        {
            index = CorpusIndex.Open(file, identity.Stamp, known, _time, cancellationToken);
            // The index is a cache, rebuilt and never repaired; one line says so, and why.
            if (index.RebuiltBecause is { } why)
                _log.Warn($"index: {CorpusLocation.Slashes(file)} cannot be used and is built again from the documents: {why}");
            return (new OpenedCorpus(index, Vectors(location, plan), plan, connector, location, _config.AbsolutePaths,
                context => new IngestionPipeline(connector, _formats, context, plan.Sizing, _time.GetUtcNow, _log)), null);
        }
        catch (Exception ex)
        {
            index?.Dispose();
            connector.Dispose();
            if (Unopened(CorpusLocation.Slashes(file), ex) is { } problem)
                return (null, problem);
            throw;
        }
    }

    /// <summary>What to tell of an index file that did not open, or null when the failure is not the file's.</summary>
    private static DocLensError? Unopened(string file, Exception ex) => ex switch
    {
        IndexLockHeldException held => Problem(ErrorCodes.IndexLocked,
            $"The index {file} could not be opened: its lock {CorpusLocation.Slashes(held.LockFile)} is held by another doclens process, sweeping the "
            + $"corpus's data folder or building the index again, and was not let go within {IndexLock.Patience.TotalSeconds:0} seconds",
            "Load the corpus again: a lock is held only for a moment."),
        UnusableFileException { InnerException: SqliteException { SqliteErrorCode: SqliteBusy } } => Problem(ErrorCodes.IndexLocked,
            $"The index {file} is damaged ({ex.Message}), and another doclens server that still reads it keeps it from being built again",
            "Stop the other doclens servers of this corpus, then load it again."),
        UnusableFileException => Problem(ErrorCodes.InternalError,
            $"The index {file} is damaged ({ex.Message}) and could not be built again: {ex.InnerException?.Message}", DataFolderHint),
        SqliteException => Problem(ErrorCodes.InternalError, $"The index {file} could not be opened: {ex.Message}", DataFolderHint),
        _ => null
    };

    /// <summary>SQLite's result code for a file another connection keeps.</summary>
    private const int SqliteBusy = 5;

    private const string DataFolderHint =
        "Stop any other doclens server of this corpus and load it again. If that does not help, delete the file, or set DOCLENS_DATA_DIR to a "
        + "folder doclens can write, whose path is short: the index is built again from the documents.";

    /// <summary>
    /// Before the corpus's index and vectors open: sweeps the corpus's folder and no other, logging one line for each
    /// file deleted. A folder that cannot be listed is left alone; the open reports what it then cannot use.
    /// </summary>
    private void TidyFolder(CorpusLocation location, string index)
    {
        try
        {
            foreach (var swept in CorpusFolderSweep.Sweep(location.Folder, index, _providers.Embedder?.Identity, _time.GetUtcNow()))
                _log.Info($"data folder: {CorpusLocation.Slashes(swept.Path)} is {swept.What} and was not written for 14 days; it is deleted");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warn($"data folder: {CorpusLocation.Slashes(location.Folder)} could not be swept ({ex.GetType().Name}: {LogText.Clip(ex.Message)})");
        }
    }

    /// <summary>The vectors a corpus's pieces get under <paramref name="plan"/>: none, saying why, or its profile's, cached in its folder.</summary>
    private CorpusVectors Vectors(CorpusLocation location, EmbeddingPlan plan)
    {
        if (plan.Embedder is not { } embedder)
            return new CorpusVectors(plan.Unavailable, _time);
        var file = DataDirectory.VectorCacheFile(location.DataDir, location.CorpusId, embedder.Identity);
        var cache = new VectorCache(file, embedder.Identity, problem => _log.Warn($"vectors: {CorpusLocation.Slashes(file)} {problem}"));
        return new CorpusVectors(cache, embedder.Identity, embedder.Report().Dimensions, _time);
    }

    private static DocLensError Problem(string code, string message, string? hint = null) =>
        new() { Code = code, Message = message, Hint = hint };
}
