using DocLensMcp.Contracts;
using DocLensMcp.Ingestion;
using DocLensMcp.Providers;
using DocLensMcp.Storage;

namespace DocLensMcp.Application;

/// <summary>
/// Opens corpora: resolves the location, builds the connector, opens the index with its ingestion
/// pipeline and its vectors, publishes it, and records the server in the corpus's folder (<see cref="ServerGuard"/>).
/// A second load replaces the open corpus only once the new one is open and verified, so a failed load leaves
/// the first open; a corpus opened before its embedding model's file was there is opened again once it is
/// (<see cref="CatchUpAsync"/>). Only this class writes <see cref="CorpusContextHolder"/>; everything else reads through
/// <see cref="ICorpusContextProvider"/>.
/// </summary>
internal sealed class CorpusCatalog : IDisposable
{
    private readonly CorpusContextHolder _holder;
    private readonly SyncGate _sync;
    private readonly CorpusTurn _turn;
    private readonly EmbeddingWorker _embeddings;
    private readonly ProviderSet _providers;
    private readonly ServerGuard _guard;
    private readonly Func<string, ISourceConnector> _connectorFactory;
    private readonly string _whatACorpusPathMayBe;
    private readonly FormatRegistry _formats;
    private readonly CorpusStatistics _statistics;
    private readonly IndexMetaStamp _stamp;
    private readonly TimeProvider _time;
    private readonly DocLensConfig _config;
    private readonly ILog _log;

    public CorpusCatalog(CorpusContextHolder holder, SyncGate sync, CorpusTurn turn, EmbeddingWorker embeddings, ProviderSet providers,
        ServerGuard guard, Func<string, ISourceConnector> connectorFactory, string whatACorpusPathMayBe, FormatRegistry formats, CorpusStatistics statistics,
        IndexMetaStamp stamp, TimeProvider time, DocLensConfig config, ILog log)
    {
        _holder = holder;
        _sync = sync;
        _turn = turn;
        _embeddings = embeddings;
        _providers = providers;
        _guard = guard;
        _connectorFactory = connectorFactory;
        _whatACorpusPathMayBe = whatACorpusPathMayBe;
        _formats = formats;
        _statistics = statistics;
        _stamp = stamp;
        _time = time;
        _config = config;
        _log = log;
    }

    /// <summary>
    /// Opens or creates the index for a corpus directory and runs a full synchronization. The index lives
    /// in the corpus's own folder of the data directory, never in the corpus. Returns the load answer, or
    /// the error that stopped it.
    /// </summary>
    public async Task<(LoadCorpusResponse? Response, DocLensError? Error)> OpenAsync(string corpusPath, string? corpusId,
        bool force, CallBudget budget)
    {
        if (string.IsNullOrWhiteSpace(corpusPath))
            return (null, Problem(ErrorCodes.InvalidParameter, "corpusPath must not be empty"));
        var (location, locationError) = CorpusLocation.Resolve(corpusPath, corpusId, _config.DataDir);
        if (locationError != null)
            return (null, locationError with { Hint = locationError.Hint ?? _whatACorpusPathMayBe });
        // Resolve answers with exactly one of the two: no error means a location.
        var (full, id, _, _) = location!;
        // A local model is loaded here: its tokenizer sizes the pieces the sync cuts, and each cut has its own index.
        var plan = await EmbeddingPlan.ForLoadAsync(_providers, _config, budget.Token);
        var file = location!.IndexFile(_config.Build, plan.Sizing.Cut);

        ISourceConnector connector;
        try
        {
            connector = _connectorFactory(full);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // No connector reads the path, as for a URL: the argument is what cannot be used.
            return (null, Problem(ErrorCodes.InvalidParameter, ex.Message, _whatACorpusPathMayBe));
        }

        // The open corpus stays open until this one is whole. The new one is published while it loads
        // because the load's own steps (stamping the index's meta, the sync) read the open corpus; the
        // load holds the corpus turn, so no call and no embedding sees it half-loaded. On any failure it is
        // closed and the previous one is put back exactly as it was.
        var previous = _holder.Current;
        TidyFolder(location!, plan);
        OpenedCorpus opened;
        try
        {
            opened = OpenIndex(location!, file, connector, plan, budget.Token);
        }
        catch (IndexLockHeldException ex)
        {
            // Another process's sweep of the corpus's folder held the index's lock for as long as an open waits.
            return (null, Problem(ErrorCodes.IndexLocked,
                $"The index {CorpusLocation.Slashes(file)} could not be opened: its lock {CorpusLocation.Slashes(ex.LockFile)} is held by another "
                + $"doclens process sweeping the corpus's data folder, and was not let go within {IndexLock.Patience.TotalSeconds:0} seconds",
                "Load the corpus again: a sweep holds an index's lock only while it decides whether to delete the index."));
        }
        // The open corpus's embedding stops first: it reads whichever corpus is published.
        await _embeddings.StopAsync();
        _holder.Open(opened);
        try
        {
            _stamp.Stamp();
            await _sync.VerifyLoadedAsync(force, budget);
        }
        catch
        {
            Close(opened);
            _holder.Restore(previous);
            _embeddings.Start();
            throw;
        }
        if (previous != null)
            Close(previous);
        _embeddings.Start();
        // The server's record moves to the folder of the corpus it now has open.
        _guard.Claim(location!.Folder);

        return (new LoadCorpusResponse(id, CorpusLocation.Slashes(full), CorpusLocation.Slashes(file), connector.Name,
            _sync.LastSyncReport, _statistics.Counts(Scope.Corpus)), null);
    }

