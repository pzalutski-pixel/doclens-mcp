using System.Threading.Channels;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// One server of a corpus for each client session: a server that opens a corpus records itself in the corpus's folder,
// asks an older server of the corpus started by the same process to stop and ends one that does not stop in time, leaves
// a server another process started alone, and removes the records of processes that have ended; with
// DOCLENS_ONE_SERVER_PER_CLIENT off it asks and ends no server. Here the processes are a
// test's own table and the clock is stepped, so every wait is the test's to run out; Mcp/OneServerPerClientTests runs the
// same with real servers.
public sealed class ServerGuardTests : IDisposable
{
    private static readonly ProcessStamp _client = new(4000, 1_000);
    private static readonly ProcessStamp _self = new(4002, 3_000);
    private static readonly ProcessStamp _older = new(4001, 2_000);

    private readonly TestCorpus _corpus = TestCorpus.CopyExample("handbook");
    private readonly SteppedClock _clock = new();
    private readonly FakeProcesses _processes = new(_self, _client);
    private readonly FakeLog _log = new() { Floor = LogLevel.Information };

    public void Dispose() => _corpus.Dispose();

    private string DataDir => DataDirectory.Resolve(_corpus.DataDir);

    private string Folder => DataDirectory.CorpusFolder(DataDir, DataDirectory.CorpusIdFor(Path.GetFullPath(_corpus.Root)));

    private TestTools Tools(Func<IToolOperation, IToolOperation>? operation = null, DocLensConfig? config = null) =>
        new(Composition.ForTests(config ?? _corpus.Config, time: _clock, log: _log, operation: operation, processes: _processes));

    private static async Task LoadAsync(TestTools tools, string root) =>
        TestCorpus.Data(await tools.LoadCorpusAsync(root, null, CancellationToken.None));

    /// <summary>What a server lists whose settings say, as this test's do, which files are documents.</summary>
    private static readonly string _sameFiles = CorpusLocation.ListingTag(new DocLensConfig());

    /// <summary>
    /// A record of <paramref name="server"/>, started by <paramref name="parent"/>, in <paramref name="folder"/>, set to list
    /// the files this server lists unless <paramref name="listing"/> says otherwise.
    /// </summary>
    private static void Plant(string folder, ProcessStamp server, ProcessStamp parent, string? listing = null)
    {
        Directory.CreateDirectory(folder);
        ServerRecords.WriteRecord(folder, new ServerRecord(server, parent, "0.9.0/aaaa", listing ?? _sameFiles));
    }

    /// <summary>
    /// Steps the clock a second at a time, letting the guard's waits run after each step, until <paramref name="done"/>
    /// holds; false when it does not within <paramref name="seconds"/> steps.
    /// </summary>
    private async Task<bool> StepUntilAsync(Func<bool> done, int seconds = 120)
    {
        for (var step = 0; step < seconds; step++)
        {
            if (done())
                return true;
            _clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(20);
        }
        return done();
    }

    private async Task StepAsync(int seconds)
    {
        for (var step = 0; step < seconds; step++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(20);
        }
    }

    /// <summary>
    /// An older server of the corpus started by the same client is left a stop request naming it and this server, and
    /// this server, the newer, goes on; once the older has exited, its record goes too. Nothing is ended.
    /// </summary>
    [Fact]
    public async Task AnOlderServerOfTheCorpus_StartedByTheSameClient_IsAskedToStop_AndItsRecordGoesOnceItHasExited()
    {
        Plant(Folder, _older, _client);
        _processes.Start(_older);
        using var tools = Tools();

        await LoadAsync(tools, _corpus.Root);

        ServerRecords.ReadStop(Folder, _older.Pid).Should().Be(new StopRequest(_older, _self.Pid));
        ServerRecords.ReadRecord(Folder, _self.Pid).Should().Be(new ServerRecord(_self, _client, _corpus.Config.Build, _sameFiles));
        tools.ToolSet.Stopping.IsCancellationRequested.Should().BeFalse("this server is the newer one, which the client uses");
        _log.Lines.Should().Contain("Information: server: doclens 4001 (0.9.0/aaaa) serves this corpus for the same client and is asked to stop");

        _processes.Exit(_older);
        (await StepUntilAsync(() => !File.Exists(ServerRecords.RecordFile(Folder, _older.Pid)))).Should().BeTrue(
            "the record of a server that has exited is removed by the server that asked it to stop");
        File.Exists(ServerRecords.StopFile(Folder, _older.Pid)).Should().BeFalse("its stop request goes with it");
        _processes.Ends.Should().BeEmpty("a server that exits when asked is never ended");
    }

