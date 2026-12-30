using System.Runtime.InteropServices;
using DocLensMcp;
using DocLensMcp.Contracts;
using DocLensMcp.Eval;
using DocLensMcp.Providers;

// `doclens` runs the MCP server over stdio, configured by DOCLENS_* environment variables;
// `doclens eval …` scores search against a fixture's gold questions; `doclens models` fetches and checks
// the configured model files; `doclens --help` and `--version` say what it is. Any other command line is
// refused before anything starts, with one usage line on stderr and exit code 2, so a command that does not
// exist never runs a server waiting on stdin instead.
if (args is ["models", ..])
{
    // A download can run for minutes, so Ctrl+C cancels its token, and the next run resumes it.
    using var stopped = new CancellationTokenSource();
    ConsoleCancelEventHandler onStop = (_, e) =>
    {
        e.Cancel = true;
        stopped.Cancel();
    };
    Console.CancelKeyPress += onStop;
    try
    {
        using var models = Composition.Models(DocLensConfig.FromEnvironment());
        return await models.RunAsync(args[1..], Console.Out, Console.Error, stopped.Token);
    }
    finally
    {
        Console.CancelKeyPress -= onStop;
    }
}
if (args is ["eval", ..])
{
    // An eval can run for minutes, so Ctrl+C cancels its token rather than ending the process, and the
    // command answers with one line and exit code 2.
    using var interrupted = new CancellationTokenSource();
    ConsoleCancelEventHandler onInterrupt = (_, e) =>
    {
        e.Cancel = true;
        interrupted.Cancel();
    };
    Console.CancelKeyPress += onInterrupt;
    try
    {
        var eval = Composition.Evaluation(EnvironmentConfig.Get, Path.Combine(Path.GetTempPath(), "doclens-eval"));
        return await eval.RunAsync(args[1..], Console.Out, Console.Error, interrupted.Token);
    }
    finally
    {
        Console.CancelKeyPress -= onInterrupt;
    }
}
if (args is ["--help" or "-h" or "help"])
{
    Console.Out.Write(CommandLineHelp.Text);
    return 0;
}
if (args is ["--version"])
{
    Console.Out.Write(ServerIdentity.Version + "\n");
    return 0;
}
if (args.Length > 0)
{
    Console.Error.WriteLine(EvalCommand.Usage + " | " + ModelsCommand.Usage);
    return 2;
}

// Ctrl+C, SIGTERM and SIGHUP stop the server as the end of its input does: the call in progress is answered and
// everything is closed. A second one ends the process at once. On Windows SIGTERM and SIGHUP are the system's
// shutdown and the console's close, after which Windows ends the process itself.
using var server = Composition.Build(DocLensConfig.FromEnvironment());
using var signalled = new CancellationTokenSource();
void Stop(PosixSignalContext context)
{
    context.Cancel = !signalled.IsCancellationRequested;
    signalled.Cancel();
}
using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
using var hangUp = PosixSignalRegistration.Create(PosixSignal.SIGHUP, Stop);
await server.RunAsync(signalled.Token);
return 0;
