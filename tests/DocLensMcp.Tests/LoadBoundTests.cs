using DocLensMcp.Tests.Mcp;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// A load has its own bound, so a first load of 5,000 fresh documents does not run into the
// per-call DOCLENS_TIMEOUT_SECONDS: a load reads every document the index has not read yet, and a
// call reads what changed. load_corpus and the startup load are bounded by
// DOCLENS_LOAD_TIMEOUT_SECONDS, 600 seconds unless it is set.
public sealed class LoadBoundTests : IDisposable
{
    private readonly TestCorpus _handbook = TestCorpus.CopyExample("handbook");

    public void Dispose() => _handbook.Dispose();

    /// <summary>A clock on which every timer shorter than a minute has run out as it is made, and a longer one never does.</summary>
    private sealed class MinuteClock : TimeProvider
    {
        private readonly ManualTimeProvider _expired = new(expired: true);
        private readonly ManualTimeProvider _never = new();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            dueTime < TimeSpan.FromMinutes(1)
                ? _expired.CreateTimer(callback, state, dueTime, period)
                : _never.CreateTimer(callback, state, dueTime, period);
    }

    [Fact]
    public void TheLoadBound_IsSixHundredSeconds_UnlessSet()
    {
        DocLensConfig.Read(_ => null).LoadTimeoutSeconds.Should().Be(600);
        DocLensConfig.Read(n => n == "DOCLENS_LOAD_TIMEOUT_SECONDS" ? "1200" : null).LoadTimeoutSeconds.Should().Be(1200);
        var warnings = DocLensConfig.Read(n => n == "DOCLENS_LOAD_TIMEOUT_SECONDS" ? "soon" : null);
        warnings.LoadTimeoutSeconds.Should().Be(600);
        warnings.ConfigWarnings.Should().Equal("DOCLENS_LOAD_TIMEOUT_SECONDS='soon' is not a number; using 600");
    }

    /// <summary>
    /// On a clock where a call's thirty seconds have run out and a load's six
    /// hundred have not, load_corpus loads and map times out: the load is
    /// bounded by its own setting, and load_corpus does not time out with the rest.
    /// </summary>
    [Fact]
    public async Task LoadCorpus_IsBoundedByTheLoadTimeout_NotTheCallTimeout()
    {
        using var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow);
        var server = Composition.ServerForTests(_handbook.Config, tools: tools.ToolSet, time: new MinuteClock(), log: NullLog.Instance);
        var mcp = new McpHarnessOps(server);

        var load = await mcp.CallToolAsync("load_corpus", new JObject { ["corpusPath"] = _handbook.Root });
        var map = await mcp.CallToolAsync("map");

        load["success"]!.Value<bool>().Should().BeTrue($"a load runs under DOCLENS_LOAD_TIMEOUT_SECONDS: {load}");
        map["error"]!["code"]!.Value<string>().Should().Be("TIMEOUT", "a call runs under DOCLENS_TIMEOUT_SECONDS");
        map["error"]!["hint"]!.Value<string>().Should().Be("Raise DOCLENS_TIMEOUT_SECONDS, or narrow the request (a smaller limit). "
            + "Each source is committed as it is read, so the next call resumes a sync this one cut short, and load_corpus reads "
            + "the rest under DOCLENS_LOAD_TIMEOUT_SECONDS; a source two calls in a row ran out of time on is set aside until it changes "
            + "or load_corpus force reads it.");
    }

    /// <summary>A load that does run out says which setting bounds it.</summary>
    [Fact]
    public async Task ALoadThatRunsOut_NamesTheLoadSetting()
    {
        using var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow);
        var server = Composition.ServerForTests(_handbook.Config, tools: tools.ToolSet, time: new ManualTimeProvider(expired: true),
            log: NullLog.Instance);

        var load = await new McpHarnessOps(server).CallToolAsync("load_corpus", new JObject { ["corpusPath"] = _handbook.Root });

        load["error"]!["code"]!.Value<string>().Should().Be("TIMEOUT");
        load["error"]!["message"]!.Value<string>().Should().Be("Tool call 'load_corpus' exceeded the 600-second timeout");
        load["error"]!["hint"]!.Value<string>().Should().Be("Raise DOCLENS_LOAD_TIMEOUT_SECONDS: a load reads every document the index has not read yet. "
            + "Each source is committed as it is read, so calling load_corpus again resumes where this one stopped.");
    }
}
