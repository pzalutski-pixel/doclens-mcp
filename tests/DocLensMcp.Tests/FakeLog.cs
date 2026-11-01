namespace DocLensMcp.Tests;

/// <summary>
/// An in-memory <see cref="ILog"/> that records every line a run wrote, in
/// order and with its severity, so a test can lock the lines themselves
/// rather than "something was logged".
/// </summary>
internal sealed class FakeLog : ILog
{
    private readonly List<string> _lines = new();

    /// <summary>Every recorded line, as "Severity: message", as it stood when read.</summary>
    public List<string> Lines
    {
        get
        {
            lock (_lines)
                return _lines.ToList();
        }
    }

    /// <summary>The floor this log reports through <see cref="IsEnabled"/>; Trace records everything.</summary>
    public LogLevel Floor { get; set; } = LogLevel.Trace;

    public bool IsEnabled(LogLevel level) => level >= Floor;

    /// <summary>Forgets every line recorded so far.</summary>
    public void Clear()
    {
        lock (_lines)
            _lines.Clear();
    }

    public void Debug(string message) => Record(LogLevel.Debug, message);

    public void Info(string message) => Record(LogLevel.Information, message);

    public void Warn(string message) => Record(LogLevel.Warning, message);

    public void Error(string message) => Record(LogLevel.Error, message);

    private void Record(LogLevel level, string message)
    {
        if (!IsEnabled(level))
            return;
        lock (_lines)
            _lines.Add($"{level}: {message}");
    }
}
