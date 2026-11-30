using System.Text;
using System.Text.Json;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests.Mcp;

// Golden test for the tools/list wire response. The asset is the running
// server's answer; any change to a tool name, description or schema must
// update the asset deliberately, by capturing it again with:
//   printf '{"jsonrpc":"2.0","id":1,"method":"tools/list"}\n' | dotnet src/bin/Release/net10.0/doclens.dll 2>/dev/null | head -1
// It guards the registry against accidental drift.
public class ToolsListGoldenTests
{
    // The whole tool surface must stay terse enough for an agent to keep loaded.
    public const int MaxToolsListBytes = 16 * 1024;

    private static async Task<string> LiveToolsListJsonAsync()
    {
        var server = Composition.ServerForTests(new DocLensConfig(), toolCallTimeout: TimeSpan.FromSeconds(30));
        var response = await server.HandleRequestAsync("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}");
        response.Should().NotBeNull();
        return JsonSerializer.Serialize(response, Json.WireOptions);
    }

    [Fact]
    public async Task ToolsList_MatchesGoldenSnapshot()
    {
        var liveJson = await LiveToolsListJsonAsync();
        var goldenPath = Path.Combine(AppContext.BaseDirectory, "Mcp", "ToolsListGolden.json");
        File.Exists(goldenPath).Should().BeTrue("the golden asset must be copied to the test output directory");
        var goldenJson = File.ReadAllText(goldenPath).Trim();

        var live = TestCorpus.ParseJson(liveJson);
        var golden = TestCorpus.ParseJson(goldenJson);
        JToken.DeepEquals(live, golden).Should().BeTrue(
            "the tools/list response must match the golden snapshot exactly; re-capture the asset if the change is intentional. " +
            $"Live tool count: {live["result"]!["tools"]!.Count()}, golden tool count: {golden["result"]!["tools"]!.Count()}");
    }

    [Fact]
    public async Task ToolsList_HasExactlyFiveTools_InRegistryOrder()
    {
        var json = TestCorpus.ParseJson(await LiveToolsListJsonAsync());
        var names = json["result"]!["tools"]!.Select(t => t["name"]!.Value<string>()).ToList();
        names.Should().Equal("map", "search", "load_corpus", "get", "health_check");
    }

    [Fact]
    public async Task ToolsList_StaysUnderTheSizeCap()
    {
        var liveJson = await LiveToolsListJsonAsync();
        var bytes = Encoding.UTF8.GetByteCount(liveJson);
        bytes.Should().BeLessThanOrEqualTo(MaxToolsListBytes,
            "tool descriptions are for an agent choosing a tool, not documentation");
        // The bound in the other direction: the surface is not empty.
        bytes.Should().BeGreaterThan(2000, "five described tools cannot serialize smaller than this");
    }

    [Fact]
    public void EveryToolName_IsUniqueAndMcpCompliant()
    {
        var names = TestRegistry.Definitions.Select(d => d.Name).ToList();
        names.Should().OnlyHaveUniqueItems();
        foreach (var name in names)
            name.Should().MatchRegex("^[a-zA-Z0-9_-]{1,64}$");
    }
}
