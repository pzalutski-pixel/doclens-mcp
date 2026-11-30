using System.Text.RegularExpressions;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests.Mcp;

/// <summary>
/// load_corpus, get and health_check driven through the MCP dispatcher. load_corpus writes the
/// index, so every test owns a private fixture copy and data directory rather than joining the shared
/// "McpServer collection".
/// </summary>
public class InfrastructureToolsViaMcpTests
{
    /// <summary>One server over one private corpus copy, torn down together.</summary>
    private sealed class Wire : IDisposable
    {
        public TestCorpus Corpus { get; }
        private readonly TestTools _tools;
        public McpHarnessOps Ops { get; }

        public Wire()
        {
            Corpus = TestCorpus.Copy();
            _tools = Corpus.NewTools();
            Ops = new McpHarnessOps(Composition.ServerForTests(Corpus.Config, toolCallTimeout: TimeSpan.FromSeconds(60), tools: _tools.ToolSet));
        }

        public async Task<JToken> DataAsync(string tool, object? arguments = null)
        {
            var inner = await Ops.CallToolAsync(tool, arguments);
            inner["success"]!.Value<bool>().Should().BeTrue($"tool '{tool}' must succeed; got: {inner}");
            return inner["data"]!;
        }

        public async Task<JObject> EnvelopeAsync(string tool, object? arguments = null)
        {
            var inner = await Ops.CallToolAsync(tool, arguments);
            inner["success"]!.Value<bool>().Should().BeTrue($"tool '{tool}' must succeed; got: {inner}");
            return inner;
        }

        public async Task<JToken> ErrorAsync(string tool, object? arguments, string expectedCode)
        {
            var inner = await Ops.CallToolAsync(tool, arguments);
            inner["success"]!.Value<bool>().Should().BeFalse($"tool '{tool}' must fail; got: {inner}");
            inner["error"]!["code"].Should().NotBeNull("an error envelope carries a code");
            inner["error"]!["code"]!.Value<string>().Should().Be(expectedCode);
            return inner["error"]!;
        }

        public async Task<string> JsonRpcErrorAsync(string tool, object? arguments, int expectedCode)
        {
            try
            {
                var inner = await Ops.CallToolAsync(tool, arguments);
                throw new InvalidOperationException($"Expected JSON-RPC error {expectedCode} from '{tool}' but got: {inner}");
            }
            catch (McpJsonRpcException ex)
            {
                ex.Code.Should().Be(expectedCode, $"envelope: {ex.Envelope}");
                return ex.Envelope["error"]!["message"]!.Value<string>()!;
            }
        }

        /// <summary>load_corpus through the wire, as a client would open a session.</summary>
        public Task<JToken> LoadAsync() => DataAsync("load_corpus", new { corpusPath = Corpus.Root });

        public void Dispose()
        {
            _tools.Dispose();
            Corpus.Dispose();
        }
    }

    // ---- load_corpus -------------------------------------------------------

    [Fact]
    public async Task LoadCorpus_IndexesTheFixtureAndReportsWhatItAdded()
    {
        using var wire = new Wire();
        var envelope = await wire.EnvelopeAsync("load_corpus", new { corpusPath = wire.Corpus.Root });
        var data = envelope["data"]!;

        var corpusId = data["corpusId"]!.Value<string>()!;
        // The temp copy's folder is literally named "corpus"; the suffix is
        // eight hex characters of the path hash (DataDirectory.CorpusIdFor).
        Regex.IsMatch(corpusId, "^corpus-[0-9a-f]{8}$").Should().BeTrue($"corpusId '{corpusId}' must be slug + path hash");

        var corpusPath = data["corpusPath"]!.Value<string>()!;
        corpusPath.Should().Be(wire.Corpus.Root.Replace('\\', '/'));
        corpusPath.Should().NotContain("\\", "paths go out with forward slashes on every OS");

        var indexFile = data["indexFile"]!.Value<string>()!;
        indexFile.Should().EndWith($"/corpora/{corpusId}/{DataDirectory.IndexFileName(BuildIdentity.Current, PieceSizing.Approximate.Cut)}");
        indexFile.Should().StartWith(wire.Corpus.DataDir.Replace('\\', '/') + "/",
            "the index lives in the corpus's folder of the data directory, never inside the corpus");

        data["connector"]!.Value<string>().Should().Be("filesystem");
        data["sync"]!["sourcesChecked"]!.Value<int>().Should().Be(4);
        data["sync"]!["sourcesAdded"]!.Value<int>().Should().Be(4, "all four fixture documents are new");
        data["sync"]!["unitsAdded"]!.Value<int>().Should().Be(10);
        data["sync"]!["unitsRemoved"]!.Value<int>().Should().Be(0);
        data["counts"]!["sources"]!.Value<int>().Should().Be(4);
        data["counts"]!["units"]!.Value<int>().Should().Be(10);
        data["counts"]!["sourcesWithWarnings"]!.Value<int>().Should().Be(0);

        envelope["suggestedNextTools"]!.Values<string>().Should().Equal("map", "health_check");
    }

