namespace DocLensMcp.Contracts;

/// <summary>
/// The time bound on one tool call, made by the dispatcher and passed explicitly down to the sync
/// gate. A call runs under DOCLENS_TIMEOUT_SECONDS; once it is known to do a load's work (re-reading
/// most of the corpus or more than 500 documents) it is widened to DOCLENS_LOAD_TIMEOUT_SECONDS,
/// counted from when it began. Widening and running out are decided under one lock, so a timeout
/// names the limit that expired and the rule that widened it.
/// </summary>
internal sealed class CallBudget : IDisposable
{
    private readonly object _gate = new();
    private readonly CancellationTokenSource _source;
    private readonly TimeProvider _time;
    private readonly long _started;
    private readonly TimeSpan _widest;
    private ITimer? _timer;

    /// <summary>The current arming of the timer, so a timer armed before a widening is ignored if it fires late.</summary>
    private int _arming;

    private bool _ended;

    /// <summary>
    /// A call bounded by <paramref name="limit"/>, and by at most <paramref name="widest"/> once
    /// widened. <paramref name="ends"/> also ends it; the startup load passes the server's own token.
    /// </summary>
    public CallBudget(TimeSpan limit, TimeSpan widest, TimeProvider time, CancellationToken ends = default)
    {
        _source = CancellationTokenSource.CreateLinkedTokenSource(ends);
        _time = time;
        _widest = widest;
        Limit = limit;
        _started = time.GetTimestamp();
        lock (_gate)
            Arm(limit);
    }

    /// <summary>Cancelled when the call's time is up.</summary>
    public CancellationToken Token => _source.Token;

    /// <summary>The bound the call runs under; once it has run out, the bound that expired.</summary>
    public TimeSpan Limit { get; private set; }

    /// <summary>The rule that widened the call to the load's bound, or null when it was not widened.</summary>
    public LoadsWork? WidenedBy { get; private set; }

    /// <summary>Whether the call's time ran out.</summary>
    public bool RanOut { get; private set; }

    /// <summary>
    /// Widens the call to the load's bound, counted from when it began, recording
    /// <paramref name="rule"/>. A call already out of time or already widest is left as it is.
    /// Reading the clock may fire the timer on this thread, which the reentrant lock lets in;
    /// the widening then sees the call ended.
    /// </summary>
    public void WidenToLoad(LoadsWork rule)
    {
        var expired = false;
        lock (_gate)
        {
            if (RanOut || _ended || Limit >= _widest)
                return;
            var spent = _time.GetElapsedTime(_started);
            if (RanOut || _ended)
                return;
            if (spent >= Limit)
            {
                expired = RanOut = true;
            }
            else
            {
                Limit = _widest;
                WidenedBy = rule;
                Arm(_widest - spent);
            }
        }
        if (expired)
            Cancel();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _ended = true;
            _timer?.Dispose();
        }
        _source.Dispose();
    }

    /// <summary>Replaces the timer with one for the time left; the caller holds the lock.</summary>
    private void Arm(TimeSpan left)
    {
        _timer?.Dispose();
        var arming = ++_arming;
        _timer = _time.CreateTimer(_ => RunOut(arming), null, left, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Cancels the call when the timer of the current arming fires, unless it was widened since or has ended.</summary>
    private void RunOut(int arming)
    {
        lock (_gate)
        {
            if (arming != _arming || RanOut || _ended)
                return;
            RanOut = true;
        }
        Cancel();
    }

    private void Cancel()
    {
        try
        {
            _source.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The call ended as its time ran out; there is nothing left to cancel.
        }
    }
}
