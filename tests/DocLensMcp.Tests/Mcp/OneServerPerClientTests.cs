using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests.Mcp;

// One server of a corpus for each client session, with real servers. Every server started directly here has the test
// host as its parent, as every server one client starts has that client; a server started under a parent of its own is
// another client session's. A client that starts a second server of a corpus has stopped using the first, which then
// exits by itself with code 0, its input still open; a server of another session stays; and a server whose parent has
// ended shuts down cleanly. ServerGuardTests holds the waits and the records each of these turns on to a stepped clock.
public sealed class OneServerPerClientTests
{
    /// <summary>The folder of the corpus a server opens from <paramref name="corpus"/>'s root.</summary>
    internal static string Folder(TestCorpus corpus) =>
        DataDirectory.CorpusFolder(DataDirectory.Resolve(corpus.DataDir), DataDirectory.CorpusIdFor(Path.GetFullPath(corpus.Root)));

    internal static List<ServerRecord> Records(string folder) =>
        ServerRecords.Pids(folder, ServerRecords.RecordExtension).Select(pid => ServerRecords.ReadRecord(folder, pid)!).ToList();

    /// <summary>
    /// Starts the session and waits for the startup load: a tool call waits for it, so once health_check answers, a server
    /// that loads its corpus at start has loaded it and recorded itself.
    /// </summary>
    internal static async Task InitializeAsync(ServerProcess server)
    {
        (await server.RequestAsync("initialize", TestCorpus.ParseJson(
            """{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"one-server","version":"1"}}""")))
            ["result"].Should().NotBeNull();
        (await server.CallAsync("health_check", new JObject()))["success"]!.Value<bool>().Should().BeTrue();
    }

    private static async Task<bool> HealthyAsync(ServerProcess server) =>
        (await server.CallAsync("health_check", new JObject()))["success"]!.Value<bool>();

    /// <summary>
    /// A second server of the corpus started by the same process asks the first to stop, and the first exits by itself,
    /// with code 0 and its input still open, taking its record and the request with it; the second serves on.
    /// </summary>
    [Fact]
    public async Task ASecondServerOfACorpus_StartedByTheSameProcess_StopsTheFirst_WhichExitsWithCodeZero()
    {
        using var corpus = TestCorpus.CopyExample("handbook");
        var folder = Folder(corpus);
        using var first = new ServerProcess(corpus.Root, corpus.DataDir);
        await InitializeAsync(first);
        var record = Records(folder).Should().ContainSingle().Subject;
        record.Server.Pid.Should().Be(first.Pid);
        record.Parent.Pid.Should().Be(Environment.ProcessId, "the test host started it");

        using var second = new ServerProcess(corpus.Root, corpus.DataDir);
        await InitializeAsync(second);
        await first.ExitWithinAsync(ServerProcess.ExitPatience);

        first.ExitCode.Should().Be(0, "a server asked to stop shuts down cleanly; one ended by the newer server exits otherwise");
        Records(folder).Select(r => r.Server.Pid).Should().Equal(second.Pid);
        ServerRecords.Pids(folder, ServerRecords.StopExtension).Should().BeEmpty("the first took the request with its record");
        (await HealthyAsync(second)).Should().BeTrue();
        await second.CloseAsync();
        second.ExitCode.Should().Be(0);
        Records(folder).Should().BeEmpty();
    }

    /// <summary>Servers of one corpus started by two processes serve two client sessions: neither is asked to stop, and both serve.</summary>
    [Fact]
    public async Task ServersOfACorpus_StartedByTwoProcesses_BothStay()
    {
        using var corpus = TestCorpus.CopyExample("handbook");
        var folder = Folder(corpus);
        using var direct = new ServerProcess(corpus.Root, corpus.DataDir);
        await InitializeAsync(direct);
        using var other = new ServerProcess(corpus.Root, corpus.DataDir, ownParent: true);
        await InitializeAsync(other);

        Records(folder).Select(r => r.Parent.Pid).Should().BeEquivalentTo(new[] { Environment.ProcessId, other.Pid },
            "each server records the process that started it: the test host, and the shell");
        ServerRecords.Pids(folder, ServerRecords.StopExtension).Should().BeEmpty("a server asks only a server of its own client to stop");
        (await HealthyAsync(direct)).Should().BeTrue();
        (await HealthyAsync(other)).Should().BeTrue();

        await direct.CloseAsync();
        await other.CloseAsync();
        direct.ExitCode.Should().Be(0);
        other.ExitCode.Should().Be(0);
        Records(folder).Should().BeEmpty();
    }

    /// <summary>
    /// A server whose parent ends, its input still open, shuts down cleanly within a few seconds: its record is removed
    /// and no process holds its index's lock any more.
    /// </summary>
    [Fact]
    public async Task AServerWhoseParentEnds_ShutsDownCleanly()
    {
        using var corpus = TestCorpus.CopyExample("handbook");
        var folder = Folder(corpus);
        using var server = new ServerProcess(corpus.Root, corpus.DataDir, ownParent: true);
        await InitializeAsync(server);
        var record = Records(folder).Should().ContainSingle().Subject;
        record.Parent.Pid.Should().Be(server.Pid, "the shell started it");
        try
        {
            await server.EndParentAsync();

            (await GoneWithinAsync(record.Server, ServerProcess.ExitPatience)).Should().BeTrue("a server looks for its parent every few seconds");
            Records(folder).Should().BeEmpty("the server removed its record on the way out");
            using var alone = IndexLock.TakeAlone(DataDirectory.IndexFile(DataDirectory.Resolve(corpus.DataDir),
                Path.GetFileName(folder), record.Build, PieceSizing.Approximate.Cut));
            alone.Should().NotBeNull("the server closed its index, and its lock with it");
        }
        finally
        {
            // A server that did not shut down is this test's own, and is ended here.
            if (ProcessTable.StampOf(record.Server.Pid) == record.Server)
            {
                using var stuck = System.Diagnostics.Process.GetProcessById(record.Server.Pid);
                stuck.Kill();
            }
        }
    }

    /// <summary>Whether <paramref name="server"/> has ended within <paramref name="patience"/>, looked at ten times a second.</summary>
    internal static async Task<bool> GoneWithinAsync(ProcessStamp server, TimeSpan patience)
    {
        using var bounded = new CancellationTokenSource(patience);
        while (!bounded.IsCancellationRequested)
        {
            if (ProcessTable.StampOf(server.Pid) != server)
                return true;
            await Task.Delay(100, CancellationToken.None);
        }
        return ProcessTable.StampOf(server.Pid) != server;
    }
}
