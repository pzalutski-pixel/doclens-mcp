using DocLensMcp.Providers;

namespace DocLensMcp.Application;

/// <summary>
/// Embeds the open corpus's waiting pieces in the background, so no tool call waits for the model. A run starts after a
/// load and after any sync that leaves a piece without a vector, and goes on until none waits: it takes the corpus turn to
/// choose a batch of <see cref="BatchSize"/> texts and lease them, lets it go while the model embeds them on its background
/// context, and takes it again to store them, so a call waiting for the turn has it between batches. A text another
/// process holds a live lease on is left to it and looked for again after <see cref="LeasePoll"/>. A failed batch stays
/// waiting; the run pauses, longer after each failure in a row, up to <see cref="LongestPause"/>, embeds the texts it has
/// not tried yet, then tries the failed ones again, each in a batch at most half the size it failed in, so a text the model
/// cannot embed ends up alone. A corpus switch, a reload and shutdown stop the run through its token; every pause, poll and
/// wait for a stop runs on the one clock. With embeddings off or the model unavailable no run starts.
/// </summary>
internal sealed class EmbeddingWorker
{
    /// <summary>The most texts a batch holds: about half a second of a small model's work on a CPU.</summary>
    public const int BatchSize = 8;

    /// <summary>The pause after a failed batch when the one before it succeeded.</summary>
    public static readonly TimeSpan FirstPause = TimeSpan.FromSeconds(30);

    /// <summary>The longest pause: each failed batch in a row doubles the last, up to this.</summary>
    public static readonly TimeSpan LongestPause = TimeSpan.FromMinutes(10);

    /// <summary>How long a lease lasts: far longer than a batch takes, and the most a crashed process holds its texts up.</summary>
    public static readonly TimeSpan LeaseFor = TimeSpan.FromMinutes(1);

    /// <summary>How long the run waits before looking again at texts only another process's leases hold.</summary>
    public static readonly TimeSpan LeasePoll = TimeSpan.FromSeconds(2);

    /// <summary>How long a stop waits for a run to end before it goes on without it.</summary>
    public static readonly TimeSpan StopGrace = TimeSpan.FromSeconds(10);

    private readonly ICorpusContextProvider _corpus;
    private readonly CorpusTurn _turn;
    private readonly ProviderSet _providers;
    private readonly TimeProvider _time;
    private readonly ILog _log;

    /// <summary>Who this worker's leases name, unique to it, so two servers in one process lease apart too.</summary>
    private readonly string _holder;

    /// <summary>Guards the run, whether it is embedding, and why it last failed, which tool calls read while it runs.</summary>
    private readonly object _gate = new();

    private BackgroundRun? _run;
    private TaskCompletionSource _settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? _failure;

    public EmbeddingWorker(ICorpusContextProvider corpus, CorpusTurn turn, ProviderSet providers, TimeProvider time, ILog log)
    {
        _corpus = corpus;
        _turn = turn;
        _providers = providers;
        _time = time;
        _log = log;
        _holder = Ulid.New("emb", time.GetUtcNow());
        _settled.SetResult();
    }

    /// <summary>
    /// Why pieces wait longer than embedding them takes: the last batch failed and is tried again after a pause, or the
    /// run stopped on an error and the next sync starts another. Null while neither is so.
    /// </summary>
    public string? Failure
    {
        get
        {
            lock (_gate)
                return _failure;
        }
    }

    /// <summary>
    /// Brings the open corpus's vectors up to date with its index, then starts a run unless one is going, no vector is
    /// made for the corpus, or none waits. The caller holds the corpus turn.
    /// </summary>
    public void Start()
    {
        if (_providers.Embedder is not { } embedder || _corpus.Current is not { Vectors.Embeds: true } corpus)
            return;
        corpus.Vectors.Refresh(corpus);
        lock (_gate)
        {
            if (_run != null || corpus.Vectors.WaitingTexts == 0)
                return;
            var run = new BackgroundRun();
            (_run, _settled) = (run, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
            run.Begin(() => RunAsync(run, embedder));
            _log.Info($"embeddings: {corpus.Vectors.WaitingPieces(corpus)} piece(s) wait for vectors; they are made in the background");
        }
    }

    /// <summary>Stops the run, if one is going, and waits for it to end, up to <see cref="StopGrace"/>.</summary>
    public async Task StopAsync()
    {
        if (Detach() is not { } run)
            return;
        try
        {
            await run.Task.WaitAsync(StopGrace, _time);
        }
        catch (TimeoutException)
        {
            Unstopped();
        }
    }

    /// <summary>
    /// Stops the run, as <see cref="StopAsync"/> does, for shutdown, which cannot wait asynchronously. Returns false when
    /// the run had not ended within <see cref="StopGrace"/>; the index must then stay open, since the run may still write it.
    /// </summary>
    public bool Stop()
    {
        if (Detach() is not { } run)
            return true;
        try
        {
            run.Task.WaitAsync(StopGrace, _time).GetAwaiter().GetResult();
            return true;
        }
        catch (TimeoutException)
        {
            Unstopped();
            return false;
        }
    }

    /// <summary>
    /// Completes when no run is embedding: none is going, or the one going is pausing after a failed batch. The eval
    /// waits on it before it measures the first index with its vectors.
    /// </summary>
    public Task SettledAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
            return _settled.Task.WaitAsync(cancellationToken);
    }

