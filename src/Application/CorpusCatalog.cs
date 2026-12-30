using DocLensMcp.Contracts;
using DocLensMcp.Ingestion;

namespace DocLensMcp.Application;

/// <summary>
/// Loads corpora: has one opened (<see cref="CorpusOpener"/>), publishes it, synchronizes it and records the server in the
/// corpus's folder (<see cref="ServerGuard"/>). A second load replaces the open corpus only once the new one is open and
/// verified, so a failed load leaves the first open. An index found damaged, by a load or by any call after it, is built
/// again; a corpus opened before its embedding model's file was there is opened again once it is (<see cref="CatchUpAsync"/>).
/// Only this class writes <see cref="CorpusContextHolder"/>; everything else reads through
/// <see cref="ICorpusContextProvider"/>.
/// </summary>
internal sealed class CorpusCatalog : IDisposable
{
    private readonly CorpusContextHolder _holder;
    private readonly CorpusOpener _opener;
    private readonly SyncGate _sync;
    private readonly CorpusTurn _turn;
    private readonly EmbeddingWorker _embeddings;
    private readonly ServerGuard _guard;
    private readonly CorpusStatistics _statistics;
    private readonly TimeProvider _time;
    private readonly DocLensConfig _config;
    private readonly ILog _log;

    public CorpusCatalog(CorpusContextHolder holder, CorpusOpener opener, SyncGate sync, CorpusTurn turn, EmbeddingWorker embeddings,
        ServerGuard guard, CorpusStatistics statistics, TimeProvider time, DocLensConfig config, ILog log)
    {
        _holder = holder;
        _opener = opener;
        _sync = sync;
        _turn = turn;
        _embeddings = embeddings;
        _guard = guard;
        _statistics = statistics;
        _time = time;
        _config = config;
        _log = log;
    }

    /// <summary>
    /// Opens or creates the index for a corpus directory and runs a full synchronization. The index lives
    /// in the corpus's own folder of the data directory, never in the corpus. An index in which the load meets damage is
    /// built again and the load made once more. Returns the load answer, or the error that stopped it.
    /// </summary>
    public async Task<(LoadCorpusResponse? Response, DocLensError? Error)> OpenAsync(string corpusPath, string? corpusId,
        bool force, CallBudget budget)
    {
        var (location, problem) = _opener.Locate(corpusPath, corpusId);
        if (location == null)
            return (null, problem);
        var plan = await _opener.PlanAsync(budget.Token);
        var file = _opener.IndexFile(location, plan);
        var damage = _holder.Current is { } open && open.Index.FilePath == file ? open.Index.Damage : null;
        for (var again = damage != null; ; again = true)
        {
            if (again)
                await LetGoAsync(file);
            var (opened, error) = _opener.Open(location, plan, damage, budget.Token);
            if (opened == null)
            {
                // This server's own connection to a damaged file is one that keeps it from being built again.
                if (!again && error!.Code == ErrorCodes.IndexLocked && _holder.Current?.Index.FilePath == file)
                    continue;
                return (null, error);
            }
            try
            {
                return (await PublishAsync(opened, location, force, budget), null);
            }
            catch (Exception) when (!again && opened.Index.Damage != null)
            {
                damage = opened.Index.Damage;
            }
        }
    }

