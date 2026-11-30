using System.Text;
using System.Threading.Channels;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests.Mcp;

// The startup load runs while the server serves. It holds the corpus from before the first request is read, so
// initialize, ping and tools/list are answered at once however long the load takes, while a tool call waits for it within
// its own budget and, when that runs out first, says the corpus is still loading. The end of the input, or a stop, cuts the
// load short, answers the call in progress, and closes everything. The first tests drive a server in-process whose
// connector never finishes listing; the last a real one whose index another connection holds for writing.
public sealed class StartupLoadTests : IDisposable
{
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(20);

    private const string Initialize =
        """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"startup","version":"1"}}}""";

    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    /// <summary>Tools whose startup load lists the corpus through <paramref name="connector"/>, on the system's clock.</summary>
    private TestTools Tools(FakeConnector connector, Func<IToolOperation, IToolOperation>? operation = null) =>
        new(_corpus.Config with { CorpusPath = _corpus.Root }, connectorFactory: _ => connector, operation: operation, time: TimeProvider.System);

    private McpServer Server(TestTools tools, TimeSpan callTimeout) =>
        Composition.ServerForTests(_corpus.Config with { CorpusPath = _corpus.Root }, tools.ToolSet, toolCallTimeout: callTimeout,
            log: NullLog.Instance);

    private static JObject Inner(JObject answer) => TestCorpus.ParseJson(answer["result"]!["content"]![0]!["text"]!.Value<string>()!);

    /// <summary>Waits until <paramref name="done"/> holds, looking every ten milliseconds, for at most the test's patience.</summary>
    private static async Task UntilAsync(Func<bool> done)
    {
        using var bounded = new CancellationTokenSource(_patience);
        while (!done())
            await Task.Delay(10, bounded.Token);
    }

    /// <summary>
    /// With the load stuck listing the corpus, initialize, ping and tools/list are each answered at once; a map waits for
    /// the load for its one-second budget and answers that the corpus is still loading; and the end of the input cuts the
    /// load short and closes everything.
    /// </summary>
    [Fact]
    public async Task WhileTheStartupLoadRuns_TheServerAnswersAtOnce_AndAToolCallWaitsForItWithinItsBudget()
    {
        var connector = new FakeConnector(_corpus.Root) { BlockOnList = true };
        using var tools = Tools(connector);
        using var server = Server(tools, TimeSpan.FromSeconds(1));
        var input = new Lines();
        var output = new Answers();
        var run = server.RunAsync(input, output);

        input.Send(Initialize);
        (await output.NextAsync(_patience))["result"].Should().NotBeNull("initialize is answered while the load runs");
        input.Send("""{"jsonrpc":"2.0","id":2,"method":"ping"}""");
        (await output.NextAsync(_patience))["id"]!.Value<int>().Should().Be(2);
        input.Send("""{"jsonrpc":"2.0","id":3,"method":"tools/list"}""");
        (await output.NextAsync(_patience))["result"]!["tools"]!.Should().HaveCount(5);
        tools.ToolSet.LoadingAtStart.Should().BeTrue("the load never finishes listing the corpus");

        input.Send("""{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"map","arguments":{}}}""");
        var waited = Inner(await output.NextAsync(_patience));
        waited["error"]!["code"]!.Value<string>().Should().Be(ErrorCodes.Timeout);
        waited["error"]!["message"]!.Value<string>().Should().Be(
            "Tool call 'map' waited 1 seconds for the corpus, which the server is still loading from DOCLENS_CORPUS_PATH");
        waited["error"]!["hint"]!.Value<string>().Should().Contain("DOCLENS_LOAD_TIMEOUT_SECONDS");
        connector.Lists.Should().Be(1, "the load was listing the corpus while the call waited");

        input.End();
        await run.WaitAsync(_patience);
        tools.ToolSet.LoadingAtStart.Should().BeFalse("the end of the input cut the load short");
        tools.IsLoaded.Should().BeFalse("nothing the load opened is left open");
    }