    private async Task RunAsync(BackgroundRun run, IEmbedder embedder)
    {
        var token = run.Token;
        // Texts whose batch failed, embedded after the others, and how large a batch may be for each one not yet embedded.
        var skipped = new HashSet<string>(StringComparer.Ordinal);
        var most = new Dictionary<string, int>(StringComparer.Ordinal);
        var pause = TimeSpan.Zero;
        string? ended = null;
        try
        {
            while (true)
            {
                OpenedCorpus corpus;
                EmbeddingBatch batch;
                using (await _turn.TakeAsync(token))
                {
                    token.ThrowIfCancellationRequested();
                    corpus = _corpus.Current ?? throw new OperationCanceledException(token);
                    corpus.Vectors.Refresh(corpus);
                    batch = corpus.Vectors.Choose(corpus, BatchSize, skipped, most, _holder, _time.GetUtcNow() + LeaseFor);
                    if (corpus.Vectors.WaitingTexts == 0)
                    {
                        // Decided under the turn, so a sync that leaves a piece waiting after this starts a new run.
                        Finish(run, null);
                        _log.Info("embeddings: every piece has its vector");
                        return;
                    }
                }
                if (batch.Texts.Count == 0)
                {
                    if (batch.LeasedElsewhere > 0)
                        await Task.Delay(LeasePoll, _time, token);
                    else if (batch.FoundKept == 0)
                        skipped.Clear(); // Only texts whose batch failed are left, and the run paused after it failed.
                    continue;
                }
                float[]?[]? made = null;
                Exception? failed = null;
                try
                {
                    made = await embedder.EmbedDocumentsAsync(batch.Texts.Select(t => t.Text).ToList(), token);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    failed = ex;
                }
                using (await _turn.TakeAsync(token))
                {
                    token.ThrowIfCancellationRequested();
                    if (made != null)
                        corpus.Vectors.Store(corpus, batch, made, _holder);
                    else
                        corpus.Vectors.Release(corpus, batch, _holder);
                }
                if (failed == null)
                {
                    // Nothing holds the pieces up once no failed text is left to try again.
                    pause = TimeSpan.Zero;
                    if (skipped.Count == 0)
                        Said(run, null);
                    continue;
                }
                foreach (var (key, _) in batch.Texts)
                {
                    skipped.Add(key);
                    most[key] = Math.Min(most.GetValueOrDefault(key, BatchSize), Math.Max(1, batch.Texts.Count / 2));
                }
                _log.Warn($"embeddings: a batch of {batch.Texts.Count} failed ({failed.GetType().Name}: {LogText.Clip(failed.Message)})");
                Said(run, $"the embedding model's last batch failed and is tried again in the background: {LogText.Clip(failed.Message)}");
                await PauseAsync(run, pause = Longer(pause), token);
            }
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            // Stopped: a corpus switch, a reload or shutdown. A batch embedded and not stored is embedded again later;
            // its leases lapse on their own.
        }
        catch (Exception ex)
        {
            // Not the model's failure but doclens's own, or the index's: the run ends, and the next sync starts another.
            _log.Error($"embeddings: the background run stopped on an error: {LogText.Redact(ex.ToString())}");
            ended = $"embedding stopped on an error and starts again with the next sync: {ex.GetType().Name}: {LogText.Clip(ex.Message)}";
        }
        finally
        {
            Finish(run, ended);
            run.Dispose();
        }
    }

    /// <summary>The pause after one more failed batch in a row.</summary>
    private static TimeSpan Longer(TimeSpan pause) =>
        pause == TimeSpan.Zero ? FirstPause : pause * 2 < LongestPause ? pause * 2 : LongestPause;

    /// <summary>
    /// Pauses the run on the one clock; while it pauses, it is settled. The pause's timer is made before the run says it is
    /// settled, so whoever waited for that moves the clock past a pause that is already timed.
    /// </summary>
    private async Task PauseAsync(BackgroundRun run, TimeSpan pause, CancellationToken cancellationToken)
    {
        var paused = Task.Delay(pause, _time, cancellationToken);
        lock (_gate)
        {
            if (_run == run)
                _settled.TrySetResult();
        }
        await paused;
        lock (_gate)
        {
            if (_run == run && _settled.Task.IsCompleted)
                _settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>Records why pieces wait longer than embedding them takes, or that nothing holds them up now.</summary>
    private void Said(BackgroundRun run, string? failure)
    {
        lock (_gate)
        {
            if (_run == run)
                _failure = failure;
        }
    }

    /// <summary>Ends <paramref name="run"/> if it is still the one going, with why it ended early, or null.</summary>
    private void Finish(BackgroundRun run, string? failure)
    {
        lock (_gate)
        {
            if (_run != run)
                return;
            (_run, _failure) = (null, failure);
            _settled.TrySetResult();
        }
    }

    /// <summary>Takes the run going, if any, out of the worker and cancels it.</summary>
    private BackgroundRun? Detach()
    {
        BackgroundRun? run;
        lock (_gate)
        {
            (run, _run, _failure) = (_run, null, null);
            _settled.TrySetResult();
        }
        run?.Cancel();
        return run;
    }

    private void Unstopped() =>
        _log.Warn($"embeddings: the background run did not stop within {StopGrace.TotalSeconds:0}s; it ends when its batch does");
}