    /// <summary>
    /// An older server that does not exit is ended once the patience has passed, and not a step before; its record then
    /// goes. A server the system does not confirm is a doclens server started by the client is left running.
    /// </summary>
    [Fact]
    public async Task AnOlderServerThatDoesNotStop_IsEndedOnceThePatienceHasPassed_AndNotBefore()
    {
        var unconfirmed = new ProcessStamp(3999, 1_500);
        Plant(Folder, _older, _client);
        Plant(Folder, unconfirmed, _client);
        _processes.Start(_older, confirmed: true);
        _processes.Start(unconfirmed);
        using var tools = Tools();
        await LoadAsync(tools, _corpus.Root);

        await StepAsync((int)ServerGuard.StopPatience.TotalSeconds - 1);
        _processes.Ends.Should().BeEmpty("a server asked to stop has the whole patience to exit");

        (await StepUntilAsync(() => _processes.Ends.Count == 2)).Should().BeTrue();
        _processes.Ends.Should().BeEquivalentTo(new[] { _older, unconfirmed });
        (await StepUntilAsync(() => !File.Exists(ServerRecords.RecordFile(Folder, _older.Pid)))).Should().BeTrue(
            "the record of the server that was ended is removed once it is gone");
        _processes.IsRunning(unconfirmed).Should().BeTrue("a process the system does not confirm is never ended");
        File.Exists(ServerRecords.RecordFile(Folder, unconfirmed.Pid)).Should().BeTrue("the record of a server still running stays");
        _log.Lines.Should().Contain("Warning: server: doclens 4001 did not stop within 30s of being asked and was ended")
            .And.Contain("Warning: server: doclens 3999 did not stop within 30s of being asked and is left running, since the system "
                + "does not confirm it is a doclens server started by the same client");
    }

    /// <summary>
    /// DOCLENS_ONE_SERVER_PER_CLIENT decides whether servers of a corpus started by the same process settle which one
    /// stays. On, this server asks the older to stop, ends it once the patience has passed, and stops itself for the
    /// newer; off, it does none of that and every server keeps running. Either way it records itself and removes the
    /// record of a process that has ended.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ServersOfTheCorpusStartedByTheSameClient_AreSettled_OnlyWithOneServerPerClientOn(bool oneServerPerClient)
    {
        var newer = new ProcessStamp(4003, 4_000);
        var ended = new ProcessStamp(4004, 2_500);
        Plant(Folder, _older, _client);
        Plant(Folder, newer, _client);
        Plant(Folder, ended, _client);
        _processes.Start(_older, confirmed: true);
        _processes.Start(newer, confirmed: true);
        using var tools = Tools(config: _corpus.Config with { OneServerPerClient = oneServerPerClient });

        await LoadAsync(tools, _corpus.Root);

        ServerRecords.ReadRecord(Folder, _self.Pid).Should().Be(new ServerRecord(_self, _client, _corpus.Config.Build, _sameFiles),
            "every server records itself");
        File.Exists(ServerRecords.RecordFile(Folder, ended.Pid)).Should().BeFalse("the record of a process that has ended goes either way");
        File.Exists(ServerRecords.StopFile(Folder, newer.Pid)).Should().BeFalse("the newer server is never asked to stop");
        File.Exists(ServerRecords.StopFile(Folder, _older.Pid)).Should().Be(oneServerPerClient, "only on asks the older to stop");
        tools.ToolSet.Stopping.IsCancellationRequested.Should().Be(oneServerPerClient, "only on stops this server for the newer one");

        await StepAsync((int)(ServerGuard.StopPatience + ServerGuard.EndGrace).TotalSeconds + 5);
        if (oneServerPerClient)
        {
            _processes.Ends.Should().Equal(_older);
        }
        else
        {
            _processes.Ends.Should().BeEmpty("off ends no server");
            ServerRecords.ReadRecord(Folder, _older.Pid)!.Server.Should().Be(_older, "the older server keeps running, its record with it");
            ServerRecords.ReadRecord(Folder, newer.Pid)!.Server.Should().Be(newer);
            tools.ToolSet.Stopping.IsCancellationRequested.Should().BeFalse();
        }
    }

