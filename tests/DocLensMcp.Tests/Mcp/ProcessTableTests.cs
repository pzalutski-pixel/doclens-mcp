using System.Diagnostics;
using FluentAssertions;

namespace DocLensMcp.Tests.Mcp;

// The process table reads real processes: each by its id and its start, read alike by every process, and the one that
// started it. It ends a process only when the system confirms it is a doclens server the given process started.
public sealed class ProcessTableTests
{
    /// <summary>
    /// The test host reads itself and the process that started it, both running; a process of its id that started at
    /// another time is another. A server it starts records the test host as its parent, with the very start the test host
    /// reads for itself, and itself as the test host reads it.
    /// </summary>
    [Fact]
    public async Task AServer_RecordsTheProcessThatStartedIt_AsThatProcessReadsItself()
    {
        var table = new ProcessTable();
        table.Self.Pid.Should().Be(Environment.ProcessId);
        table.IsRunning(table.Self).Should().BeTrue();
        table.Parent.Should().NotBeNull("the test host was started by a process that still runs");
        table.IsRunning(table.Parent!.Value).Should().BeTrue();
        table.IsRunning(table.Self with { Started = table.Self.Started + 1 }).Should().BeFalse(
            "a process of this id that started at another time is another process");

        using var corpus = TestCorpus.CopyExample("handbook");
        using var server = new ServerProcess(corpus.Root, corpus.DataDir);
        await OneServerPerClientTests.InitializeAsync(server);
        var record = OneServerPerClientTests.Records(OneServerPerClientTests.Folder(corpus)).Should().ContainSingle().Subject;

        record.Server.Should().Be(ProcessTable.StampOf(server.Pid));
        record.Parent.Should().Be(table.Self, "the server reads the test host's start as the test host reads it");
        record.Build.Should().Be(corpus.Config.Build);
        await server.CloseAsync();
        (await OneServerPerClientTests.GoneWithinAsync(record.Server, ServerProcess.ExitPatience)).Should().BeTrue();
        table.IsRunning(record.Server).Should().BeFalse("a process that has exited does not run");
    }

    /// <summary>
    /// A process is ended only when it runs as recorded, its command line names the doclens executable or dll, and the
    /// process given as its parent started it: a shell the test host started, a server a shell started and a server given
    /// another parent or another start are each left running, and a server the test host started is ended.
    /// </summary>
    [Fact]
    public async Task TryEnd_EndsOnlyADocLensServer_ThatTheGivenProcessStarted()
    {
        var table = new ProcessTable();
        using var corpus = TestCorpus.CopyExample("handbook");
        using var shell = Process.Start(new ProcessStartInfo(OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false
        })!;
        using var underAShell = new ServerProcess(corpus.Root, corpus.DataDir, ownParent: true);
        using var direct = new ServerProcess(null, corpus.DataDir);
        try
        {
            await OneServerPerClientTests.InitializeAsync(underAShell);
            await OneServerPerClientTests.InitializeAsync(direct);
            var notDocLens = ProcessTable.StampOf(shell.Id)!.Value;
            var grandchild = OneServerPerClientTests.Records(OneServerPerClientTests.Folder(corpus)).Should().ContainSingle().Subject.Server;
            var child = ProcessTable.StampOf(direct.Pid)!.Value;

            table.TryEnd(notDocLens, table.Self).Should().BeFalse("a shell's command line names no doclens executable or dll");
            table.TryEnd(grandchild, table.Self).Should().BeFalse("the test host did not start that server; its shell did");
            table.TryEnd(child, table.Self with { Started = table.Self.Started + 1 }).Should().BeFalse("that is not the process that started it");
            table.TryEnd(child with { Started = child.Started + 1 }, table.Self).Should().BeFalse("that is not the process running under its id");
            table.IsRunning(notDocLens).Should().BeTrue();
            table.IsRunning(grandchild).Should().BeTrue();
            table.IsRunning(child).Should().BeTrue();

            table.TryEnd(child, table.Self).Should().BeTrue();
            await direct.ExitWithinAsync(ServerProcess.ExitPatience);
            direct.ExitCode.Should().NotBe(0, "it was ended, not stopped");
        }
        finally
        {
            shell.StandardInput.Close();
            using var bounded = new CancellationTokenSource(ServerProcess.ExitPatience);
            await shell.WaitForExitAsync(bounded.Token);
            await underAShell.CloseAsync();
        }
    }
}
