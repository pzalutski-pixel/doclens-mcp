namespace DocLensMcp.Tests;

/// <summary>
/// A clock whose wall time comes from a function the test controls, with the system's timers and
/// elapsed time: for a test that fixes the time of its answers and nothing else.
/// </summary>
internal sealed class ClockTime : TimeProvider
{
    private readonly Func<DateTimeOffset> _now;

    public ClockTime(Func<DateTimeOffset> now)
    {
        _now = now;
    }

    public override DateTimeOffset GetUtcNow() => _now();
}

/// <summary>
/// A clock for a tool call's timeout that the test runs out. <see cref="Expire"/> fires every timer
/// on the caller's thread, so the call's token is cancelled everywhere before it returns; a clock
/// made expired fires each timer as it is made, so the call starts out of time.
/// </summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly List<ManualTimer> _timers = new();
    private bool _expired;

    public ManualTimeProvider(bool expired = false)
    {
        _expired = expired;
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(callback, state);
        lock (_timers)
            _timers.Add(timer);
        if (_expired)
            timer.Fire();
        return timer;
    }

    /// <summary>Runs every timer made so far, and every one made from now on as it is made.</summary>
    public void Expire()
    {
        ManualTimer[] timers;
        lock (_timers)
        {
            _expired = true;
            timers = _timers.ToArray();
        }
        foreach (var timer in timers)
            timer.Fire();
    }

    private sealed class ManualTimer : ITimer
    {
        private readonly TimerCallback _callback;
        private readonly object? _state;
        private bool _done;

        public ManualTimer(TimerCallback callback, object? state)
        {
            _callback = callback;
            _state = state;
        }

        /// <summary>Once, unless disposed first: a call's timeout fires at most once.</summary>
        public void Fire()
        {
            if (_done)
                return;
            _done = true;
            _callback(_state);
        }

        public bool Change(TimeSpan dueTime, TimeSpan period) => !_done;

        public void Dispose() => _done = true;

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>
/// An operation that publishes another's definition and throws instead of serving it, the way a
/// defect inside a tool reaches the dispatcher's generic catch.
/// </summary>
internal sealed class FaultingOperation : IToolOperation
{
    private readonly Exception _fault;

    public FaultingOperation(ToolDefinition definition, Exception fault)
    {
        Definition = definition;
        _fault = fault;
    }

    public ToolDefinition Definition { get; }

    public Task<ToolResult> ExecuteAsync(IToolArguments args, CallBudget budget) => throw _fault;
}

/// <summary>
/// A tool whose published schema cannot be serialized, so listing the tools throws inside the
/// router, past the dispatcher, and reaches the handler's own internal-error path.
/// </summary>
internal sealed class UnlistableOperation : IToolOperation
{
    private readonly Exception _fault;

    public UnlistableOperation(string name, Exception fault)
    {
        _fault = fault;
        Definition = new ToolDefinition(name, ReadOnly: true, new Unwritable(this));
    }

    public ToolDefinition Definition { get; }

    public Task<ToolResult> ExecuteAsync(IToolArguments args, CallBudget budget) =>
        throw new InvalidOperationException("never dispatched");

    /// <summary>A schema whose one property throws when a serializer reads it.</summary>
    private sealed class Unwritable
    {
        private readonly UnlistableOperation _owner;

        public Unwritable(UnlistableOperation owner)
        {
            _owner = owner;
        }

        public string Name => throw _owner._fault;
    }
}

/// <summary>
/// Arguments that answer every read with nothing and record the name asked for. Since nothing
/// throws, an operation run with them records its complete read set, required parameters included;
/// the schema-parity test uses it as its probe.
/// </summary>
internal sealed class RecordingArguments : IToolArguments
{
    public RecordingArguments(string toolName)
    {
        ToolName = toolName;
    }

    public string ToolName { get; }

    /// <summary>Every parameter name the operation asked for.</summary>
    public HashSet<string> Read { get; } = new(StringComparer.Ordinal);

    public T Required<T>(string name) => Record<T>(name, default!);

    public T? Optional<T>(string name) where T : class => Record<T?>(name, null);

    public T? OptionalStruct<T>(string name) where T : struct => Record<T?>(name, null);

    public string Optional(string name, string fallback) => Record(name, fallback);

    private T Record<T>(string name, T answer)
    {
        Read.Add(name);
        return answer;
    }
}

/// <summary>
/// Parses a text with a token nothing cancels, for a test of a format's structure that has no
/// call behind it; the pipeline passes the call's token instead.
/// </summary>
internal static class FormatParsing
{
    public static StructuredDocument Parse(this IDocumentFormat format, string text) => format.Parse(text, CancellationToken.None);
}

/// <summary>
/// A clock the test moves: a timer made on it fires once the time it waits
/// for has passed, and a timer changed waits from the change.
/// </summary>
internal sealed class SteppedClock : TimeProvider
{
    private readonly object _gate = new();
    private readonly List<Stepped> _waiting = new();
    private long _ticks;

    public override long GetTimestamp()
    {
        lock (_gate)
            return _ticks;
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new Stepped(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    public void Advance(TimeSpan by)
    {
        List<Stepped> due;
        lock (_gate)
        {
            _ticks += (long)(by.TotalSeconds * TimestampFrequency);
            due = _waiting.Where(t => t.DueAt <= _ticks).ToList();
            _waiting.RemoveAll(due.Contains);
        }
        due.ForEach(t => t.Fire());
    }

    private sealed class Stepped(SteppedClock clock, TimerCallback callback, object? state) : ITimer
    {
        public long DueAt { get; private set; }

        public void Fire() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (clock._gate)
            {
                clock._waiting.Remove(this);
                if (dueTime == Timeout.InfiniteTimeSpan)
                    return true;
                DueAt = clock._ticks + (long)(dueTime.TotalSeconds * clock.TimestampFrequency);
                clock._waiting.Add(this);
            }
            return true;
        }

        public void Dispose()
        {
            lock (clock._gate)
                clock._waiting.Remove(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
