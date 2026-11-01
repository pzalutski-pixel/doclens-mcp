using DocLensMcp.Storage;

namespace DocLensMcp.Application;

/// <summary>
/// The processes of this machine as a server needs them: itself and the process that started it, both read once, whether a
/// process still runs, and ending one, which only a process confirmed to be a doclens server started by a given process can be.
/// </summary>
internal interface IProcessTable
{
    /// <summary>This process.</summary>
    ProcessStamp Self { get; }

    /// <summary>The process that started this one, as it was when this one started; null when the system did not say.</summary>
    ProcessStamp? Parent { get; }

    /// <summary>
    /// Whether <paramref name="process"/> runs: a process of its id that started when it did and has not ended. One the
    /// system says nothing about, such as one this user may not read, counts as running, so nothing is done about it.
    /// </summary>
    bool IsRunning(ProcessStamp process);

    /// <summary>
    /// Ends <paramref name="process"/> when it runs, its command line names the doclens executable or dll, and
    /// <paramref name="parent"/>, still running, started it; returns whether it did. Any other process is left alone.
    /// </summary>
    bool TryEnd(ProcessStamp process, ProcessStamp parent);
}