    /// <summary>Releases what one opened corpus holds: its index connection, its vector cache and its connector.</summary>
    private static void Close(OpenedCorpus corpus)
    {
        corpus.Index.Dispose();
        corpus.Vectors.Dispose();
        corpus.Connector.Dispose();
    }

    /// <summary>
    /// Before the corpus's index and vectors open: sweeps the corpus's folder and no other, logging one line for each
    /// file deleted. A folder that cannot be listed is left alone; the open reports what it then cannot use.
    /// </summary>
    private void TidyFolder(CorpusLocation location, EmbeddingPlan plan)
    {
        try
        {
            foreach (var swept in CorpusFolderSweep.Sweep(location.Folder, _config.Build, plan.Sizing.Cut, _providers.Embedder?.Identity,
                         _time.GetUtcNow()))
                _log.Info($"data folder: {CorpusLocation.Slashes(swept.Path)} is {swept.What} and was not written for 14 days; it is deleted");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warn($"data folder: {CorpusLocation.Slashes(location.Folder)} could not be swept ({ex.GetType().Name}: {LogText.Clip(ex.Message)})");
        }
    }

    /// <summary>
    /// Opens the index <paramref name="file"/>, the one for this build and the cut of <paramref name="plan"/>, discarding
    /// and rebuilding it if this build cannot answer from it or its pieces were cut otherwise, with the vectors the plan
    /// makes, kept in the profile's cache beside the index. If opening fails the connector is disposed too, since nothing
    /// else holds it yet. The pipeline is passed as a factory because it is built over the <c>ICorpusContext</c> that the
    /// corpus's own constructor creates.
    /// </summary>
    private OpenedCorpus OpenIndex(CorpusLocation location, string file, ISourceConnector connector, EmbeddingPlan plan,
        CancellationToken cancellationToken)
    {
        var (corpusPath, id, dataDir, local) = location;
        CorpusIndex? index = null;
        try
        {
            index = CorpusIndex.Open(file, _config.Build, plan.Sizing.Cut, _time, cancellationToken);
            // The index is a cache, rebuilt and never repaired; one line says so, and why.
            if (index.RebuiltBecause is { } why)
                _log.Info($"index: {CorpusLocation.Slashes(file)} was discarded and is rebuilt from the sources: {why}");
            return new OpenedCorpus(index, Vectors(plan, dataDir, id), plan, connector, corpusPath, id,
                _config.AbsolutePaths, local, context => new IngestionPipeline(connector, _formats, context, plan.Sizing, _time.GetUtcNow, _log));
        }
        catch
        {
            index?.Dispose();
            connector.Dispose();
            throw;
        }
    }

    /// <summary>The vectors a corpus's pieces get under <paramref name="plan"/>: none, saying why, or its profile's, cached in its folder.</summary>
    private CorpusVectors Vectors(EmbeddingPlan plan, string dataDir, string corpusId)
    {
        if (plan.Embedder is not { } embedder)
            return new CorpusVectors(plan.Unavailable, _time);
        var file = DataDirectory.VectorCacheFile(dataDir, corpusId, embedder.Identity);
        var cache = new VectorCache(file, embedder.Identity, problem => _log.Warn($"vectors: {CorpusLocation.Slashes(file)} {problem}"));
        return new CorpusVectors(cache, embedder.Identity, embedder.Report().Dimensions, _time);
    }

