using System.Text.RegularExpressions;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests.Mcp;

/// <summary>
/// What the server does when something below it breaks: which failures mean
/// "the sources could not be verified" and which are bugs, what a throw inside
/// the transport loop writes back, and what a failed auto-load leaves behind.
/// Every test builds its own server, so nothing here touches the shared
/// "McpServer collection" fixture.
/// </summary>
public class ServerFailureTests
{
    private static JObject Inner(JObject response)
    {
        response["error"].Should().BeNull($"a tool failure is in-band, never a JSON-RPC error; got {response}");
        response["result"].Should().NotBeNull($"expected a result envelope; got {response}");
        var content = (JArray)response["result"]!["content"]!;
        content.Count.Should().Be(1, "doclens returns exactly one text content entry");
        return TestCorpus.ParseJson(content[0]["text"]!.Value<string>()!);
    }

    private static async Task<JObject> LoadThroughMcpAsync(TestCorpus corpus, ToolSet tools)
    {
        var server = Composition.ServerForTests(corpus.Config, toolCallTimeout: TimeSpan.FromSeconds(30), tools: tools);
        var request = new JObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["method"] = "tools/call",
            ["params"] = new JObject
            {
                ["name"] = "load_corpus",
                ["arguments"] = new JObject { ["corpusPath"] = corpus.Root }
            }
        }.ToString(Newtonsoft.Json.Formatting.None);
        var response = await new McpHarnessOps(server).SendAsync(request);
        response.Should().NotBeNull("a request carrying an id must produce a response");
        return Inner(response!);
    }

    // ---- which failures mean "unverified" and which mean "bug" -------------

    /// <summary>
    /// A real <see cref="NullReferenceException"/>, raised by the runtime from a dereference. CA2201
    /// forbids throwing a reserved type, so the test plants the real thing rather than a look-alike.
    /// </summary>
    private static Exception ARealNullReferenceException()
    {
        try
        {
            object? nothing = null;
            return new InvalidOperationException(nothing!.ToString());
        }
        catch (NullReferenceException ex)
        {
            return ex;
        }
    }

    [Fact]
    public async Task AConnectorBug_IsAnInternalError_NotAVerificationFailure()
    {
        using var corpus = TestCorpus.Copy();
        var connector = new FakeConnector(corpus.Root) { ListFailure = ARealNullReferenceException };
        using var tools = corpus.NewTools(_ => connector);

        var inner = await LoadThroughMcpAsync(corpus, tools.ToolSet);

        inner["success"]!.Value<bool>().Should().BeFalse();
        inner["error"]!["code"]!.Value<string>().Should().Be("INTERNAL_ERROR",
            "a NullReferenceException is a defect in doclens, not a statement about the sources");
        inner["error"]!["message"]!.Value<string>().Should().StartWith("Unhandled error executing tool: ");
    }

    [Fact]
    public async Task AConnectorIoFailure_IsAVerificationFailure()
    {
        using var corpus = TestCorpus.Copy();
        var connector = new FakeConnector(corpus.Root) { ListFailure = () => new IOException("disk gone") };
        using var tools = corpus.NewTools(_ => connector);

        var inner = await LoadThroughMcpAsync(corpus, tools.ToolSet);

        inner["success"]!.Value<bool>().Should().BeFalse();
        inner["error"]!["code"]!.Value<string>().Should().Be("VERIFICATION_FAILED");
        inner["error"]!["message"]!.Value<string>().Should().Be(
            "Could not verify the corpus against its sources: disk gone");
    }

    /// <summary>
    /// A match timeout fires only on source text pathological enough that a bounded pattern gives up.
    /// That is a source doclens could not read within its bound, not a defect, so it fails that one
    /// source like any other unreadable source: the load answers and names the source.
    /// </summary>
    [Fact]
    public async Task ARegexThatTimesOutOnSourceText_IsThatSourcesFailure_NotTheCorpus()
    {
        using var corpus = TestCorpus.Copy();
        var connector = new FakeConnector(corpus.Root)
        {
            FailingFetchId = "docs/scheduler.md",
            FetchFailure = () => new RegexMatchTimeoutException("<p>a…a</p>", "(a+)+$", TimeSpan.FromSeconds(2)),
        };
        using var tools = corpus.NewTools(_ => connector);

        var inner = await LoadThroughMcpAsync(corpus, tools.ToolSet);

        inner["success"]!.Value<bool>().Should().BeTrue(
            "a pattern that gave up on a page is a page that could not be read, not a bug in doclens");
        inner["data"]!["sync"]!["sourcesFailed"]!.Value<int>().Should().Be(1);
        inner["meta"]!["completeness"]!.Value<string>().Should().Be("best_effort");
        inner["meta"]!["reasons"]!.Values<string>().Should().Equal(
            "corpus-wide: 1 source could not be read in the last sync: docs/scheduler.md");
    }

    // ---- a throw inside the read loop is answered, not swallowed -----------

    [Fact]
    public async Task AThrowWhileHandlingARequest_AnswersThatIdWithMinus32603_AndKeepsServing()
    {
        var reader = new StringReader(string.Join("\n",
            """{"jsonrpc":"2.0","id":7,"method":"ping"}""",
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            """{"jsonrpc":"2.0","id":"eight","method":"ping"}""") + "\n");
        var writer = new StringWriter();

        await new StdioTransport(new StderrLog("Error", () => TestCorpus.FixedNow, Console.Error)).RunAsync(reader, writer,
            _ => throw new InvalidOperationException("boom"), CancellationToken.None);

        var written = writer.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(TestCorpus.ParseJson).ToList();
        written.Count.Should().Be(2, "the notification is logged only; the two requests are both answered");

        written[0]["jsonrpc"]!.Value<string>().Should().Be("2.0");
        written[0]["id"]!.Value<long>().Should().Be(7, "the failed request's own id is echoed");
        written[0]["error"]!["code"]!.Value<int>().Should().Be(-32603);
        written[0]["error"]!["message"]!.Value<string>().Should().Be("Internal error: InvalidOperationException: boom",
            "the type names the failure; the stack stays on stderr");
        written[0]["error"]!["message"]!.Value<string>().Should().NotContain("   at ", "a stack trace is not a protocol message");

        written[1]["id"]!.Value<string>().Should().Be("eight",
            "the loop kept serving after the first throw, and a string id round-trips");
        written[1]["error"]!["code"]!.Value<int>().Should().Be(-32603);
    }

    [Fact]
    public async Task AThrowWhileHandlingANotification_WritesNothingToStdout()
    {
        var reader = new StringReader("""{"jsonrpc":"2.0","method":"notifications/cancelled"}""" + "\n");
        var writer = new StringWriter();

        await new StdioTransport(new StderrLog("Error", () => TestCorpus.FixedNow, Console.Error)).RunAsync(reader, writer,
            _ => throw new InvalidOperationException("boom"), CancellationToken.None);

        writer.ToString().Should().BeEmpty("JSON-RPC 2.0 §4.3: a notification never gets a response, not even an error");
    }

    /// <summary>
    /// Listing the tools is the router's own work, past the dispatcher: a tool whose schema cannot be
    /// serialized throws there, and the handler answers with the exception's type and message and no stack.
    /// </summary>
    [Fact]
    public async Task AThrowInsideTheRouter_IsAnsweredWithTheExceptionTypeAndNoStack()
    {
        using var corpus = TestCorpus.Copy();
        using var tools = new TestTools(corpus.Config, operation: op => op.Definition.Name == "health_check"
            ? new UnlistableOperation("health_check", new TimeoutException("router broke"))
            : op);
        var server = Composition.ServerForTests(corpus.Config, toolCallTimeout: TimeSpan.FromSeconds(30), tools: tools.ToolSet);

        var response = await new McpHarnessOps(server).SendAsync("""{"jsonrpc":"2.0","id":31,"method":"tools/list"}""");

        response.Should().NotBeNull();
        response!["id"]!.Value<long>().Should().Be(31);
        response["error"]!["code"]!.Value<int>().Should().Be(-32603);
        response["error"]!["message"]!.Value<string>().Should().Be("Internal error: TimeoutException: router broke");
    }

    // ---- a failed auto-load starts with no corpus, and says why ------------

    /// <summary>
    /// The auto-load bound is DOCLENS_LOAD_TIMEOUT_SECONDS on the tools' clock, and a clock whose
    /// timers have all run out fires it at once, so the blocked connector sees a cancelled token without
    /// real time passing. The whole path is proven: the bound applies, no corpus is left open, and
    /// health_check states the reason with the configured number in it.
    /// </summary>
    [Fact]
    public async Task AutoLoad_ThatBlocksPastTheTimeout_LeavesNoCorpus_AndHealthCheckSaysSo()
    {
        using var corpus = TestCorpus.Copy();
        var config = corpus.Config with { CorpusPath = corpus.Root };
        var connector = new FakeConnector(corpus.Root) { BlockOnList = true };
        using var tools = new TestTools(config, connectorFactory: _ => connector, time: new ManualTimeProvider(expired: true));
        var server = Composition.ServerForTests(config, toolCallTimeout: TimeSpan.FromSeconds(30), tools: tools.ToolSet);

        await server.AutoLoadCorpusAsync(CancellationToken.None);

        tools.IsLoaded.Should().BeFalse("a load that never verified leaves no corpus open");
        var inner = await new McpHarnessOps(server).CallToolAsync("health_check");
        inner["success"]!.Value<bool>().Should().BeTrue("health_check answers whether or not a corpus is loaded");
        inner["data"]!["corpus"]!["loaded"]!.Value<bool>().Should().BeFalse();
        inner["meta"]!["completeness"]!.Value<string>().Should().Be("best_effort");
        inner["meta"]!["reasons"]!.Values<string>().Should().Equal(
            "no corpus is loaded", "auto-load failed: timed out after 600s (DOCLENS_LOAD_TIMEOUT_SECONDS)");
        connector.Lists.Should().Be(1, "the connector was reached and then cancelled, not skipped");
    }

    [Fact]
    public async Task AutoLoad_OfAMissingDirectory_StatesTheToolsOwnReason()
    {
        using var corpus = TestCorpus.Copy();
        var missing = Path.Combine(corpus.Root, "nope");
        var config = corpus.Config with { CorpusPath = missing };
        using var tools = new TestTools(config, () => TestCorpus.FixedNow);
        var server = Composition.ServerForTests(config, toolCallTimeout: TimeSpan.FromSeconds(30), tools: tools.ToolSet);

        await server.AutoLoadCorpusAsync(CancellationToken.None);

        tools.IsLoaded.Should().BeFalse();
        var inner = await new McpHarnessOps(server).CallToolAsync("health_check");
        inner["meta"]!["reasons"]!.Values<string>().Should().Equal(
            "no corpus is loaded",
            $"auto-load failed: Corpus directory not found: {missing}");
    }

    /// <summary>
    /// What a user can write in DOCLENS_CORPUS_PATH that is no directory: every tool that needs a corpus says what is wrong
    /// with it and what to do, as the agent sees neither the setting nor the log.
    /// </summary>
    [Theory]
    [InlineData("gone", "Corpus directory not found: {base}/gone", "A corpus is a directory.")]
    [InlineData("corpus/docs/history.md", "The corpus path is a file, not a directory: {base}/corpus/docs/history.md", "Name the folder the file is in")]
    [InlineData("~/docs", "Corpus directory not found: ", "Only a shell reads '~' as the home folder")]
    [InlineData("docs-nowhere", "Corpus directory not found: ", "'docs-nowhere' is relative, and was looked for in the folder the server was started in")]
    [InlineData("https://docs.example.com/x", "No connector reads https://docs.example.com/x.", "A corpus is a directory.")]
    [InlineData("file:///srv/docs", "not a 'file' URL: file:///srv/docs.", "A corpus is a directory.")]
    public async Task WhyNoCorpusIsLoaded_IsInEveryToolsAnswer(string written, string what, string whatToDo)
    {
        using var corpus = TestCorpus.Copy();
        var parent = Path.GetDirectoryName(corpus.Root)!;
        var path = written is "gone" or "corpus/docs/history.md" ? Path.Combine(parent, written.Replace('/', Path.DirectorySeparatorChar)) : written;
        var config = corpus.Config with { CorpusPath = path };
        using var tools = new TestTools(config, () => TestCorpus.FixedNow);
        var ops = new McpHarnessOps(Composition.ServerForTests(config, tools: tools.ToolSet, log: NullLog.Instance));
        await tools.ToolSet.AutoLoadAsync(CancellationToken.None);

        foreach (var (tool, arguments) in new (string, object)[] { ("map", new { }), ("search", new { query = "broker" }), ("get", new { key = "a.md" }) })
        {
            var error = (await ops.CallToolAsync(tool, arguments))["error"]!;
            error["code"]!.Value<string>().Should().Be(ErrorCodes.CorpusNotLoaded);
            error["message"]!.Value<string>()!.Replace('\\', '/').Should().StartWith("No corpus is loaded: ")
                .And.Contain(what.Replace("{base}", parent.Replace('\\', '/'), StringComparison.Ordinal));
            error["hint"]!.Value<string>().Should().Contain(whatToDo).And.Contain($"DOCLENS_CORPUS_PATH is '{QuotedText.Of(path)}'")
                .And.Contain("restart the server").And.Contain("load_corpus");
        }

        (await ops.CallToolAsync("load_corpus", new { corpusPath = corpus.Root }))["success"]!.Value<bool>().Should().BeTrue();
        (await ops.CallToolAsync("map"))["success"]!.Value<bool>().Should().BeTrue("a corpus is loaded now, whatever stopped the first");
    }
}