    /// <summary>A server of the corpus another process started serves another client session: it is neither asked to stop nor ended.</summary>
    [Fact]
    public async Task AServerOfTheCorpus_StartedByAnotherProcess_IsNeitherAskedToStopNorEnded()
    {
        var otherClient = new ProcessStamp(5000, 500);
        var other = new ProcessStamp(5001, 2_000);
        Plant(Folder, other, otherClient);
        _processes.Start(otherClient);
        _processes.Start(other, confirmed: true);
        using var tools = Tools();

        await LoadAsync(tools, _corpus.Root);
        await StepAsync((int)(ServerGuard.StopPatience + ServerGuard.EndGrace).TotalSeconds + 5);

        File.Exists(ServerRecords.StopFile(Folder, other.Pid)).Should().BeFalse();
        _processes.Ends.Should().BeEmpty();
        ServerRecords.ReadRecord(Folder, other.Pid)!.Server.Should().Be(other);
        tools.ToolSet.Stopping.IsCancellationRequested.Should().BeFalse();
    }

    /// <summary>
    /// A client that starts one server with an exclude list and one without uses both: the older, set to list other files of
    /// the folder than this server, is neither asked to stop nor ended, and nor does this server stop for a newer such one.
    /// </summary>
    [Fact]
    public async Task ServersOfOneClientThatListOtherFiles_AllStay()
    {
        var newer = new ProcessStamp(4003, 4_000);
        var others = CorpusLocation.ListingTag(_corpus.Config with { ExcludeGlobs = new[] { "**/private/**" } });
        Plant(Folder, _older, _client, others);
        Plant(Folder, newer, _client, others);
        _processes.Start(_older, confirmed: true);
        _processes.Start(newer, confirmed: true);
        using var tools = Tools();

        await LoadAsync(tools, _corpus.Root);
        await StepAsync((int)(ServerGuard.StopPatience + ServerGuard.EndGrace).TotalSeconds + 5);

        ServerRecords.Pids(Folder, ServerRecords.StopExtension).Should().BeEmpty();
        _processes.Ends.Should().BeEmpty();
        tools.ToolSet.Stopping.IsCancellationRequested.Should().BeFalse();
    }

    /// <summary>A newer server of the corpus started by the same client is the one the client uses, so this server stops itself.</summary>
    [Fact]
    public async Task ANewerServerOfTheCorpus_StartedByTheSameClient_StopsThisOne()
    {
        var newer = new ProcessStamp(4003, 4_000);
        Plant(Folder, newer, _client);
        _processes.Start(newer, confirmed: true);
        using var tools = Tools();

        await LoadAsync(tools, _corpus.Root);

        tools.ToolSet.Stopping.IsCancellationRequested.Should().BeTrue();
        File.Exists(ServerRecords.StopFile(Folder, newer.Pid)).Should().BeFalse("the newer server is not asked to stop");
        _log.Lines.Should().Contain("Information: server: doclens 4003, started after this server by the same client, serves this corpus; "
            + "this server shuts down once the call in progress is answered");
    }