    /// <summary>
    /// A stop while a map waits for the load cuts the load short; the map, the call in progress, is then answered, with no
    /// corpus open, and the server closes.
    /// </summary>
    [Fact]
    public async Task AStopDuringTheStartupLoad_CutsItShort_AnswersTheCallInProgress_AndClosesEverything()
    {
        var connector = new FakeConnector(_corpus.Root) { BlockOnList = true };
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var tools = Tools(connector, op => op.Definition.Name == "map" ? new Entering(op, waiting) : op);
        using var server = Server(tools, TimeSpan.FromSeconds(60));
        using var stop = new CancellationTokenSource();
        var input = new Lines();
        var output = new Answers();
        var run = server.RunAsync(input, output, stop.Token);

        input.Send(Initialize);
        (await output.NextAsync(_patience))["result"].Should().NotBeNull();
        input.Send("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"map","arguments":{}}}""");
        await waiting.Task.WaitAsync(_patience);
        await UntilAsync(() => connector.Lists == 1);
        await stop.CancelAsync();

        Inner(await output.NextAsync(_patience))["error"]!["code"]!.Value<string>().Should().Be(ErrorCodes.CorpusNotLoaded,
            "the call in progress is answered, and the load it waited for was cut short");
        await run.WaitAsync(_patience);
        tools.ToolSet.LoadingAtStart.Should().BeFalse();
        tools.IsLoaded.Should().BeFalse();
    }

    /// <summary>
    /// A real server whose index another connection holds for writing, so its startup load waits on SQLite's thirty-second
    /// busy timeout: initialize is answered at once all the same, and once the index is let go the load goes on and the
    /// first tool call finds the corpus loaded.
    /// </summary>
    [Fact]
    public async Task ARealServerWhoseStartupLoadWaitsOnItsIndex_AnswersInitializeAtOnce_AndLoadsOnceTheIndexIsFree()
    {
        using var handbook = TestCorpus.CopyExample("handbook");
        using (var first = new ServerProcess(handbook.Root, handbook.DataDir))
        {
            await OneServerPerClientTests.InitializeAsync(first);
            await first.CloseAsync();
        }
        var index = Directory.GetFiles(OneServerPerClientTests.Folder(handbook), "index.build-*.db").Should().ContainSingle().Subject;
        using var writer = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = index, Pooling = false }.ConnectionString);
        writer.Open();
        var holding = writer.BeginTransaction(deferred: false);

        using var server = new ServerProcess(handbook.Root, handbook.DataDir);
        // Well inside the thirty seconds the load waits, so an answer that waited for the load does not come in time.
        var answer = await server.RequestAsync("initialize", TestCorpus.ParseJson(
            """{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"startup","version":"1"}}""")).WaitAsync(_patience);
        answer["result"].Should().NotBeNull("initialize is answered while the load waits for the index");
        holding.Rollback();
        holding.Dispose();
        writer.Close();

        var health = await server.CallAsync("health_check", new JObject());
        health["data"]!["corpus"]!["loaded"]!.Value<bool>().Should().BeTrue("the load goes on once the index is free");
        await server.CloseAsync();
        server.ExitCode.Should().Be(0);
    }

    /// <summary>A server's input as a client writes it, a line at a time, until the client ends it.</summary>
    private sealed class Lines : TextReader
    {
        private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();

        public void Send(string line) => _lines.Writer.TryWrite(line);

        public void End() => _lines.Writer.TryComplete();

        public override async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken) =>
            await _lines.Reader.WaitToReadAsync(cancellationToken) && _lines.Reader.TryRead(out var line) ? line : null;
    }

    /// <summary>A server's output as a client reads it, an answer at a time.</summary>
    private sealed class Answers : TextWriter
    {
        private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();

        public override Encoding Encoding => Encoding.UTF8;

        public override Task WriteLineAsync(string? value)
        {
            _lines.Writer.TryWrite(value ?? "");
            return Task.CompletedTask;
        }

        public async Task<JObject> NextAsync(TimeSpan patience) =>
            TestCorpus.ParseJson(await _lines.Reader.ReadAsync().AsTask().WaitAsync(patience));
    }

    /// <summary>An operation that says when a call to it has begun, before it waits for the corpus.</summary>
    private sealed class Entering : IToolOperation
    {
        private readonly IToolOperation _inner;
        private readonly TaskCompletionSource _entered;

        public Entering(IToolOperation inner, TaskCompletionSource entered)
        {
            _inner = inner;
            _entered = entered;
        }

        public ToolDefinition Definition => _inner.Definition;

        public Task<ToolResult> ExecuteAsync(IToolArguments args, CallBudget budget)
        {
            _entered.TrySetResult();
            return _inner.ExecuteAsync(args, budget);
        }
    }
}
