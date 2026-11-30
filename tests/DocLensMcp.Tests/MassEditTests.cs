using DocLensMcp.Tests.Mcp;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// A mass edit costs what it changes. A section's full-text row carries the section's own row id, so
// a section that goes is taken out of the full-text index by that id, never by scanning the whole
// index. And a call whose sync must read or remove more than half of what the listing names, or
// more than 500 documents, is reading the corpus again, as a load does: from the moment its diff
// says so it runs under the load's bound.
public sealed class MassEditTests : IDisposable
{
    private readonly TestCorpus _handbook = TestCorpus.CopyExample("handbook");

    public void Dispose() => _handbook.Dispose();

    /// <summary>
    /// A section's full-text row shares the section's row id through every way a
    /// section changes: written, rewritten, gone and back. A section that is gone
    /// has no row, and a search finds the rewritten text once.
    /// </summary>
    [Fact]
    public async Task EveryUnitsFullTextRow_CarriesTheUnitsRowid_ThroughEveryChange()
    {
        using var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow);
        TestCorpus.Data(await tools.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));
        _handbook.WriteSource("edits/a.md", "# One\n\nFirst words.\n\n# Two\n\nSecond words.\n");
        TestCorpus.Data(await tools.MapAsync(CancellationToken.None));
        _handbook.WriteSource("edits/a.md", "# One\n\nFirst words, rewritten.\n\n# Three\n\nThird words.\n");
        TestCorpus.Data(await tools.MapAsync(CancellationToken.None));
        _handbook.WriteSource("edits/a.md", "# One\n\nFirst words, rewritten.\n\n# Two\n\nSecond words again.\n");
        TestCorpus.Data(await tools.MapAsync(CancellationToken.None));

        tools.Store.Scalar<int>("SELECT count(*) FROM units u JOIN units_fts f ON f.rowid = u.rowid AND f.id = u.id WHERE u.state != 'removed'")
            .Should().Be(tools.Store.Scalar<int>("SELECT count(*) FROM units WHERE state != 'removed'"), "every live section's row is its own, by row id");
        tools.Store.Scalar<int>("SELECT count(*) FROM units_fts").Should().Be(tools.Store.Scalar<int>("SELECT count(*) FROM units WHERE state != 'removed'"),
            "a section that is gone has no row");
        TestCorpus.Data(await tools.SearchAsync("rewritten", null, null, CancellationToken.None))["passages"]!.Should().ContainSingle();
    }

    /// <summary>
    /// Sixty documents beside the handbook's four, loaded; then some of them
    /// rewritten, each read costing the one clock <paramref name="perRead"/>,
    /// and one call made over the wire with a call's bound of thirty seconds
    /// and a load's of six hundred.
    /// </summary>
    private async Task<JObject> CallAfterRewritingAsync(int rewritten, TimeSpan perRead)
    {
        for (var i = 0; i < 60; i++)
            _handbook.WriteSource($"many/d{i:D2}.md", $"# D {i}\n\nBody {i}.\n");
        var clock = new SteppedClock();
        var connector = new FakeConnector(_handbook.Root);
        var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow, connectorFactory: _ => connector);
        var mcp = new McpHarnessOps(Composition.ServerForTests(_handbook.Config, tools: tools.ToolSet, time: clock, log: NullLog.Instance));
        (await mcp.CallToolAsync("load_corpus", new JObject { ["corpusPath"] = _handbook.Root }))["success"]!.Value<bool>().Should().BeTrue();

        for (var i = 0; i < rewritten; i++)
            _handbook.WriteSource($"many/d{i:D2}.md", $"# D {i}\n\nBody {i}, on another branch.\n");
        connector.OnFetch = _ => clock.Advance(perRead);
        var answer = await mcp.CallToolAsync("map");
        tools.Dispose();
        return answer;
    }

    /// <summary>
    /// Forty of sixty-four documents rewritten, a second a read: forty seconds
    /// of reading, past a call's thirty and inside a load's six hundred, and
    /// the call answers rather than timing out at thirty.
    /// </summary>
    [Fact]
    public async Task ACallThatReadsMostOfTheCorpusAgain_IsBoundedAsALoadIs()
    {
        var map = await CallAfterRewritingAsync(40, TimeSpan.FromSeconds(1));

        map["success"]!.Value<bool>().Should().BeTrue($"forty of sixty-four documents is most of the corpus: {map}");
    }

    /// <summary>
    /// Twenty of sixty-four rewritten, two seconds a read: forty seconds again,
    /// but a third of the corpus, so the call keeps a call's bound and says
    /// which setting that is.
    /// </summary>
    [Fact]
    public async Task ACallThatReadsLessThanHalfTheCorpus_IsBoundedAsACallIs()
    {
        var map = await CallAfterRewritingAsync(20, TimeSpan.FromSeconds(2));

        map["error"]!["code"]!.Value<string>().Should().Be("TIMEOUT");
        map["error"]!["message"]!.Value<string>().Should().Be("Tool call 'map' exceeded the 30-second timeout");
        map["error"]!["hint"]!.Value<string>().Should().Be(CallHint);
    }

    /// <summary>What a call that timed out under a call's bound is told.</summary>
    private const string CallHint = "Raise DOCLENS_TIMEOUT_SECONDS, or narrow the request (a smaller limit). "
        + "Each source is committed as it is read, so the next call resumes a sync this one cut short, and load_corpus "
        + "reads the rest under DOCLENS_LOAD_TIMEOUT_SECONDS; a source two calls in a row ran out of time on is set aside until it "
        + "changes or load_corpus force reads it.";

    /// <summary>A call the load's bound covers that still runs out says it was bounded as a load, and which setting to raise.</summary>
    [Fact]
    public async Task ACallThatReadsMostOfTheCorpusAgain_AndRunsOut_NamesTheLoadSetting()
    {
        var map = await CallAfterRewritingAsync(40, TimeSpan.FromSeconds(20));

        map["error"]!["code"]!.Value<string>().Should().Be("TIMEOUT");
        map["error"]!["message"]!.Value<string>().Should().Be("Tool call 'map' exceeded the 600-second timeout");
        map["error"]!["hint"]!.Value<string>().Should().Be(
            "Raise DOCLENS_LOAD_TIMEOUT_SECONDS: this call read or removed more than half of the documents the listing names, "
            + "which is bounded as a load is. Each source is committed as it is read, so the next call, or load_corpus, resumes the sync.");
    }

    /// <summary>
    /// Documents that live in memory, each read costing the one clock what the test says: a corpus of
    /// thousands with no file written, so the count a sync reads is the only thing measured.
    /// </summary>
    private sealed class InMemoryConnector : ISourceConnector
    {
        private readonly Dictionary<string, (string Signal, string Text)> _documents = new(StringComparer.Ordinal);

        public InMemoryConnector(int count)
        {
            for (var i = 0; i < count; i++)
                _documents[$"m/d{i:D4}.md"] = ("v1", $"# D {i}\n\nBody {i}.\n");
        }

        public Action? OnFetch { get; set; }

        public string Name => "memory";

        public void Rewrite(int count)
        {
            foreach (var id in _documents.Keys.Take(count).ToList())
                _documents[id] = ("v2", _documents[id].Text.Replace("Body", "Rewritten body", StringComparison.Ordinal));
        }

        public Task<SourceListing> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult(SourceListing.Of(_documents.Select(d => new SourceItem(d.Key, d.Value.Signal, "text/markdown", null)).ToList()));

        public Task<DocumentPayload> FetchAsync(string id, CancellationToken cancellationToken)
        {
            OnFetch?.Invoke();
            var (signal, text) = _documents[id];
            return Task.FromResult(new DocumentPayload(id, signal, "text/markdown", System.Text.Encoding.UTF8.GetBytes(text), null,
                TestCorpus.FixedNow));
        }

        public void Dispose() { }
    }

    /// <summary>Two thousand documents loaded, <paramref name="rewritten"/> of them rewritten, a tenth of a second a read unless the test says, and one call.</summary>
    private async Task<JObject> CallAfterRewritingManyAsync(int rewritten, double secondsPerRead = 0.1)
    {
        var clock = new SteppedClock();
        var connector = new InMemoryConnector(2000);
        using var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow, connectorFactory: _ => connector);
        var mcp = new McpHarnessOps(Composition.ServerForTests(_handbook.Config, tools: tools.ToolSet, time: clock, log: NullLog.Instance));
        (await mcp.CallToolAsync("load_corpus", new JObject { ["corpusPath"] = _handbook.Root }))["success"]!.Value<bool>().Should().BeTrue();

        connector.Rewrite(rewritten);
        connector.OnFetch = () => clock.Advance(TimeSpan.FromSeconds(secondsPerRead));
        return await mcp.CallToolAsync("map");
    }

    /// <summary>
    /// A call the load's bound covers that still runs out names the rule that widened it: 501 of 2,000
    /// documents at two seconds a read is more than 500 but only a quarter of the corpus, so the hint
    /// names the 500, not "most of the corpus".
    /// </summary>
    [Fact]
    public async Task ACallThatReadsMoreThanFiveHundredDocuments_AndRunsOut_NamesThatRule()
    {
        var map = await CallAfterRewritingManyAsync(501, secondsPerRead: 2);

        map["error"]!["code"]!.Value<string>().Should().Be("TIMEOUT");
        map["error"]!["message"]!.Value<string>().Should().Be("Tool call 'map' exceeded the 600-second timeout");
        map["error"]!["hint"]!.Value<string>().Should().Be(
            "Raise DOCLENS_LOAD_TIMEOUT_SECONDS: this call read or removed more than 500 documents, which is bounded as a load is. "
            + "Each source is committed as it is read, so the next call, or load_corpus, resumes the sync.");
    }

    /// <summary>
    /// 501 of 2,000 documents rewritten: a quarter of the corpus, and fifty
    /// seconds of reading, past a call's thirty. More than 500 documents is a
    /// load's work however large the corpus, so the call is bounded as a load.
    /// </summary>
    [Fact]
    public async Task ACallThatReadsMoreThanFiveHundredDocuments_IsBoundedAsALoadIs()
    {
        var map = await CallAfterRewritingManyAsync(501);

        map["success"]!.Value<bool>().Should().BeTrue($"501 documents is a load's work: {map}");
    }

    /// <summary>500 of 2,000: neither most of the corpus nor more than 500, so the call keeps a call's bound and says so.</summary>
    [Fact]
    public async Task ACallThatReadsFiveHundredOfTwoThousand_IsBoundedAsACallIs()
    {
        var map = await CallAfterRewritingManyAsync(500);

        map["error"]!["code"]!.Value<string>().Should().Be("TIMEOUT");
        map["error"]!["hint"]!.Value<string>().Should().Be(CallHint);
    }
}