    /// <summary>
    /// The record of a process that has ended goes, with the stop request left for it, and so does the record of a process
    /// whose id another process has since: it started at another time. A stop request left for an ended process with no
    /// record goes too, and one left for an earlier process of this server's id goes and stops nothing. A file named as a
    /// record that cannot be read as one is left as it is.
    /// </summary>
    [Fact]
    public async Task RecordsAndStopRequestsOfProcessesThatHaveEnded_AreRemoved_AndNothingUnreadableIs()
    {
        var ended = new ProcessStamp(4005, 2_500);
        var reused = new ProcessStamp(4006, 2_600);
        Plant(Folder, ended, _client);
        ServerRecords.WriteStop(Folder, new StopRequest(ended, 4999));
        Plant(Folder, reused, _client);
        _processes.Start(new ProcessStamp(reused.Pid, 9_999));
        ServerRecords.WriteStop(Folder, new StopRequest(new ProcessStamp(4007, 2_700), 4999));
        ServerRecords.WriteStop(Folder, new StopRequest(new ProcessStamp(_self.Pid, 1_234), 4999));
        File.WriteAllText(ServerRecords.RecordFile(Folder, 4008), "not a record");
        using var tools = Tools();

        await LoadAsync(tools, _corpus.Root);
        await StepAsync(3 * (int)ServerGuard.WatchInterval.TotalSeconds);

        ServerRecords.Pids(Folder, ServerRecords.RecordExtension).Order().Should().Equal(_self.Pid, 4008);
        ServerRecords.Pids(Folder, ServerRecords.StopExtension).Should().BeEmpty();
        File.ReadAllText(ServerRecords.RecordFile(Folder, 4008)).Should().Be("not a record");
        tools.ToolSet.Stopping.IsCancellationRequested.Should().BeFalse("a request for an earlier process of this id is not one for this server");
        _log.Lines.Should().Contain("Information: server: the record of doclens 4005, which has ended, is removed")
            .And.Contain("Information: server: the record of doclens 4006, which has ended, is removed");
    }

    /// <summary>
    /// A server reads and writes the records of its own corpus's folder and nothing else: an older server of the same client
    /// recorded in another corpus's folder or in the data directory's root is not asked about, asked to stop or ended, and
    /// every file outside the folder stays as it was.
    /// </summary>
    [Fact]
    public async Task NothingOutsideTheCorpusFolder_IsReadOrWritten()
    {
        var elsewhere = new ProcessStamp(4010, 2_000);
        var inTheRoot = new ProcessStamp(4011, 2_000);
        var ended = new ProcessStamp(4012, 2_000);
        var otherFolder = DataDirectory.CorpusFolder(DataDir, "notes-0123abcd");
        Plant(otherFolder, elsewhere, _client);
        Plant(otherFolder, ended, _client);
        ServerRecords.WriteStop(otherFolder, new StopRequest(ended, 4999));
        Plant(DataDir, inTheRoot, _client);
        _processes.Start(elsewhere, confirmed: true);
        _processes.Start(inTheRoot, confirmed: true);
        var before = Fingerprints();
        using var tools = Tools();

        await LoadAsync(tools, _corpus.Root);
        await StepAsync((int)(ServerGuard.StopPatience + ServerGuard.EndGrace).TotalSeconds + 5);

        Fingerprints().Should().Equal(before, "no file outside the corpus's folder is written, deleted or added");
        _processes.Asked.Should().NotContain(new[] { elsewhere, inTheRoot, ended }, "no record outside the folder is read");
        _processes.Ends.Should().BeEmpty();
    }

