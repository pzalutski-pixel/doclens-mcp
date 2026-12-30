using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests.Mcp;

/// <summary>
/// map, the read-only overview an agent asks for first, driven through the MCP dispatcher, with
/// value-locked success paths and the in-band error code on the wire.
///
/// The fixture in this collection is SHARED and already loaded; every test here is read-only.
/// Nothing touches the corpus files.
/// </summary>
[Collection("McpServer collection")]
public class CoreToolsViaMcpTests : McpTestBase
{
    public CoreToolsViaMcpTests(McpFixture fixture) : base(fixture) { }

    // ---- map ---------------------------------------------------------------

    [Fact]
    public async Task Map_ListsEveryDocumentWithItsHeadingPaths()
    {
        var data = await CallAndGetDataAsync("map");

        data["documents"].Should().NotBeNull();
        var documents = (JArray)data["documents"]!;
        documents.Count.Should().Be(4);
        documents.Select(d => d["source"]!.Value<string>()).Should().Equal(
            "docs/history.md", "docs/scheduler.md", "docs/workers.md", "notes/glossary.md");

        var scheduler = documents[1];
        scheduler["title"]!.Value<string>().Should().Be("Job Scheduler");
        scheduler["headings"]!.Select(h => h["heading"]!.Value<string>()).Should().Equal(
            "Job Scheduler", "Job Scheduler / Reordering", "Job Scheduler / Priorities", "Job Scheduler / Retries");

        var glossary = documents[3];
        glossary["title"]!.Value<string>().Should().Be("glossary", "a document without an H1 is titled from its file name");
        glossary["headings"]!.Should().BeEmpty("notes/glossary.md has no headings at all");
    }

    [Fact]
    public async Task Map_ReportsCorpusTotalsAndSuggestsTheNextTools()
    {
        var envelope = await CallAndGetEnvelopeAsync("map");
        var data = envelope["data"]!;

        data["corpus"]!["sync"]!.Value<string>().Should().Be("strict");
        data["totals"]!["sources"]!.Value<int>().Should().Be(4);
        data["totals"]!["units"]!.Value<int>().Should().Be(10);
        data["totals"]!["sourcesWithWarnings"]!.Value<int>().Should().Be(0);

        envelope["meta"]!["totalCount"]!.Value<int>().Should().Be(4);
        envelope["meta"]!["nextCursor"]!.Type.Should().Be(JTokenType.Null);
        envelope["meta"]!["completeness"]!.Value<string>().Should().Be("complete");
        envelope["meta"]!["reasons"]!.Should().BeEmpty();
        envelope["suggestedNextTools"].Should().NotBeNull();
        envelope["suggestedNextTools"]!.Values<string>().Should().Equal("search", "get");
    }

    [Fact]
    public async Task Map_WithNoCorpusLoaded_IsACorpusNotLoadedToolError()
    {
        // A private server with no corpus shows map's missing-corpus error without
        // touching the shared fixture.
        var ops = new McpHarnessOps(Composition.ServerForTests(new DocLensConfig(), toolCallTimeout: TimeSpan.FromSeconds(30)));
        var inner = await ops.CallToolAsync("map");
        inner["success"]!.Value<bool>().Should().BeFalse();
        inner["error"]!["code"]!.Value<string>().Should().Be("CORPUS_NOT_LOADED");
        inner["error"]!["hint"]!.Value<string>().Should().Contain("load_corpus");
    }

    [Fact]
    public async Task Map_UnknownDetail_IsAnInvalidParameterToolError()
    {
        var error = await CallAndGetErrorAsync("map", new { detail = "everything" }, ErrorCodes.InvalidParameter);
        error["message"]!.Value<string>().Should().Be("Unknown detail 'everything'");
        error["hint"]!.Value<string>().Should().Be("Use headings, documents or folders, or leave it out for the deepest that fits.");
    }
}
