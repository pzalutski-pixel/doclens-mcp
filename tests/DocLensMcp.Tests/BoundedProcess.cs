using System.Diagnostics;
using System.Text;

namespace DocLensMcp.Tests;

/// <summary>
/// Runs a platform tool a test needs, such as <c>mklink</c>, <c>icacls</c> or <c>chmod</c>,
/// to its end within a bound. Its output is read as it is written, so a tool that fills its
/// output pipe cannot block on a reader that waits for it to exit; a tool still running at the
/// bound is killed, and the wait for that is bounded too.
/// </summary>
internal static class BoundedProcess
{
    /// <summary>How long a platform tool may take; each of them finishes in well under a second.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    /// <summary>The tool's exit code and what it wrote to its output and its error, or a null code when it did not exit within <see cref="Patience"/>.</summary>
    public static (int? ExitCode, string Output, string Error) Run(ProcessStartInfo info)
    {
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        info.UseShellExecute = false;
        var output = new StringBuilder();
        var error = new StringBuilder();
        var gate = new object();
        var outputDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var errorDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var process = new Process { StartInfo = info };
        process.OutputDataReceived += (_, e) => Read(e.Data, output, outputDone, gate);
        process.ErrorDataReceived += (_, e) => Read(e.Data, error, errorDone, gate);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        if (!process.WaitForExit(Patience))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(Patience);
            return (null, "", "");
        }
        Task.WaitAll(new Task[] { outputDone.Task, errorDone.Task }, Patience);
        lock (gate)
            return (process.ExitCode, output.ToString().Trim(), error.ToString().Trim());
    }

    /// <summary>One line the tool wrote, or its end.</summary>
    private static void Read(string? line, StringBuilder into, TaskCompletionSource done, object gate)
    {
        if (line == null)
        {
            done.TrySetResult();
            return;
        }
        lock (gate)
            into.AppendLine(line);
    }
}