    [Fact]
    public async Task LoadCorpus_WithAnExplicitCorpusId_NamesTheIndexFile()
    {
        using var wire = new Wire();
        var data = await wire.DataAsync("load_corpus", new { corpusPath = wire.Corpus.Root, corpusId = "my-index" });
        data["corpusId"]!.Value<string>().Should().Be("my-index");
        data["indexFile"]!.Value<string>().Should().EndWith(
            $"/corpora/my-index/{DataDirectory.IndexFileName(BuildIdentity.Current, PieceSizing.Approximate.Cut)}");
    }

    [Fact]
    public async Task LoadCorpus_MissingDirectory_IsACorpusPathNotFoundToolError()
    {
        using var wire = new Wire();
        var missing = Path.Combine(wire.Corpus.Root, "no-such-folder");
        var error = await wire.ErrorAsync("load_corpus", new { corpusPath = missing }, ErrorCodes.CorpusPathNotFound);
        error["message"]!.Value<string>().Should().StartWith("Corpus directory not found: ");
        error["hint"]!.Value<string>().Should().Be(Composition.Connectors().WhatACorpusPathMayBe);
    }

    [Fact]
    public async Task LoadCorpus_WithoutCorpusPath_IsAJsonRpcInvalidParams()
    {
        using var wire = new Wire();
        var message = await wire.JsonRpcErrorAsync("load_corpus", new { }, -32602);
        message.Should().Be("Missing required parameter 'corpusPath' for tool 'load_corpus'");
    }

    // ---- get ---------------------------------------------------------------

    [Fact]
    public async Task Get_DocumentKey_ReturnsTheWholeDocumentAndItsUnits()
    {
        using var wire = new Wire();
        await wire.LoadAsync();

        var data = await wire.DataAsync("get", new { key = "docs/workers.md" });
        data["source"]!.Value<string>().Should().Be("docs/workers.md");
        data["title"]!.Value<string>().Should().Be("Workers");
        var units = (JArray)data["sections"]!;
        units.Count.Should().Be(3);
        units.Select(u => u["heading"]!.Value<string>()).Should().Equal(
            "Workers", "Workers / Capacity", "Workers / Heartbeats");
        units[1]["chars"]!.Value<int>().Should().Be(35, "'Each worker runs one job at a time.' is 35 characters");
        data["text"]!.Value<string>().Should().Contain("## Capacity", "the whole document is rebuilt with heading lines");
        data["truncated"]!.Value<bool>().Should().BeFalse();
    }

    [Fact]
    public async Task Get_HeadingKey_ReturnsTheUnit()
    {
        using var wire = new Wire();
        await wire.LoadAsync();

        // A trailing segment resolves when it is unique in the document.
        var data = await wire.DataAsync("get", new { key = "docs/scheduler.md#Retries" });
        data["source"]!.Value<string>().Should().Be("docs/scheduler.md");
        data["heading"]!.Value<string>().Should().Be("Job Scheduler / Retries");
        data["text"]!.Value<string>().Should().Be("A failed step is retried at most three times.");
        data["ambiguous"]!.Type.Should().Be(JTokenType.Null, "only one unit ends in '/ Retries'");
    }

