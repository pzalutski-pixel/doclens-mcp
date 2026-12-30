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

    private static IEnumerable<string?> Reasons(ToolResult answer) => TestCorpus.Meta(answer)["reasons"]!.Values<string>();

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
    /// Text a format could not read as written counts against an answer about the corpus, and the reason says it is
    /// corpus-wide, counts each source once and names them.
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
            "corpus-wide: 2 sources have format warnings (part of their text could not be decoded or parsed as written): docs/bad-one.md, docs/bad-two.md");
    }

    /// <summary>
    /// What is wrong with a document's text counts against an answer whose text comes from it, by a piece, a section, its
    /// lines or a passage, and against no other: an answer from a sound document is complete beside an unsound one.
    /// </summary>
    [Fact]
    public async Task ADocumentWithAFormatWarning_IsToldOfWhereTheAnswerComesFromIt_AndNowhereElse()
    {
        using var service = await _corpus.LoadedAsync();
        _corpus.WriteSource("docs/bad.md", "---\ntitle: Bad\n\n# Bad\n\nThe quokka's front matter never closes.\n");
        const string Told = "1 source has format warnings (part of its text could not be decoded or parsed as written): docs/bad.md";

        foreach (var key in new[] { "docs/bad.md", "docs/bad.md#Bad", "docs/bad.md#Bad@1", "docs/bad.md:4-6" })
            Reasons(await service.GetAsync(key, null, CancellationToken.None)).Should().Equal(new[] { Told }, $"{key} is of that document");
        Reasons(await service.SearchAsync("quokka", null, null, CancellationToken.None)).Should().Contain(Told);

        Reasons(await service.GetAsync("docs/workers.md", null, CancellationToken.None)).Should().BeEmpty();
        Reasons(await service.SearchAsync("heartbeats", null, null, CancellationToken.None)).Should().NotContain(r => r!.Contains("bad.md", StringComparison.Ordinal));
    }

    /// <summary>
    /// A search that says a word is in no document speaks of the whole corpus, so it tells of every document whose text could
    /// not all be read, and of those of types that are not read: the word may stand there.
    /// </summary>
    [Fact]
    public async Task ASearchThatMissesAWord_TellsOfWhateverCouldNotBeRead()
    {
        _corpus.WriteSource("docs/bad.md", "---\ntitle: Bad\n\n# Bad\n\nThe quokka's front matter never closes.\n");
        _corpus.WriteSource("docs/more.mdx", "The numbat.\n");
        using var service = await _corpus.LoadedAsync();

        foreach (var query in new[] { "numbat", "heartbeats numbat" })
        {
            Reasons(await service.SearchAsync(query, null, null, CancellationToken.None)).Should()
                .Contain(r => r!.StartsWith("corpus-wide: 1 source has format warnings", StringComparison.Ordinal) && r.EndsWith(": docs/bad.md", StringComparison.Ordinal))
                .And.Contain(r => r!.Contains("doclens does not read: 1 .mdx", StringComparison.Ordinal));
        }
        Reasons(await service.SearchAsync("heartbeats", null, null, CancellationToken.None)).Should()
            .NotContain(r => r!.StartsWith("corpus-wide: 1 ", StringComparison.Ordinal), "every word was found");
    }

    /// <summary>A page tells of a document whose piece it shows, though another page of the same search holds the rest.</summary>
    [Fact]
    public async Task APageOfASearch_TellsOfTheDocumentsItShows()
    {
        _corpus.WriteSource("docs/bad.md", "---\ntitle: Bad\n\n# Bad\n\nA quokka.\n");
        _corpus.WriteSource("docs/good.md", "# Quokka\n\nThe quokka, a quokka and one more quokka.\n");
        using var service = await _corpus.LoadedAsync();

        var first = await service.SearchAsync("quokka", 1, null, CancellationToken.None);
        TestCorpus.Data(first)["passages"]!.Single()["key"]!.Value<string>().Should().StartWith("docs/good.md");
        Reasons(first).Should().NotContain(r => r!.Contains("bad.md", StringComparison.Ordinal));
        Reasons(await service.SearchAsync("quokka", 1, TestCorpus.Meta(first)["nextCursor"]!.Value<string>(), CancellationToken.None))
            .Should().Contain(r => r!.EndsWith(": docs/bad.md", StringComparison.Ordinal));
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
        strict.Corpus.Units.InSource("docs/workers.md").Should().BeEmpty("a removed document's sections are removed with it");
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
