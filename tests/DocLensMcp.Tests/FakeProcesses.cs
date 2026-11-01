namespace DocLensMcp.Tests;

/// <summary>
/// A process table a test writes: which processes run, which of them the system would confirm as a doclens server
/// another started, every process asked about, and every one the guard tried to end. No real process is read or ended.
/// </summary>
internal sealed class FakeProcesses : IProcessTable
{
    private readonly object _gate = new();
    private readonly HashSet<ProcessStamp> _running = new();
    private readonly HashSet<ProcessStamp> _confirmed = new();
    private readonly List<ProcessStamp> _asked = new();
    private readonly List<ProcessStamp> _ends = new();

    public FakeProcesses(ProcessStamp self, ProcessStamp? parent)
    {
        Self = self;
        Parent = parent;
        _running.Add(self);
        if (parent is { } started)
            _running.Add(started);
    }

    public ProcessStamp Self { get; }

    public ProcessStamp? Parent { get; }

    /// <summary>Every process the guard asked about, in order.</summary>
    public List<ProcessStamp> Asked
    {
        get
        {
            lock (_gate)
                return _asked.ToList();
        }
    }

    /// <summary>Every process the guard tried to end, in order.</summary>
    public List<ProcessStamp> Ends
    {
        get
        {
            lock (_gate)
                return _ends.ToList();
        }
    }

    /// <summary>Starts <paramref name="process"/>; a confirmed one is a doclens server the system would let the guard end.</summary>
    public void Start(ProcessStamp process, bool confirmed = false)
    {
        lock (_gate)
        {
            _running.Add(process);
            if (confirmed)
                _confirmed.Add(process);
        }
    }

    public void Exit(ProcessStamp process)
    {
        lock (_gate)
            _running.Remove(process);
    }

    public bool IsRunning(ProcessStamp process)
    {
        lock (_gate)
        {
            _asked.Add(process);
            return _running.Contains(process);
        }
    }

    public bool TryEnd(ProcessStamp process, ProcessStamp parent)
    {
        lock (_gate)
        {
            _ends.Add(process);
            if (!_confirmed.Contains(process) || !_running.Contains(parent))
                return false;
            return _running.Remove(process);
        }
    }
}