    /// <summary>Every file in the data directory outside the corpus's folder, with what it holds.</summary>
    private Dictionary<string, string> Fingerprints() =>
        Directory.EnumerateFiles(DataDir, "*", SearchOption.AllDirectories)
            .Where(file => !file.StartsWith(Folder + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToDictionary(file => file, File.ReadAllText);

    /// <summary>
    /// A stop request left for this server, as a newer server leaves one, lets the call in progress finish and be answered,
    /// and then the server closes as at the end of its input, with a request still waiting unread: the corpus is closed and
    /// the record and the request are gone.
    /// </summary>
    [Fact]
    public async Task AStopRequest_LetsTheCallInProgressBeAnswered_ThenTheServerCloses()
    {
        HeldOperation? held = null;
        using var tools = Tools(op => op.Definition.Name == "map" ? held = new HeldOperation(op) : op);
        await LoadAsync(tools, _corpus.Root);
        using var server = Composition.ServerForTests(_corpus.Config, tools: tools.ToolSet, toolCallTimeout: TimeSpan.FromSeconds(60),
            log: NullLog.Instance);
        var input = new Lines();
        var output = new StringWriter();
        var run = server.RunAsync(input, output);

        input.Send("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"map","arguments":{}}}""");
        await held!.Entered.Task.WaitAsync(TimeSpan.FromSeconds(60));
        input.Send("""{"jsonrpc":"2.0","id":2,"method":"ping"}""");
        ServerRecords.WriteStop(Folder, new StopRequest(_self, 4003));
        (await StepUntilAsync(() => tools.ToolSet.Stopping.IsCancellationRequested)).Should().BeTrue("the server looks for a stop request");
        run.IsCompleted.Should().BeFalse("the call in progress is still running");
        held.Release.SetResult();
        await run.WaitAsync(TimeSpan.FromSeconds(60));

        var answers = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(TestCorpus.ParseJson).ToList();
        answers.Should().ContainSingle("the request that waited behind the call is not read").Which["id"]!.Value<int>().Should().Be(1);
        TestCorpus.ParseJson(answers[0]["result"]!["content"]![0]!["text"]!.Value<string>()!)["success"]!.Value<bool>().Should().BeTrue();
        tools.IsLoaded.Should().BeFalse("the corpus is closed");
        ServerRecords.Pids(Folder, ServerRecords.RecordExtension).Should().BeEmpty("the record goes as the server closes");
        ServerRecords.Pids(Folder, ServerRecords.StopExtension).Should().BeEmpty("and the request with it");
    }

    /// <summary>
    /// A server whose parent, the process that started it, has ended closes at its next look, its record with it, whether
    /// or not it keeps one server per client.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AServerWhoseParentHasEnded_ClosesAtItsNextLook(bool oneServerPerClient)
    {
        using var tools = Tools(config: _corpus.Config with { OneServerPerClient = oneServerPerClient });
        await LoadAsync(tools, _corpus.Root);
        using var server = Composition.ServerForTests(_corpus.Config, tools: tools.ToolSet, toolCallTimeout: TimeSpan.FromSeconds(60),
            log: NullLog.Instance);
        var run = server.RunAsync(new Lines(), new StringWriter());

        await StepAsync(3 * (int)ServerGuard.WatchInterval.TotalSeconds);
        run.IsCompleted.Should().BeFalse("the client is still there");
        _processes.Exit(_client);
        (await StepUntilAsync(() => run.IsCompleted)).Should().BeTrue("the server looks for its parent every few seconds");
        await run.WaitAsync(TimeSpan.FromSeconds(60));

        tools.IsLoaded.Should().BeFalse();
        ServerRecords.Pids(Folder, ServerRecords.RecordExtension).Should().BeEmpty();
        _log.Lines.Should().Contain("Information: server: the process that started this server, 4000, has ended; this server shuts down "
            + "once the call in progress is answered");
    }

    /// <summary>Cancelling the server's token closes it as the end of its input does, its record with it.</summary>
    [Fact]
    public async Task CancellingTheServer_ClosesItAsTheEndOfItsInputDoes()
    {
        using var tools = Tools();
        await LoadAsync(tools, _corpus.Root);
        using var server = Composition.ServerForTests(_corpus.Config, tools: tools.ToolSet, toolCallTimeout: TimeSpan.FromSeconds(60),
            log: NullLog.Instance);
        using var cancel = new CancellationTokenSource();
        var run = server.RunAsync(new Lines(), new StringWriter(), cancel.Token);

        cancel.Cancel();
        await run.WaitAsync(TimeSpan.FromSeconds(60));

        tools.IsLoaded.Should().BeFalse();
        ServerRecords.Pids(Folder, ServerRecords.RecordExtension).Should().BeEmpty();
    }

    /// <summary>A server's input as a client writes it, a line at a time, open until the test ends.</summary>
    private sealed class Lines : TextReader
    {
        private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();

        public void Send(string line) => _lines.Writer.TryWrite(line);

        public override async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken) =>
            await _lines.Reader.ReadAsync(cancellationToken);
    }

    /// <summary>An operation held after it starts until the test lets it go on.</summary>
    private sealed class HeldOperation : IToolOperation
    {
        private readonly IToolOperation _inner;

        public HeldOperation(IToolOperation inner) => _inner = inner;

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ToolDefinition Definition => _inner.Definition;

        public async Task<ToolResult> ExecuteAsync(IToolArguments args, CallBudget budget)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(TimeSpan.FromSeconds(60));
            return await _inner.ExecuteAsync(args, budget);
        }
    }
}
