namespace DocLensMcp.Application;

/// <summary>One run of a background worker: its token, which a stop cancels, and its task. The run disposes it as it ends.</summary>
internal sealed class BackgroundRun : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private Task _task = Task.CompletedTask;

    public BackgroundRun()
    {
        Token = _stop.Token;
    }

    /// <summary>The stop's token, kept so it can be read after the run disposes its source.</summary>
    public CancellationToken Token { get; }

    public Task Task => _task;

    /// <summary>Starts the run on the thread pool, never on the caller's thread.</summary>
    public void Begin(Func<Task> body) => _task = Task.Run(body, CancellationToken.None);

    public void Cancel()
    {
        try
        {
            _stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The run ended as it was stopped; there is nothing left to cancel.
        }
    }

    public void Dispose() => _stop.Dispose();
}