    [Fact]
    public async Task Get_SpanKey_ReturnsTheExactSubstringOfTheUnit()
    {
        using var wire = new Wire();
        await wire.LoadAsync();

        var data = await wire.DataAsync("get", new { key = "docs/scheduler.md#Job Scheduler / Priorities@0-4" });
        data["heading"]!.Value<string>().Should().Be("Job Scheduler / Priorities");
        data["span"]!.Value<string>().Should().Be("Jobs", "characters 0..4 of the unit body");
        data["text"]!.Value<string>().Should().Be("Jobs are scheduled strictly by priority; ties break by submission time.");
    }

    [Fact]
    public async Task Get_UnknownSource_IsASourceNotFoundToolError()
    {
        using var wire = new Wire();
        await wire.LoadAsync();
        var error = await wire.ErrorAsync("get", new { key = "docs/nope.md" }, ErrorCodes.SourceNotFound);
        error["message"]!.Value<string>().Should().Be("No source 'docs/nope.md' in the corpus");
    }

    [Fact]
    public async Task Get_UnknownHeading_IsAUnitNotFoundToolError()
    {
        using var wire = new Wire();
        await wire.LoadAsync();
        var error = await wire.ErrorAsync("get", new { key = "docs/workers.md#Nope" }, ErrorCodes.UnitNotFound);
        error["message"]!.Value<string>().Should().Be("No heading 'Nope' in docs/workers.md");
        error["context"]!["headings"]!.Values<string>().Should().Equal(
            "Workers", "Workers / Capacity", "Workers / Heartbeats");
    }

    [Fact]
    public async Task Get_WithoutKey_IsAJsonRpcInvalidParams()
    {
        using var wire = new Wire();
        await wire.LoadAsync();
        var message = await wire.JsonRpcErrorAsync("get", new { }, -32602);
        message.Should().Be("Missing required parameter 'key' for tool 'get'");
    }

    // ---- health_check ------------------------------------------------------

    [Fact]
    public async Task HealthCheck_BeforeLoad_ReportsNoCorpusAndSaysWhyItIsBestEffort()
    {
        using var wire = new Wire();
        var envelope = await wire.EnvelopeAsync("health_check");
        var data = envelope["data"]!;

        data["server"]!["name"]!.Value<string>().Should().Be("doclens");
        data["server"]!["formats"]!.Values<string>().Should().Equal(
            new[] { "text/markdown", "text/plain", "text/html" },
            "what this build can read does not depend on what is open");
        data["corpus"]!["loaded"]!.Value<bool>().Should().BeFalse();
        data["corpus"]!["counts"].Should().BeNull("there is nothing to count without a corpus");
        data["corpus"]!["lastSync"].Should().BeNull("no corpus, no verification to cost anything");
        envelope["suggestedNextTools"]!.Values<string>().Should().Equal(new[] { "load_corpus" });
        envelope["meta"]!["completeness"]!.Value<string>().Should().Be("best_effort");
        envelope["meta"]!["reasons"]!.Values<string>().Should().Equal(new[] { "no corpus is loaded" });
    }

    [Fact]
    public async Task HealthCheck_AfterLoadAndACall_ReportsExactCounts()
    {
        using var wire = new Wire();
        await wire.LoadAsync();
        await wire.DataAsync("map");

        var data = await wire.DataAsync("health_check");
        data["corpus"]!["loaded"]!.Value<bool>().Should().BeTrue();
        data["corpus"]!["connector"]!.Value<string>().Should().Be("filesystem");
        // The last verification before this call is map's gate: four signals unmoved, so nothing is
        // opened and nothing changes.
        var lastSync = data["corpus"]!["lastSync"]!;
        lastSync["fetched"]!.Value<int>().Should().Be(0);
        lastSync["skipped"]!.Value<int>().Should().Be(4);
        lastSync["readUnchanged"]!.Value<int>().Should().Be(0);
        lastSync["added"]!.Value<int>().Should().Be(0);
        lastSync["changed"]!.Value<int>().Should().Be(0);
        lastSync["removed"]!.Value<int>().Should().Be(0);
        var counts = data["corpus"]!["counts"]!;
        counts["sources"]!.Value<int>().Should().Be(4);
        counts["units"]!.Value<int>().Should().Be(10);
        counts["sourcesWithWarnings"]!.Value<int>().Should().Be(0);

        data["sync"]!["mode"]!.Value<string>().Should().Be("strict");
        data["schemaVersion"]!.Value<int>().Should().Be(26);
    }
}
