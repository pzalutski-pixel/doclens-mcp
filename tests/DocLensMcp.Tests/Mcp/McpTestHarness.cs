using System.Text.Json;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests.Mcp;

// Drives McpServer.HandleRequestAsync in-process the way a client would over
// the wire: builds the JSON-RPC envelope, unwraps result.content[0].text and
// parses the inner envelope. Owns a private fixture copy loaded through the
// load_corpus TOOL (so that path is itself wire-covered).
public sealed class McpFixture : IAsyncLifetime
{
    internal TestCorpus Corpus { get; private set; } = null!;
    internal McpServer Server { get; private set; } = null!;
    internal McpHarnessOps Ops { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        Corpus = TestCorpus.Copy();
        var tools = Corpus.NewTools();
        Server = Composition.ServerForTests(Corpus.Config, toolCallTimeout: TimeSpan.FromSeconds(120), tools: tools.ToolSet);
        Ops = new McpHarnessOps(Server);
        var load = await Ops.CallToolAsync("load_corpus", new { corpusPath = Corpus.Root });
        load["success"]!.Value<bool>().Should().BeTrue($"load_corpus must succeed at fixture setup; got {load}");
    }

    public Task DisposeAsync()
    {
        Server.Tools.Dispose();
        Corpus.Dispose();
        return Task.CompletedTask;
    }
}

[CollectionDefinition("McpServer collection")]
public class McpServerCollection : ICollectionFixture<McpFixture> { }

internal sealed class McpHarnessOps
{
    private readonly McpServer _server;
    private long _nextId = 1000;

    public McpHarnessOps(McpServer server) { _server = server; }

    /// <summary>Sends any raw JSON-RPC line and returns the parsed response envelope (null for notifications).</summary>
    public async Task<JObject?> SendAsync(string requestJson)
    {
        var response = await _server.HandleRequestAsync(requestJson);
        if (response == null)
            return null;
        return TestCorpus.ParseJson(JsonSerializer.Serialize(response, Json.WireOptions));
    }

    public async Task<JObject> CallToolAsync(string toolName, object? arguments = null)
    {
        var id = Interlocked.Increment(ref _nextId);
        var argumentsNode = arguments switch
        {
            null => new JObject(),
            JObject j => j,
            _ => TestCorpus.ParseJson(JsonSerializer.Serialize(arguments, Json.WireOptions))
        };
        var request = new JObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = "tools/call",
            ["params"] = new JObject { ["name"] = toolName, ["arguments"] = argumentsNode }
        };
        var envelope = await SendAsync(request.ToString(Newtonsoft.Json.Formatting.None));
        envelope.Should().NotBeNull($"tool '{toolName}' must return a response when called with a non-null id");
        envelope!["jsonrpc"]!.Value<string>().Should().Be("2.0");
        envelope["id"]!.Value<long>().Should().Be(id, "id must round-trip");

        if (envelope["error"] != null)
        {
            throw new McpJsonRpcException(
                envelope["error"]!["code"]!.Value<int>(),
                envelope["error"]!["message"]?.Value<string>() ?? "",
                envelope);
        }

        var content = envelope["result"]?["content"] as JArray;
        content.Should().NotBeNull($"tool '{toolName}' must wrap its response in result.content[]");
        content!.Count.Should().Be(1, "doclens returns exactly one text content entry");
        content[0]["type"]!.Value<string>().Should().Be("text");
        var innerText = content[0]["text"]!.Value<string>()!;
        var inner = TestCorpus.ParseJson(innerText);
        inner["success"].Should().NotBeNull($"tool '{toolName}' inner response must include a 'success' field");

        // The isError flag must agree with the inner envelope, in both directions.
        var isError = envelope["result"]!["isError"]?.Value<bool>() ?? false;
        isError.Should().Be(!inner["success"]!.Value<bool>(), "isError must mirror success:false exactly");
        return inner;
    }
}

public sealed class McpJsonRpcException : Exception
{
    public int Code { get; }
    public JObject Envelope { get; }
    public McpJsonRpcException(int code, string message, JObject envelope) : base($"JSON-RPC error {code}: {message}")
    {
        Code = code;
        Envelope = envelope;
    }
}

[Collection("McpServer collection")]
public abstract class McpTestBase
{
    protected McpFixture Fixture { get; }

    protected McpTestBase(McpFixture fixture) { Fixture = fixture; }

    protected Task<JObject> CallToolAsync(string toolName, object? arguments = null) => Fixture.Ops.CallToolAsync(toolName, arguments);

    protected async Task<JToken> CallAndGetDataAsync(string toolName, object? arguments = null)
    {
        var inner = await CallToolAsync(toolName, arguments);
        inner["success"]!.Value<bool>().Should().BeTrue($"tool '{toolName}' must succeed; got: {inner}");
        return inner["data"]!;
    }

    protected async Task<JObject> CallAndGetEnvelopeAsync(string toolName, object? arguments = null)
    {
        var inner = await CallToolAsync(toolName, arguments);
        inner["success"]!.Value<bool>().Should().BeTrue($"tool '{toolName}' must succeed; got: {inner}");
        return inner;
    }

    protected async Task<JToken> CallAndGetErrorAsync(string toolName, object? arguments, string expectedCode)
    {
        var inner = await CallToolAsync(toolName, arguments);
        inner["success"]!.Value<bool>().Should().BeFalse($"tool '{toolName}' must fail; got: {inner}");
        var error = inner["error"]!;
        error["code"].Should().NotBeNull("error must carry a code");
        error["code"]!.Value<string>().Should().Be(expectedCode);
        return error;
    }

    protected async Task<string> CallExpectingJsonRpcErrorAsync(string toolName, object? arguments, int expectedCode)
    {
        try
        {
            var inner = await CallToolAsync(toolName, arguments);
            throw new InvalidOperationException($"Expected JSON-RPC error {expectedCode} from '{toolName}' but the tool returned: {inner}");
        }
        catch (McpJsonRpcException ex)
        {
            ex.Code.Should().Be(expectedCode, $"JSON-RPC error code must match; envelope: {ex.Envelope}");
            return ex.Envelope["error"]!["message"]!.Value<string>()!;
        }
    }
}
