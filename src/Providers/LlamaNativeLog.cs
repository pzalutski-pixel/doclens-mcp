using LLama.Native;

namespace DocLensMcp.Providers;

/// <summary>
/// Sends what llama.cpp says to doclens's log rather than to the process's own stderr: its errors at Warning, the
/// rest, such as the description of every model it loads, at Debug. llama.cpp keeps one log for the whole process,
/// so it is routed once, to the log of the first model load.
/// </summary>
internal static class LlamaNativeLog
{
    private static int _routed;

    public static void Route(ILog log)
    {
        if (Interlocked.Exchange(ref _routed, 1) == 1)
            return;
        NativeLogConfig.llama_log_set((level, message) => Write(log, level, message));
    }

    private static void Write(ILog log, LLamaLogLevel level, string message)
    {
        var line = message.TrimEnd('\n', '\r');
        if (line.Length == 0)
            return;
        if (level == LLamaLogLevel.Error)
            log.Warn("llama.cpp: " + line);
        else if (log.IsEnabled(LogLevel.Debug))
            log.Debug("llama.cpp: " + line);
    }
}
