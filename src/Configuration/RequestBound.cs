namespace DocLensMcp.Configuration;

/// <summary>
/// Bounds one request to another system by a configured time on the injected clock, and by the call it
/// serves. The HTTP client's own timeout is off; a request that outlives the bound is raised as the
/// <see cref="TaskCanceledException"/> a client timeout would be, naming the setting, while the call's own cancellation passes through.
/// </summary>
internal sealed class RequestBound
{
    private readonly TimeProvider _time;

    public RequestBound(TimeSpan limit, string setting, TimeProvider time)
    {
        Limit = limit;
        Setting = setting;
        _time = time;
    }

    /// <summary>The longest one request may take.</summary>
    public TimeSpan Limit { get; }

    /// <summary>The setting the limit comes from, named when a request outlives it.</summary>
    public string Setting { get; }

    /// <summary>Runs one request under the bound and the call's token together.</summary>
    public async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> request, CancellationToken call)
    {
        using var bound = new CancellationTokenSource(Limit, _time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(call, bound.Token);
        try
        {
            return await request(either.Token);
        }
        catch (OperationCanceledException ex) when (bound.IsCancellationRequested && !call.IsCancellationRequested)
        {
            throw new TaskCanceledException($"the request did not answer within {Limit.TotalSeconds:0} seconds ({Setting})",
                new TimeoutException(ex.Message, ex));
        }
    }
}
