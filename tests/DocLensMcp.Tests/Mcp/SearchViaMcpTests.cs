using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests.Mcp;

// search through the dispatcher: exact values over the wire plus the error paths. Read-only
// against the shared fixture.
public class SearchViaMcpTests : McpTestBase
{
    public SearchViaMcpTests(McpFixture fixture) : base(fixture) { }

    [Fact]
    public async Task Search_ReturnsRankedPassages_AlwaysBestEffort_StatingItsSize()
    {
        var inner = await CallAndGetEnvelopeAsync("search", new { query = "heartbeats" });
        var data = inner["data"]!;
        data["query"]!.Value<string>().Should().Be("heartbeats");
        var passage = data["passages"]!.Single();
        passage["key"]!.Value<string>().Should().Be("docs/workers.md#Workers / Heartbeats@1");
        passage["source"]!.Value<string>().Should().Be("docs/workers.md");
        passage["heading"]!.Value<string>().Should().Be("Workers / Heartbeats");
        passage["text"]!.Value<string>().Should().Be("A worker that misses three heartbeats is marked offline.");
        data["pointers"]!.Should().BeEmpty();

        inner["meta"]!["completeness"]!.Value<string>().Should().Be("best_effort");
        inner["meta"]!["reasons"]!.Values<string>().Should().Equal("search results are ranked, not exhaustive",
            "corpus-wide: 8 pieces have no vector, and none is made: bge-small-en-v1.5-f16.gguf is not downloaded yet; `doclens models` downloads it");
        inner["meta"]!["totalCount"]!.Value<int>().Should().Be(1);
        inner["meta"]!["size"]!["tokens"]!.Value<int>().Should().Be((inner.ToString(Newtonsoft.Json.Formatting.None).Length + 3) / 4,
            "the answer states its own size, one token per four of its characters");
        inner["meta"]!["size"]!["counted"]!.Value<string>().Should().Be("approximately: one token per 4 characters of this answer");
        inner["suggestedNextTools"]!.Values<string>().Should().Equal("get", "map");
    }

    [Fact]
    public async Task Search_Paginates()
    {
        var inner = await CallAndGetEnvelopeAsync("search", new { query = "job worker step", limit = 5 });
        inner["meta"]!["totalCount"]!.Value<int>().Should().Be(8);
        inner["meta"]!["returned"]!.Value<int>().Should().Be(5);
        // How many pieces were shown, the digests of the ranking and of the corpus's text, and a mark of each piece shown.
        var cursor = inner["meta"]!["nextCursor"]!.Value<string>()!;
        cursor.Should().MatchRegex("^5\\.[0-9a-f]{12}\\.[0-9a-f]{12}\\.[A-Za-z0-9_-]{34}$");
        var second = await CallAndGetEnvelopeAsync("search", new { query = "job worker step", limit = 5, cursor });
        second["meta"]!["returned"]!.Value<int>().Should().Be(3);
        second["meta"]!["nextCursor"]!.Type.Should().Be(JTokenType.Null);
    }

    [Fact]
    public async Task Search_MissingQuery_IsInvalidParams()
    {
        var message = await CallExpectingJsonRpcErrorAsync("search", new { limit = 5 }, -32602);
        message.Should().Be("Missing required parameter 'query' for tool 'search'");
    }

    [Fact]
    public async Task Search_EmptyQuery_IsAnInBandError()
    {
        var error = await CallAndGetErrorAsync("search", new { query = "---" }, ErrorCodes.InvalidParameter);
        error["message"]!.Value<string>().Should().Be("query must contain at least one word");
    }

    [Fact]
    public async Task Search_BadCursor_IsAnInBandError()
    {
        var error = await CallAndGetErrorAsync("search", new { query = "job", cursor = "nope" }, ErrorCodes.InvalidParameter);
        error["message"]!.Value<string>().Should().Be("Invalid cursor 'nope'");
        error["hint"]!.Value<string>().Should().Be("Pass back the nextCursor value from the previous page.");
    }
}
