namespace DocLensMcp.Application;

/// <summary>
/// The one turn at the open corpus. Its index is one SQLite connection, which serves one caller at a
/// time, so a tool call holds the turn from its first read to its answer, and the startup load holds it
/// as a load_corpus call does. A load and a sync therefore never interleave with another, and nothing
/// switches or closes the corpus while another holds the turn. Takers get the turn in the order they
/// asked for it.
/// </summary>
internal sealed class CorpusTurn
{
    private readonly object _gate = new();

    /// <summary>Completes when the last taker so far lets the turn go: what the next taker waits for.</summary>
    private Task _free = Task.CompletedTask;

    /// <summary>
    /// Waits for the turn, until <paramref name="cancellationToken"/> ends the wait, and holds it until
    /// the result is disposed. A taker that gives up waiting passes the turn on as soon as it would have had it.
    /// </summary>
    public async Task<IDisposable> TakeAsync(CancellationToken cancellationToken)
    {
        var mine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task before;
        lock (_gate)
            (before, _free) = (_free, mine.Task);
        try
        {
            await before.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            _ = before.ContinueWith(_ => mine.TrySetResult(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw;
        }
        return new Held(mine);
    }

    /// <summary>A turn held: disposing it lets the next taker in, once.</summary>
    private sealed class Held : IDisposable
    {
        private readonly TaskCompletionSource _done;

        public Held(TaskCompletionSource done)
        {
            _done = done;
        }

        public void Dispose() => _done.TrySetResult();
    }
}