    /// <summary>Whether the startup load of DOCLENS_CORPUS_PATH is running: every tool call waits for it.</summary>
    public bool LoadingAtStart => _loadingAtStart;

    private volatile bool _loadingAtStart;

    /// <summary>
    /// Starts loading DOCLENS_CORPUS_PATH, bounded by <paramref name="cancellationToken"/> and by DOCLENS_LOAD_TIMEOUT_SECONDS,
    /// and returns the load, which completes with the reason the corpus is not open, or null. The load asks for the corpus
    /// turn before this returns, so the server answers everything but a tool call at once, and every tool call waits for the
    /// load within its own budget. On failure the server has no corpus rather than a half-open index, and the reason is
    /// kept for health_check to repeat.
    /// </summary>
    public Task<string?> AutoLoadAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_config.CorpusPath))
            return Task.FromResult<string?>(null);
        _loadingAtStart = true;
        var turn = _turn.TakeAsync(cancellationToken);
        return Task.Run(() => LoadAtStartAsync(_config.CorpusPath, turn, cancellationToken), CancellationToken.None);
    }

    /// <summary>The startup load, once its turn is <paramref name="turn"/>: opened as load_corpus opens a corpus, or failed and closed.</summary>
    private async Task<string?> LoadAtStartAsync(string corpusPath, Task<IDisposable> turn, CancellationToken cancellationToken)
    {
        var bound = TimeSpan.FromSeconds(_config.LoadTimeoutSeconds);
        using var budget = new CallBudget(bound, bound, _time, cancellationToken);
        try
        {
            using (await turn)
            {
                string? problem;
                try
                {
                    problem = (await OpenAsync(corpusPath, null, force: false, budget)).Error?.Message;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    problem = $"timed out after {_config.LoadTimeoutSeconds}s (DOCLENS_LOAD_TIMEOUT_SECONDS)";
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    problem = $"{ex.GetType().Name}: {ex.Message}";
                }
                // Still under the turn, so no call reads the corpus while it closes or finds the reason missing.
                if (problem != null)
                {
                    Dispose();
                    _holder.Failed(problem);
                }
                return problem;
            }
        }
        finally
        {
            _loadingAtStart = false;
        }
    }

    /// <summary>
    /// Before a call that verifies the corpus: when the open corpus was opened while its embedding model's file was not on
    /// disk whole and the file is there now at its own size, opens the corpus again as a load does, within the call's budget, so its pieces
    /// are cut by the model's tokens, in that cut's own index, and embedded. A model that then fails its SHA-256 or does not
    /// load leaves the corpus opened as a load leaves it, saying why. In manual sync mode, where only load_corpus reads the
    /// sources, nothing is opened again. The first look reads the model's report alone, so a call that finds nothing to do
    /// takes no turn.
    /// </summary>
    public async Task CatchUpAsync(CallBudget budget)
    {
        if (_config.Sync == SyncMode.Manual || _holder.Current is not { Plan.ModelArrived: true })
            return;
        using (await _turn.TakeAsync(budget.Token))
        {
            if (_holder.Current is not { Plan: { ModelArrived: true, Awaited: { } model } } open)
                return;
            _log.Info($"models: {model.Name} is on disk now; the corpus is opened again to cut and embed its pieces with it");
            if ((await OpenAsync(open.CorpusPath, open.CorpusId, force: false, budget)).Error is { } error)
                _log.Warn($"models: the corpus was not opened again with {model.Name}: {LogText.Clip(error.Message)}");
        }
    }

    private static DocLensError Problem(string code, string message, string? hint = null) =>
        new() { Code = code, Message = message, Hint = hint };

    /// <summary>
    /// Stops the background embedding, closes the open corpus, if any, and removes the server's record from its folder;
    /// closing twice is harmless. An embedding run that does not stop in time may still write the index, which then stays
    /// open until the process ends.
    /// </summary>
    public void Dispose()
    {
        if (_embeddings.Stop() && _holder.Current != null)
            Close(_holder.Current);
        _holder.Close();
        _guard.Release();
    }
}
