namespace DocLensMcp.Protocol;

/// <summary>
/// Writes every diagnostic to stderr, because stdout carries JSON-RPC and nothing else: a stray
/// line there is a protocol violation. The configured level decides what is written. The clock and
/// writer are injected (the process's stderr in production), so a test reads stamped lines without
/// redirecting the process's own streams.
/// </summary>
internal sealed class StderrLog : ILog
{
    private static readonly string[] _levels = { "Trace", "Debug", "Information", "Warning", "Error" };

    private readonly string _configuredLevel;
    // The server's one clock, which stamps each line.
    private readonly Func<DateTimeOffset> _clock;
    private readonly TextWriter _output;

    public StderrLog(string configuredLevel, Func<DateTimeOffset> clock, TextWriter output)
    {
        _configuredLevel = configuredLevel;
        _clock = clock;
        _output = output;
    }

    public bool IsEnabled(LogLevel level) => ShouldLog(level.ToString(), _configuredLevel);

    public void Debug(string message) => Write("Debug", message);

    public void Info(string message) => Write("Information", message);

    public void Warn(string message) => Write("Warning", message);

    public void Error(string message) => Write("Error", message);

    private void Write(string level, string message)
    {
        if (ShouldLog(level, _configuredLevel))
            _output.WriteLine(Line(level, message));
    }

    // The same UTC millisecond stamp the index writes, so a log line and a source's last_verified_at
    // compare directly. Redaction happens here, where every level passes, so no call site can forget it and
    // leak a credential; redacting userinfo that is already "***" leaves it unchanged.
    private string Line(string level, string message) =>
        $"[{Timestamps.Format(_clock())}] [{level}] {LogText.Redact(message)}";

    // The configured level is matched without case, as the configuration
    // reads it; an unrecognized one falls back to Information.
    public static bool ShouldLog(string messageLevel, string configuredLevel)
    {
        var messageIndex = Array.IndexOf(_levels, messageLevel);
        var configuredIndex = Array.FindIndex(_levels, l => l.Equals(configuredLevel.Trim(), StringComparison.OrdinalIgnoreCase));
        if (configuredIndex < 0)
            configuredIndex = Array.IndexOf(_levels, "Information");
        return messageIndex >= configuredIndex;
    }
}
