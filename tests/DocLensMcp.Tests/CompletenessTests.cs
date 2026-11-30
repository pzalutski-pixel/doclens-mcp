using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// Each test plants one condition that must downgrade an answer and asserts the exact label and
// reason; the baseline asserts that an untouched corpus is complete with no reasons at all.
public sealed class CompletenessTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    private static async Task<JToken> MapMeta(TestTools service) =>
        TestCorpus.Meta(await service.MapAsync(CancellationToken.None));

    [Fact]
    public async Task AnUntouchedCorpus_IsCompleteWithNoReasons()
    {
        using var service = await _corpus.LoadedAsync();
        var map = await MapMeta(service);
        var get = TestCorpus.Meta(await service.GetAsync("docs/scheduler.md#Job Scheduler / Retries", null, CancellationToken.None));

        foreach (var meta in new[] { map, get })
        {
            meta["completeness"]!.Value<string>().Should().Be("complete");
            meta["reasons"]!.Should().BeEmpty();
            meta["verifiedAt"]!.Value<string>().Should().Be("2026-09-18T12:00:00.000Z", "sync stamps the fixed clock");
        }
    }

    /// <summary>
    /// Text a format could not read as written counts against every answer, since any answer may be
    /// missing what it held, and the reason says it is corpus-wide and counts each source once.
    /// </summary>
    [Fact]
    public async Task TwoSourcesWithFormatWarnings_StayCorpusWide_AndPluralizeTheReason()
    {
        using var service = await _corpus.LoadedAsync();
        _corpus.WriteSource("docs/bad-one.md", "---\ntitle: One\n\n# Bad one\n\nFront matter that never closes.\n");
        _corpus.WriteSource("docs/bad-two.md", "---\ntitle: Two\n\n# Bad two\n\nFront matter that never closes either.\n");

        var map = TestCorpus.ToJObject(await service.MapAsync(CancellationToken.None));

        map["data"]!["totals"]!["sourcesWithWarnings"]!.Value<int>().Should().Be(2);
        map["meta"]!["completeness"]!.Value<string>().Should().Be("best_effort");
        map["meta"]!["reasons"]!.Values<string>().Should().Equal(
            "corpus-wide: 2 sources have format warnings: part of their text could not be decoded or parsed as written");
    }

    [Fact]
    public async Task ManualSyncMode_IsNeverComplete()
    {
        using var manual = TestCorpus.Copy(sync: SyncMode.Manual);
        using var service = await manual.LoadedAsync();
        var meta = await MapMeta(service);
        meta["completeness"]!.Value<string>().Should().Be("best_effort");
        meta["reasons"]!.Values<string>().Should().Equal(
            "sync mode is manual: the answer reflects the last load_corpus, not the sources on disk");
    }

    [Fact]
    public async Task ManualMode_AnswersFromTheLastLoad_StrictModeSeesTheEdit()
    {
        using var manual = TestCorpus.Copy(sync: SyncMode.Manual);
        using var service = await manual.LoadedAsync();
        manual.DeleteSource("docs/workers.md");

        // Manual: the deleted file is still a document because nothing re-verified.
        var stale = TestCorpus.Data(await service.MapAsync(CancellationToken.None));
        stale["documents"]!.Select(d => d["source"]!.Value<string>()).Should().Contain("docs/workers.md", "manual mode answers from the last load");

        // Strict, same corpus and same index: the query verifies, and the gone file's sections are gone with it.
        using var strict = new TestTools(manual.Config with { Sync = SyncMode.Strict }, () => TestCorpus.FixedNow);
        TestCorpus.Data(await strict.LoadCorpusAsync(manual.Root, null, CancellationToken.None));
        var fresh = TestCorpus.Data(await strict.MapAsync(CancellationToken.None));
        fresh["documents"]!.Select(d => d["source"]!.Value<string>()).Should().NotContain("docs/workers.md", "strict mode read the removal");
        strict.Corpus.Units.LiveInSource("docs/workers.md").Should().BeEmpty("a removed document's sections are removed with it");
    }

    [Fact]
    public async Task HealthCheck_NeverClaimsComplete()
    {
        using var service = await _corpus.LoadedAsync();
        var meta = TestCorpus.Meta(await service.GetHealthCheckAsync(CancellationToken.None));
        meta["completeness"]!.Value<string>().Should().Be("best_effort");
        meta["reasons"]!.Values<string>().Should().Equal("the corpus was not verified against its sources during this query");
    }

    [Fact]
    public async Task VerificationFailure_IsAnErrorNotAnAnswer()
    {
        // A connector that lists fine at load time and then fails: strict mode must refuse to answer.
        var failing = new FailAfterFirstListConnector(_corpus.Root);
        using var service = _corpus.NewTools(connectorFactory: _ => failing);
        TestCorpus.Data(await service.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));

        var act = () => service.MapAsync(CancellationToken.None);
        var ex = await act.Should().ThrowAsync<VerificationFailedException>();
        ex.Which.Message.Should().Be("disk unreadable");
    }

    private sealed class FailAfterFirstListConnector : ISourceConnector
    {
        private readonly FileSystemConnector _inner;
        private int _lists;
        public FailAfterFirstListConnector(string root) { _inner = new FileSystemConnector(root, TestConnectors.Settings()); }
        public string Name => _inner.Name;
        public void Dispose() => _inner.Dispose();
        public Task<SourceListing> ListAsync(CancellationToken ct)
        {
            if (Interlocked.Increment(ref _lists) > 1)
                throw new IOException("disk unreadable");
            return _inner.ListAsync(ct);
        }
        public Task<DocumentPayload> FetchAsync(string id, CancellationToken ct) => _inner.FetchAsync(id, ct);
    }
}
