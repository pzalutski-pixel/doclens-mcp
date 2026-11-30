using System.Text.Json;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests.Mcp;

// Every answer states its size in its envelope: one token for every four characters of the answer as the client
// reads it, rounded up, the size counting its own digits; an error states none.
public sealed class AnswerSizeTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();
    private readonly TestTools _tools;
    private readonly McpServer _server;
    private long _id;

    public AnswerSizeTests()
    {
        _tools = new TestTools(_corpus.Config, () => TestCorpus.FixedNow);
        _server = Composition.ServerForTests(_corpus.Config, tools: _tools.ToolSet, toolCallTimeout: TimeSpan.FromSeconds(120),
            log: NullLog.Instance);
    }

    public void Dispose()
    {
        _tools.Dispose();
        _corpus.Dispose();
    }

    /// <summary>The text of a tool call's answer, exactly as a client reads it out of the JSON-RPC response.</summary>
    private async Task<string> AnswerTextAsync(string tool, JObject arguments)
    {
        var request = new JObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = Interlocked.Increment(ref _id),
            ["method"] = "tools/call",
            ["params"] = new JObject { ["name"] = tool, ["arguments"] = arguments }
        };
        var response = TestCorpus.ParseJson(JsonSerializer.Serialize(await _server.HandleRequestAsync(request.ToString(Newtonsoft.Json.Formatting.None)),
            Json.WireOptions));
        return response["result"]!["content"]![0]!["text"]!.Value<string>()!;
    }

    [Fact]
    public async Task EverySuccess_StatesItsSize_AsItsCharactersOverFour()
    {
        var calls = new (string Tool, JObject Arguments)[]
        {
            ("load_corpus", new JObject { ["corpusPath"] = _corpus.Root }),
            ("map", new JObject()),
            ("search", new JObject { ["query"] = "job worker step" }),
            ("get", new JObject { ["key"] = "docs/workers.md" }),
            ("get", new JObject { ["key"] = "docs/workers.md:1-3" }),
            ("health_check", new JObject())
        };

        foreach (var (tool, arguments) in calls)
        {
            var text = await AnswerTextAsync(tool, arguments);
            var size = TestCorpus.ParseJson(text)["meta"]!["size"]!;

            size["tokens"]!.Value<int>().Should().Be((text.Length + 3) / 4, $"{tool} states the size of the answer it is written in");
            size["counted"]!.Value<string>().Should().Be("approximately: one token per 4 characters of this answer");
        }
    }

    [Fact]
    public async Task AnError_StatesNoSize()
    {
        await AnswerTextAsync("load_corpus", new JObject { ["corpusPath"] = _corpus.Root });

        var error = TestCorpus.ParseJson(await AnswerTextAsync("get", new JObject { ["key"] = "docs/nope.md" }));

        error["success"]!.Value<bool>().Should().BeFalse();
        error.Properties().Select(p => p.Name).Should().Equal("success", "error");
    }

    /// <summary>The characters a string takes in an answer are those the wire writes for it, its escapes included.</summary>
    [Theory]
    [InlineData("plain words")]
    [InlineData("a \"quote\" and a \\ backslash")]
    [InlineData("a line\nfeed, a\ttab, a\rreturn, a\bbackspace and a\fform feed")]
    [InlineData("a \u0001 control character")]
    [InlineData("café, 中文, ‘quoted’ … done")]
    [InlineData("a face \U0001F600 beyond the plane")]
    [InlineData("")]
    public void AStringsCharacters_AreThoseTheWireWritesForIt(string text)
    {
        AnswerSize.Characters(text).Should().Be(JsonSerializer.Serialize(text, Json.WireOptions).Length);
    }

    [Fact]
    public void ANullsCharacters_AreThoseOfNull()
    {
        AnswerSize.Characters(null).Should().Be("null".Length);
        AnswerSize.TokensOf(0).Should().Be(0);
        AnswerSize.TokensOf(1).Should().Be(1);
        AnswerSize.TokensOf(4).Should().Be(1);
        AnswerSize.TokensOf(5).Should().Be(2);
    }
}
