using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests.Mcp;

/// <summary>
/// The JSON-RPC protocol mechanics of <see cref="McpServer"/>: framing, request ids, notifications,
/// the legacy handshake and the stateless 2026-07-28 era, and the seams that make the timeout and
/// internal-error paths deterministic. Every test builds its own server, so none depends on or
/// disturbs the shared "McpServer collection" fixture, over a data folder of its own, so a health_check
/// reads no model file outside it.
/// </summary>
public sealed class McpServerTests : IDisposable
{
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "doclens-tests", "server-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dataDir))
            Directory.Delete(_dataDir, recursive: true);
    }

    /// <summary>The default settings over this test's own data folder.</summary>
    private DocLensConfig NoCorpusConfig => new() { DataDir = _dataDir };

    // The version the server publishes is the assembly's, to three parts.
    private static readonly string _serverVersion =
        typeof(McpServer).Assembly.GetName().Version!.ToString(3);

    private const string ServerInfoMetaKey = "io.modelcontextprotocol/serverInfo";

    // The three answering tools and the two infrastructure tools, in the order ToolRegistry
    // declares them. None of them may be renamed, dropped or reordered relative to one another.
    private static readonly string[] _answeringAndInfrastructureTools =
    {
        "map", "search", "load_corpus", "get", "health_check"
    };

    private static List<string> PublishedToolNames(JObject result)
    {
        result["tools"].Should().NotBeNull("tools/list answers with a tools array");
        return ((JArray)result["tools"]!).Select(t => t["name"]!.Value<string>()!).ToList();
    }

    private static void AssertPublishedSurfaceIsTheRegistry(List<string> published)
    {
        published.Should().Equal(TestRegistry.Definitions.Select(d => d.Name),
            "tools/list publishes exactly the registry, in registry order — a tool cannot be published without a definition");
        published.Where(_answeringAndInfrastructureTools.Contains).Should().Equal(_answeringAndInfrastructureTools);
        published.Should().OnlyHaveUniqueItems("MCP tool names are the dispatch key");
    }

    private McpServer NoCorpusServer(DocLensConfig? config = null, TimeProvider? time = null, ToolSet? tools = null) =>
        Composition.ServerForTests(config ?? NoCorpusConfig, tools, toolCallTimeout: TimeSpan.FromSeconds(30), time: time);

    /// <summary>Sends one raw line and insists on a response, so a missing one fails rather than passing silently.</summary>
    private static async Task<JObject> SendAsync(McpServer server, string requestJson)
    {
        var response = await new McpHarnessOps(server).SendAsync(requestJson);
        response.Should().NotBeNull($"a request carrying an id must produce a response; request was {requestJson}");
        response!["jsonrpc"].Should().NotBeNull("every response carries the protocol tag");
        response["jsonrpc"]!.Value<string>().Should().Be("2.0");
        return response;
    }

    private static Task<JObject?> SendRawAsync(McpServer server, string requestJson) =>
        new McpHarnessOps(server).SendAsync(requestJson);

    private static JToken ErrorOf(JObject response, int expectedCode)
    {
        response["error"].Should().NotBeNull($"expected a JSON-RPC error; got {response}");
        response["error"]!["code"].Should().NotBeNull("a JSON-RPC error carries a numeric code");
        response["error"]!["code"]!.Value<int>().Should().Be(expectedCode);
        return response["error"]!;
    }

    private static JObject ResultOf(JObject response)
    {
        response["error"].Should().BeNull($"expected a result, not an error; got {response}");
        response["result"].Should().NotBeNull($"expected a result envelope; got {response}");
        return (JObject)response["result"]!;
    }

    /// <summary>Unwraps result.content[0].text — the inner doclens envelope.</summary>
    private static JObject InnerEnvelope(JObject response)
    {
        var result = ResultOf(response);
        result["content"].Should().NotBeNull("a tool call wraps its answer in result.content[]");
        var content = (JArray)result["content"]!;
        content.Count.Should().Be(1, "doclens returns exactly one text content entry");
        content[0]["type"].Should().NotBeNull();
        content[0]["type"]!.Value<string>().Should().Be("text");
        content[0]["text"].Should().NotBeNull();
        return TestCorpus.ParseJson(content[0]["text"]!.Value<string>()!);
    }

    // ---- Framing and ids --------------------------------------------------

    [Fact]
    public async Task MalformedJson_IsAParseErrorWithANullId()
    {
        var response = await SendAsync(NoCorpusServer(), "not json at all");
        var error = ErrorOf(response, -32700);
        error["message"].Should().NotBeNull();
        error["message"]!.Value<string>().Should().StartWith("Parse error: ",
            "the deserializer's complaint is appended so a client can see what broke");
        response["id"].Should().NotBeNull("the id key is present and explicitly null");
        response["id"]!.Type.Should().Be(JTokenType.Null, "an unparseable request has no recoverable id");
    }

    [Fact]
    public async Task IdThatIsAnObject_IsAnInvalidRequest()
    {
        var response = await SendAsync(NoCorpusServer(), """{"jsonrpc":"2.0","id":{"a":1},"method":"ping"}""");
        var error = ErrorOf(response, -32600);
        error["message"].Should().NotBeNull();
        error["message"]!.Value<string>().Should().Be("Invalid Request: id must be a string, number, or null");
        response["id"]!.Type.Should().Be(JTokenType.Null, "the offending id cannot be echoed back");
    }

    [Fact]
    public async Task MissingMethod_WithAnId_IsAnInvalidRequest()
    {
        var response = await SendAsync(NoCorpusServer(), """{"jsonrpc":"2.0","id":5}""");
        ErrorOf(response, -32600)["message"]!.Value<string>().Should().Be("Invalid Request: missing or non-string method");
        response["id"].Should().NotBeNull();
        response["id"]!.Value<long>().Should().Be(5, "the id is known, so it is echoed");
    }

    [Fact]
    public async Task MissingMethod_WithoutAnId_IsAnsweredWithSilence()
    {
        // JSON-RPC 2.0 §4.3: a notification never gets a response, not even an error.
        var response = await SendRawAsync(NoCorpusServer(), """{"jsonrpc":"2.0"}""");
        response.Should().BeNull();
    }

    [Fact]
    public async Task Notification_ToolsList_IsAnsweredWithSilence()
    {
        var response = await SendRawAsync(NoCorpusServer(), """{"jsonrpc":"2.0","method":"tools/list"}""");
        response.Should().BeNull("a request without an id is a notification, even for a method that has a result");
    }

    [Fact]
    public async Task Notification_Initialized_IsAnsweredWithSilence()
    {
        var response = await SendRawAsync(NoCorpusServer(), """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        response.Should().BeNull();
    }

    [Fact]
    public async Task UnknownMethod_WithAnId_IsMethodNotFound()
    {
        var response = await SendAsync(NoCorpusServer(), """{"jsonrpc":"2.0","id":6,"method":"foo/bar"}""");
        ErrorOf(response, -32601)["message"]!.Value<string>().Should().Be("Method not found: foo/bar");
    }

    [Fact]
    public async Task RequestId_NumericAndString_BothRoundTripUnchanged()
    {
        var server = NoCorpusServer();
        var numeric = await SendAsync(server, """{"jsonrpc":"2.0","id":42,"method":"ping"}""");
        numeric["id"].Should().NotBeNull();
        numeric["id"]!.Value<long>().Should().Be(42);

        var text = await SendAsync(server, """{"jsonrpc":"2.0","id":"abc","method":"ping"}""");
        text["id"].Should().NotBeNull();
        text["id"]!.Type.Should().Be(JTokenType.String, "a string id must not be coerced to a number");
        text["id"]!.Value<string>().Should().Be("abc");
    }

    [Fact]
    public async Task ByteOrderMark_BeforeTheRequest_IsStripped()
    {
        // Windows PowerShell 5.1 prefixes piped input with a UTF-8 BOM.
        var bom = ((char)0xFEFF).ToString();
        var response = await SendAsync(NoCorpusServer(), bom + """{"jsonrpc":"2.0","id":13,"method":"ping"}""");
        var result = ResultOf(response);
        result.Count.Should().Be(0, "ping answers with an empty result object");
        response["id"]!.Value<long>().Should().Be(13);
    }

    /// <summary>
    /// A member the envelope writes twice is an Invalid Request, answered with the request's id when
    /// every <c>id</c> member names the same one, and with a null id when two name different requests.
    /// </summary>
    [Fact]
    public async Task AMemberWrittenTwiceInTheEnvelope_IsAnInvalidRequest_ForTheRequestsId()
    {
        var server = NoCorpusServer();

        var id = await SendAsync(server, """{"jsonrpc":"2.0","id":7,"method":"ping","id":7}""");
        var method = await SendAsync(server, """{"jsonrpc":"2.0","id":"a","method":"ping","method":"tools/list"}""");
        var twoIds = await SendAsync(server, """{"jsonrpc":"2.0","id":7,"method":"ping","id":8}""");

        ErrorOf(id, -32600)["message"]!.Value<string>().Should().Be("Invalid Request: 'id' is written twice");
        id["id"]!.Value<long>().Should().Be(7);
        ErrorOf(method, -32600)["message"]!.Value<string>().Should().Be("Invalid Request: 'method' is written twice");
        method["id"]!.Value<string>().Should().Be("a");
        ErrorOf(twoIds, -32600);
        twoIds["id"]!.Type.Should().Be(JTokenType.Null, "two ids name no one request to answer");
        (await SendRawAsync(server, """{"jsonrpc":"2.0","method":"ping","method":"ping"}""")).Should().BeNull(
            "a notification is never answered, not even for a member written twice");
    }

    /// <summary>
    /// A member written twice inside <c>params</c>, in a tool's arguments at any depth, is Invalid
    /// params for the request's id, naming where it is.
    /// </summary>
    [Fact]
    public async Task AMemberWrittenTwiceInTheArguments_IsInvalidParams_ForTheRequestsId()
    {
        var server = NoCorpusServer();

        var flat = await SendAsync(server,
            """{"jsonrpc":"2.0","id":11,"method":"tools/call","params":{"name":"map","arguments":{"detail":"full","detail":"concise"}}}""");
        var deep = await SendAsync(server,
            """{"jsonrpc":"2.0","id":12,"method":"tools/call","params":{"name":"search","arguments":{"query":"q","terms":[{"text":"a"},{"text":"b","text":"c"}]}}}""");

        ErrorOf(flat, -32602)["message"]!.Value<string>().Should().Be("Invalid params: 'params.arguments.detail' is written twice");
        flat["id"]!.Value<long>().Should().Be(11);
        ErrorOf(deep, -32602)["message"]!.Value<string>().Should().Be("Invalid params: 'params.arguments.terms[1].text' is written twice");
        deep["id"]!.Value<long>().Should().Be(12);
    }

    // ---- tools/call parameter validation ----------------------------------

    [Fact]
    public async Task ToolsCall_WithoutAName_IsInvalidParams()
    {
        var response = await SendAsync(NoCorpusServer(), """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{}}""");
        ErrorOf(response, -32602)["message"]!.Value<string>().Should().Be("Invalid params: missing tool name");
    }

    [Fact]
    public async Task ToolsCall_WithNonObjectArguments_IsInvalidParams()
    {
        var response = await SendAsync(NoCorpusServer(),
            """{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"map","arguments":"oops"}}""");
        ErrorOf(response, -32602)["message"]!.Value<string>().Should().Be("Parameter 'arguments' for tool 'map' must be an object");
    }

    /// <summary>
    /// An argument a tool does not have would change nothing about its answer, so the call is refused, naming it and the
    /// arguments the tool has; one of another case is another argument.
    /// </summary>
    [Theory]
    [InlineData("search", "{'query':'x','folder':'docs'}", "Unknown parameter 'folder' for tool 'search', which takes query, path, limit, cursor")]
    [InlineData("get", "{'Key':'a.md'}", "Unknown parameter 'Key' for tool 'get', which takes key, maxChars")]
    [InlineData("map", "{'':1}", "Unknown parameter '' for tool 'map', which takes path, detail, cursor")]
    [InlineData("health_check", "{'verbose':true}", "Unknown parameter 'verbose' for tool 'health_check', which takes none")]
    public async Task ToolsCall_WithAnArgumentTheToolDoesNotHave_IsInvalidParams(string tool, string arguments, string message)
    {
        var response = await SendAsync(NoCorpusServer(),
            $$$"""{"jsonrpc":"2.0","id":10,"method":"tools/call","params":{"name":"{{{tool}}}","arguments":{{{TestCorpus.Compact(arguments)}}}}}""");
        ErrorOf(response, -32602)["message"]!.Value<string>().Should().Be(message);
    }

    /// <summary>An argument that is null is an absent one, so it is refused by no name: some clients send every argument they know of.</summary>
    [Fact]
    public async Task ToolsCall_WithANullArgumentTheToolDoesNotHave_IsServed()
    {
        var response = await SendAsync(NoCorpusServer(),
            """{"jsonrpc":"2.0","id":11,"method":"tools/call","params":{"name":"health_check","arguments":{"verbose":null}}}""");
        response!["error"].Should().BeNull();
        response["result"]!["isError"].Should().BeNull();
    }

    [Fact]
    public async Task ToolsCall_WithAnUnknownTool_IsInvalidParams()
    {
        var response = await SendAsync(NoCorpusServer(),
            """{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"nope","arguments":{}}}""");
        ErrorOf(response, -32602)["message"]!.Value<string>().Should().Be("Unknown tool: nope");
    }

    // ---- Legacy era: initialize, ping, tools/list --------------------------

    [Theory]
    [InlineData("2025-11-25")]
    [InlineData("2025-06-18")]
    [InlineData("2025-03-26")]
    [InlineData("2024-11-05")]
    public async Task Initialize_EchoesEverySupportedHandshakeRevision(string requested)
    {
        var request = new JObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["method"] = "initialize",
            ["params"] = new JObject { ["protocolVersion"] = requested }
        }.ToString(Newtonsoft.Json.Formatting.None);

        var result = ResultOf(await SendAsync(NoCorpusServer(), request));
        result["protocolVersion"].Should().NotBeNull();
        result["protocolVersion"]!.Value<string>().Should().Be(requested);
    }

    [Theory]
    // An unsupported request and a missing one both fall back to the newest handshake revision.
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2023-01-01"}}""")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""")]
    public async Task Initialize_UnsupportedOrAbsentVersion_AnswersWithTheNewestRevision(string request)
    {
        var result = ResultOf(await SendAsync(NoCorpusServer(), request));
        result["protocolVersion"].Should().NotBeNull();
        result["protocolVersion"]!.Value<string>().Should().Be("2025-11-25",
            "2026-07-28 is the stateless modern era, never a handshake answer");
    }

    [Fact]
    public async Task Initialize_DeclaresToolsCapabilityServerIdentityAndInstructions()
    {
        var result = ResultOf(await SendAsync(NoCorpusServer(),
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}"""));

        result["capabilities"].Should().NotBeNull();
        result["capabilities"]!["tools"].Should().NotBeNull("the tools capability is advertised");
        ((JObject)result["capabilities"]!["tools"]!).Count.Should().Be(0, "the tools capability object carries no sub-flags");

        result["serverInfo"].Should().NotBeNull();
        result["serverInfo"]!["name"].Should().NotBeNull();
        result["serverInfo"]!["name"]!.Value<string>().Should().Be("doclens");
        result["serverInfo"]!["version"].Should().NotBeNull();
        result["serverInfo"]!["version"]!.Value<string>().Should().Be(_serverVersion);

        result["instructions"].Should().NotBeNull();
        var instructions = result["instructions"]!.Value<string>()!;
        instructions.Should().Contain("Call map first", "the agent is told which tool opens a session");
        instructions.Should().Contain("Sync mode is strict", "strict is the default sync mode");
    }

    [Fact]
    public async Task Initialize_UnderManualSync_SaysSoInTheInstructions()
    {
        var server = NoCorpusServer(NoCorpusConfig with { Sync = SyncMode.Manual });
        var result = ResultOf(await SendAsync(server,
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}"""));
        result["instructions"].Should().NotBeNull();
        var instructions = result["instructions"]!.Value<string>()!;
        instructions.Should().Contain("Sync mode is manual");
        instructions.Should().NotContain("Sync mode is strict");
    }

    [Fact]
    public async Task Ping_WithAnId_ReturnsAnEmptyResult()
    {
        var result = ResultOf(await SendAsync(NoCorpusServer(), """{"jsonrpc":"2.0","id":1,"method":"ping"}"""));
        result.Count.Should().Be(0, "ping's result is exactly {}");
    }

    [Fact]
    public async Task ToolsList_Legacy_PublishesTheRegistrySurfaceInRegistryOrder()
    {
        var result = ResultOf(await SendAsync(NoCorpusServer(), """{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""));
        AssertPublishedSurfaceIsTheRegistry(PublishedToolNames(result));
    }

    [Fact]
    public async Task ToolsList_Legacy_CarriesNoneOfTheModernEnvelopeFields()
    {
        var result = ResultOf(await SendAsync(NoCorpusServer(), """{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""));
        PublishedToolNames(result).Should().Contain(_answeringAndInfrastructureTools,
            "the legacy list is the same tool surface, only the envelope differs");
        result["resultType"].Should().BeNull("resultType belongs to the 2026-07-28 era only");
        result["_meta"].Should().BeNull("_meta serverInfo belongs to the 2026-07-28 era only");
        result["ttlMs"].Should().BeNull("cache hints belong to the 2026-07-28 era only");
        result["cacheScope"].Should().BeNull();
    }

    [Fact]
    public async Task ToolsList_EveryToolNameMatchesTheMcpNamePattern()
    {
        var result = ResultOf(await SendAsync(NoCorpusServer(), """{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""));
        var names = PublishedToolNames(result);
        names.Should().Contain(_answeringAndInfrastructureTools);
        names.Count.Should().Be(TestRegistry.Definitions.Count);
        foreach (var name in names)
        {
            System.Text.RegularExpressions.Regex.IsMatch(name, "^[a-zA-Z0-9_-]{1,64}$")
                .Should().BeTrue($"tool name '{name}' must satisfy the MCP name pattern");
        }
    }

    [Fact]
    public async Task ToolsList_Annotations_SeparateReadOnlyToolsFromMutatingOnes()
    {
        var result = ResultOf(await SendAsync(NoCorpusServer(), """{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""));
        var tools = ((JArray)result["tools"]!).ToDictionary(t => t["name"]!.Value<string>()!);
        tools.Count.Should().Be(TestRegistry.Definitions.Count);
        var mutating = new[] { "load_corpus" };

        // Every published annotation must agree with the definition's ReadOnly
        // flag, so a tool added later cannot slip in with the wrong hint.
        foreach (var definition in TestRegistry.Definitions)
        {
            var published = tools[definition.Name]["annotations"];
            published.Should().NotBeNull($"'{definition.Name}' must publish annotations");
            published!["readOnlyHint"]!.Value<bool>().Should().Be(definition.ReadOnly,
                $"'{definition.Name}' declares ReadOnly = {definition.ReadOnly}");
        }

        foreach (var name in new[] { "map", "search", "get", "health_check" })
        {
            var annotations = tools[name]["annotations"];
            annotations.Should().NotBeNull($"'{name}' must publish annotations");
            annotations!["readOnlyHint"].Should().NotBeNull();
            annotations["readOnlyHint"]!.Value<bool>().Should().BeTrue($"'{name}' never mutates index state");
            annotations["destructiveHint"].Should().BeNull($"'{name}' is read-only, so destructiveHint is omitted");
        }

        foreach (var name in mutating)
        {
            var annotations = tools[name]["annotations"];
            annotations.Should().NotBeNull($"'{name}' must publish annotations");
            annotations!["readOnlyHint"].Should().NotBeNull();
            annotations["readOnlyHint"]!.Value<bool>().Should().BeFalse($"'{name}' writes to the index");
            annotations["destructiveHint"].Should().NotBeNull();
            annotations["destructiveHint"]!.Value<bool>().Should().BeFalse($"'{name}' writes but never destroys");
        }
    }

    // ---- Modern era (2026-07-28) ------------------------------------------

    [Fact]
    public async Task ServerDiscover_AnswersTheModernHandshakeProbe()
    {
        var result = ResultOf(await SendAsync(NoCorpusServer(),
            """{"jsonrpc":"2.0","id":2,"method":"server/discover","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28"}}}"""));

        result["resultType"].Should().NotBeNull();
        result["resultType"]!.Value<string>().Should().Be("complete");
        result["supportedVersions"].Should().NotBeNull();
        result["supportedVersions"]!.Values<string>().Should().Equal(
            "2026-07-28", "2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05");
        result["capabilities"].Should().NotBeNull();
        ((JObject)result["capabilities"]!["tools"]!).Count.Should().Be(0);
        result["instructions"].Should().NotBeNull();
        result["instructions"]!.Value<string>().Should().Contain("Call map first");
        result["ttlMs"].Should().NotBeNull();
        result["ttlMs"]!.Value<int>().Should().Be(3_600_000, "the tool surface is fixed for the life of the process");
        result["cacheScope"].Should().NotBeNull();
        result["cacheScope"]!.Value<string>().Should().Be("private");
        result["_meta"].Should().NotBeNull();
        result["_meta"]![ServerInfoMetaKey].Should().NotBeNull();
        result["_meta"]![ServerInfoMetaKey]!["name"]!.Value<string>().Should().Be("doclens");
        result["_meta"]![ServerInfoMetaKey]!["version"]!.Value<string>().Should().Be(_serverVersion);
    }

    [Fact]
    public async Task ServerDiscover_WithoutMeta_IsStillServedAsModern()
    {
        // server/discover is modern by definition: a probe that has not yet
        // learned the version must still get the discovery answer.
        var result = ResultOf(await SendAsync(NoCorpusServer(), """{"jsonrpc":"2.0","id":12,"method":"server/discover"}"""));
        result["resultType"]!.Value<string>().Should().Be("complete");
        result["supportedVersions"]!.Values<string>().Should().Equal(
            "2026-07-28", "2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05");
        result["cacheScope"]!.Value<string>().Should().Be("private");
    }

    [Fact]
    public async Task ModernToolsList_CarriesResultTypeCacheHintsAndServerInfo()
    {
        var result = ResultOf(await SendAsync(NoCorpusServer(),
            """{"jsonrpc":"2.0","id":3,"method":"tools/list","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28"}}}"""));

        result["resultType"].Should().NotBeNull();
        result["resultType"]!.Value<string>().Should().Be("complete");
        result["ttlMs"].Should().NotBeNull();
        result["ttlMs"]!.Value<int>().Should().Be(3_600_000);
        result["cacheScope"].Should().NotBeNull();
        result["cacheScope"]!.Value<string>().Should().Be("private");
        result["_meta"].Should().NotBeNull();
        result["_meta"]![ServerInfoMetaKey]!["name"]!.Value<string>().Should().Be("doclens");
        // The tool surface is identical in both eras; only the envelope differs.
        AssertPublishedSurfaceIsTheRegistry(PublishedToolNames(result));
    }

    [Fact]
    public async Task ModernToolsCall_HealthCheck_WrapsTheSameEnvelopeWithModernFields()
    {
        var response = await SendAsync(NoCorpusServer(),
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"health_check","arguments":{},"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28"}}}""");
        var result = ResultOf(response);
        result["resultType"].Should().NotBeNull();
        result["resultType"]!.Value<string>().Should().Be("complete");
        result["_meta"].Should().NotBeNull();
        result["_meta"]![ServerInfoMetaKey]!["name"]!.Value<string>().Should().Be("doclens");

        var inner = InnerEnvelope(response);
        inner["success"].Should().NotBeNull();
        inner["success"]!.Value<bool>().Should().BeTrue("health_check answers even with no corpus");
        inner["data"]!["corpus"]!["loaded"].Should().NotBeNull();
        inner["data"]!["corpus"]!["loaded"]!.Value<bool>().Should().BeFalse();
    }

    [Fact]
    public async Task ModernRequest_DeclaringALegacyVersion_IsRefusedWithTheSupportedList()
    {
        var response = await SendAsync(NoCorpusServer(),
            """{"jsonrpc":"2.0","id":10,"method":"tools/list","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2025-11-25"}}}""");
        var error = ErrorOf(response, -32022);
        error["message"]!.Value<string>().Should().Be("Unsupported protocol version");
        error["data"].Should().NotBeNull("a client must be told what it may ask for");
        error["data"]!["supported"]!.Values<string>().Should().Equal(
            "2026-07-28", "2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05");
        error["data"]!["requested"]!.Value<string>().Should().Be("2025-11-25",
            "a legacy revision in _meta is a client bug: legacy revisions arrive through initialize");
    }

    [Fact]
    public async Task ModernRequest_WithAnUnknownMethod_IsMethodNotFound()
    {
        var response = await SendAsync(NoCorpusServer(),
            """{"jsonrpc":"2.0","id":11,"method":"quux","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28"}}}""");
        ErrorOf(response, -32601)["message"]!.Value<string>().Should().Be("Method not found: quux");
    }

    // ---- In-band tool errors and the deterministic seams -------------------

    [Fact]
    public async Task ToolError_IsAResultWithIsError_NotAJsonRpcError()
    {
        var response = await SendAsync(NoCorpusServer(),
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"map","arguments":{}}}""");
        response["error"].Should().BeNull("a tool's own failure is in-band, never a JSON-RPC error");
        var result = ResultOf(response);
        result["isError"].Should().NotBeNull();
        result["isError"]!.Value<bool>().Should().BeTrue();

        var inner = InnerEnvelope(response);
        inner["success"]!.Value<bool>().Should().BeFalse();
        inner["error"]!["code"]!.Value<string>().Should().Be("CORPUS_NOT_LOADED");
        inner["error"]!["message"]!.Value<string>().Should().Be("No corpus is loaded");
        inner["error"]!["hint"]!.Value<string>().Should().Contain("load_corpus", "the hint names the recovery tool");
    }

    [Fact]
    public async Task CancelledToolCall_SurfacesAsATimeoutToolError()
    {
        // A clock that has already run out makes the timeout certain, with no timing race: the call starts out of time.
        var server = NoCorpusServer(time: new ManualTimeProvider(expired: true));
        var response = await SendAsync(server,
            """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"health_check","arguments":{}}}""");
        ResultOf(response)["isError"]!.Value<bool>().Should().BeTrue();
        var inner = InnerEnvelope(response);
        inner["success"]!.Value<bool>().Should().BeFalse();
        inner["error"]!["code"]!.Value<string>().Should().Be("TIMEOUT");
        inner["error"]!["message"]!.Value<string>().Should().Be("Tool call 'health_check' exceeded the 30-second timeout");
    }

    [Fact]
    public async Task UnhandledToolFault_SurfacesAsAnInternalErrorToolError()
    {
        // A defect inside a tool, composed in as a tool that throws.
        using var tools = new TestTools(NoCorpusConfig, operation: op => op.Definition.Name == "health_check"
            ? new FaultingOperation(op.Definition, new InvalidOperationException("boom"))
            : op);
        var server = NoCorpusServer(tools: tools.ToolSet);
        var response = await SendAsync(server,
            """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"health_check","arguments":{}}}""");
        ResultOf(response)["isError"]!.Value<bool>().Should().BeTrue();
        var inner = InnerEnvelope(response);
        inner["success"]!.Value<bool>().Should().BeFalse();
        inner["error"]!["code"]!.Value<string>().Should().Be("INTERNAL_ERROR");
        inner["error"]!["message"]!.Value<string>().Should().Be("Unhandled error executing tool: boom");
    }

    [Fact]
    public async Task SuccessfulToolCall_WrapsExactlyOneTextContentEntry()
    {
        using var corpus = TestCorpus.Copy();
        using var tools = corpus.NewTools();
        var server = Composition.ServerForTests(corpus.Config, toolCallTimeout: TimeSpan.FromSeconds(30), tools: tools.ToolSet);

        var request = new JObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 77,
            ["method"] = "tools/call",
            ["params"] = new JObject
            {
                ["name"] = "load_corpus",
                ["arguments"] = new JObject { ["corpusPath"] = corpus.Root }
            }
        }.ToString(Newtonsoft.Json.Formatting.None);

        var response = await SendAsync(server, request);
        response["id"]!.Value<long>().Should().Be(77);
        var result = ResultOf(response);
        result["isError"].Should().BeNull("a successful call omits isError entirely");
        ((JArray)result["content"]!).Count.Should().Be(1);
        result["content"]![0]!["type"]!.Value<string>().Should().Be("text");

        var inner = InnerEnvelope(response);
        inner["success"]!.Value<bool>().Should().BeTrue();
        inner["data"]!["connector"]!.Value<string>().Should().Be("filesystem");
        inner["data"]!["sync"]!["sourcesAdded"]!.Value<int>().Should().Be(4, "the fixture corpus has four Markdown sources");
    }

    // ---- Log level gate ----------------------------------------------------

    [Theory]
    [InlineData("Error", "Information", true)]
    [InlineData("Debug", "Information", false)]
    [InlineData("Debug", "Debug", true)]
    // An unrecognized configured level falls back to Information.
    [InlineData("Trace", "bogus", false)]
    [InlineData("Information", "bogus", true)]
    public void ShouldLog_ComparesSeverityAgainstTheConfiguredFloor(string messageLevel, string configuredLevel, bool expected)
    {
        McpServer.ShouldLog(messageLevel, configuredLevel).Should().Be(expected);
    }
}