    /// <summary>
    /// Publishes <paramref name="opened"/>, synchronizes it and closes the corpus it replaces. It is published while it loads
    /// because the sync reads the open corpus; the load holds the corpus turn, so no call and no embedding sees it
    /// half-loaded. On any failure it is closed and the corpus before it is put back exactly as it was.
    /// </summary>
    private async Task<LoadCorpusResponse> PublishAsync(OpenedCorpus opened, CorpusLocation location, bool force, CallBudget budget)
    {
        // The open corpus's embedding stops first: it reads whichever corpus is published.
        await _embeddings.StopAsync();
        var previous = _holder.Current;
        _holder.Open(opened);
        CorpusCounts counts;
        try
        {
            await _sync.VerifyLoadedAsync(force, budget);
            // What the embedding and the answer read of the index is read here too, so damage in it is this load's to mend.
            opened.Vectors.Refresh(opened);
            counts = _statistics.Counts(Scope.Corpus);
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
        _guard.Claim(location.Folder, CorpusLocation.ListingTag(_config));
        return new LoadCorpusResponse(location.CorpusId, CorpusLocation.Slashes(location.CorpusPath), CorpusLocation.Slashes(opened.Index.FilePath),
            opened.Connector.Name, _sync.LastSyncReport, counts);
    }

    /// <summary>
    /// Before a damaged index is built again: closes the open corpus when the index is its own, since there is nothing in it
    /// to go back to, and keeps saying why until one is open.
    /// </summary>
    private async Task LetGoAsync(string file)
    {
        if (_holder.Current is not { } open || open.Index.FilePath != file)
            return;
        await _embeddings.StopAsync();
        Close(open);
        _holder.Close();
        _holder.Failed(new DocLensError
        {
            Message = $"its index {CorpusLocation.Slashes(file)} was found damaged and is not built again yet",
            Hint = LoadAgain
        });
    }

    private const string LoadAgain = "Call load_corpus with the corpus directory to build the index again.";

    /// <summary>Releases what one opened corpus holds: its index connection, its vector cache and its connector.</summary>
    private static void Close(OpenedCorpus corpus)
    {
        corpus.Index.Dispose();
        corpus.Vectors.Dispose();
        corpus.Connector.Dispose();
    }

    /// <summary>Whether the startup load of DOCLENS_CORPUS_PATH is running: every tool call waits for it.</summary>
    public bool LoadingAtStart => _loadingAtStart;

    private volatile bool _loadingAtStart;

    /// <summary>Whether a statement has met damage in the open corpus's index, which <see cref="CatchUpAsync"/> then builds again.</summary>
    public bool IndexDamaged => _holder.Current is { Index.Damage: not null };

    /// <summary>Why no corpus is open and what to do, once a load the server made by itself has failed; null before.</summary>
    public DocLensError? NotLoaded => _holder.Problem;

    /// <summary>
    /// Starts loading DOCLENS_CORPUS_PATH, bounded by <paramref name="cancellationToken"/> and by DOCLENS_LOAD_TIMEOUT_SECONDS,
    /// and returns the load, which completes with the reason the corpus is not open, or null. The load asks for the corpus
    /// turn before this returns, so the server answers everything but a tool call at once, and every tool call waits for the
    /// load within its own budget. On failure the server has no corpus rather than a half-open index, and the reason is
    /// kept for every tool to repeat.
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
            // The turn is held until the reason is kept, so no call reads the corpus while it closes or finds the reason missing.
            using (await turn)
            {
                return await OpenOrCloseAsync(corpusPath, null, budget,
                    $"DOCLENS_CORPUS_PATH is '{QuotedText.Of(LogText.Redact(corpusPath))}': restart the server once this is put right, or call "
                    + "load_corpus with the corpus directory.", cancellationToken);
            }
        }
        finally
        {
            _loadingAtStart = false;
        }
    }

    /// <summary>
    /// A load no agent asked for: opens the corpus, or closes everything and keeps the reason, which is returned, with
    /// <paramref name="whatNext"/> for every tool to repeat. Only the server's own stop, <paramref name="stopping"/>, is raised.
    /// </summary>
    private async Task<string?> OpenOrCloseAsync(string corpusPath, string? corpusId, CallBudget budget, string whatNext,
        CancellationToken stopping)
    {
        DocLensError? problem;
        try
        {
            problem = (await OpenAsync(corpusPath, corpusId, force: false, budget)).Error;
        }
        catch (OperationCanceledException) when (!stopping.IsCancellationRequested)
        {
            problem = new DocLensError
            {
                Message = $"timed out after {budget.Limit.TotalSeconds:0}s (DOCLENS_LOAD_TIMEOUT_SECONDS)",
                Hint = "What the load has read is kept, and the next one goes on from there."
            };
        }
        catch (VerificationFailedException ex)
        {
            problem = new DocLensError
            {
                Message = ex.Message,
                Hint = SourceFailure.IsSourceProblem(ex.InnerException ?? ex) ? "The account the server runs as must be able to read the folder." : null
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            problem = new DocLensError { Message = $"{ex.GetType().Name}: {ex.Message}" };
        }
        if (problem != null)
        {
            Dispose();
            _holder.Failed(problem with { Hint = problem.Hint == null ? whatNext : $"{problem.Hint} {whatNext}" });
        }
        return problem?.Message;
    }

    /// <summary>
    /// Before a call that verifies the corpus: opens the corpus again as a load does, within the call's budget, when it has to
    /// be. One has to be whose index was found damaged since it was opened, by a call or by the embedding: its index is built
    /// again. So does one opened while its embedding model's file was not on disk whole, once the file is there at its own
    /// size: its pieces are cut by the model's tokens, in that cut's own index, and embedded. A model that then fails its
    /// SHA-256 or does not load leaves the corpus opened as a load leaves it, saying why; and in manual sync mode, where only
    /// load_corpus reads the sources, no corpus is opened again for a model. The first look reads the model's report alone, so
    /// a call that finds nothing to do takes no turn.
    /// </summary>
    public async Task CatchUpAsync(CallBudget budget)
    {
        if (!IndexDamaged && !ModelArrived)
            return;
        using (await _turn.TakeAsync(budget.Token))
        {
            var open = _holder.Current;
            if (IndexDamaged)
            {
                await OpenOrCloseAsync(open!.CorpusPath, open.CorpusId, budget, LoadAgain, CancellationToken.None);
            }
            else if (ModelArrived)
            {
                var model = open!.Plan.Awaited!.Name;
                _log.Info($"models: {model} is on disk now; the corpus is opened again to cut and embed its pieces with it");
                if ((await OpenAsync(open.CorpusPath, open.CorpusId, force: false, budget)).Error is { } error)
                    _log.Warn($"models: the corpus was not opened again with {model}: {LogText.Clip(error.Message)}");
            }
        }
    }

    private bool ModelArrived => _config.Sync != SyncMode.Manual && _holder.Current is { Plan.ModelArrived: true };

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
