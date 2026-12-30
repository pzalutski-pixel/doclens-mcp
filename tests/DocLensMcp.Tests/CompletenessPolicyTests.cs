using FluentAssertions;

namespace DocLensMcp.Tests;

/// <summary>
/// The application class every operation leans on, tested directly rather than through a tool:
/// the one completeness policy.
/// </summary>
public sealed class CompletenessPolicyTests : IAsyncLifetime
{
    private TestCorpus _corpus = null!;
    private TestTools _tools = null!;
    private CompletenessPolicy _policy = null!;

    public async Task InitializeAsync()
    {
        _corpus = TestCorpus.Copy();
        _tools = await _corpus.LoadedAsync();
        _policy = _tools.Completeness;
    }

    public Task DisposeAsync()
    {
        _tools.Dispose();
        _corpus.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public void ForCorpus_OnAVerifiedCorpus_IsCompleteWithNoReasons()
    {
        var meta = _policy.ForCorpus(verified: true);
        meta.Completeness.Should().Be(Completeness.Complete);
        meta.Reasons.Should().BeEmpty();
        meta.VerifiedAt.Should().Be("2026-09-18T12:00:00.000Z");
        meta.TotalCount.Should().BeNull();
        meta.Returned.Should().BeNull();
        meta.NextCursor.Should().BeNull();
    }

    [Fact]
    public void AnUnverifiedQuery_SaysSoInStrictMode()
    {
        var meta = _policy.ForCorpus(verified: false);
        meta.Completeness.Should().Be(Completeness.BestEffort);
        meta.Reasons.Should().Equal("the corpus was not verified against its sources during this query");
    }

    [Fact]
    public void ARankedOperation_IsNeverComplete()
    {
        var meta = _policy.Build(exactOperation: false, verifiedThisQuery: true);
        meta.Completeness.Should().Be(Completeness.BestEffort);
        meta.Reasons.Should().Equal("search results are ranked, not exhaustive",
            $"corpus-wide: 8 pieces have no vector, and none is made: bge-small-en-v1.5-f16.gguf is not downloaded yet; {ModelStore.Fetch} downloads it");
    }

    [Fact]
    public void PaginationFields_PassThroughUntouched()
    {
        var meta = _policy.Build(true, true, totalCount: 42, returned: 10, nextCursor: "10");
        meta.TotalCount.Should().Be(42);
        meta.Returned.Should().Be(10);
        meta.NextCursor.Should().Be("10");
        meta.Completeness.Should().Be(Completeness.Complete, "pagination is not incompleteness");
    }

    [Fact]
    public async Task ManualSync_ReplacesTheUnverifiedReasonWithItsOwn()
    {
        using var manual = new TestTools(_corpus.Config with { Sync = SyncMode.Manual }, () => TestCorpus.FixedNow);
        await manual.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None);

        var meta = manual.Completeness.ForCorpus(verified: false);
        meta.Reasons.Should().Equal(
            "sync mode is manual: the answer reflects the last load_corpus, not the sources on disk");
    }

    [Fact]
    public void ExactRetrieval_LeadsWithItsOwnReasonAndNeverMentionsRanking()
    {
        // get retrieves exactly and qualifies an answer that shows one of several sections: the
        // ranked-search reason must never be stated, so the policy never states it on this path.
        var meta = _policy.ForExactRetrieval(verifiedThisQuery: true, new[] { "the heading names 2 sections; the first of them is shown" }, "docs/scheduler.md");

        meta.Completeness.Should().Be(Completeness.BestEffort, "an answer that shows one of several is never complete");
        meta.Reasons.Should().Equal("the heading names 2 sections; the first of them is shown");

        // The corpus-level reasons still follow the caller's, in that order.
        _tools.Store.Execute("UPDATE sources SET failure = 'IOException: gone' WHERE id = 'notes/glossary.md'").Should().Be(1);
        _policy.ForExactRetrieval(true, new[] { "the first is shown" }, "docs/scheduler.md").Reasons.Should().Equal(
            "the first is shown",
            "corpus-wide: 1 source could not be read in the last sync: notes/glossary.md");
    }

    [Fact]
    public void NoCorpusLoaded_IsTheOneThingHealthCheckCanSay()
    {
        var meta = _policy.NoCorpusLoaded();
        meta.Completeness.Should().Be(Completeness.BestEffort);
        meta.Reasons.Should().Equal("no corpus is loaded");
        meta.VerifiedAt.Should().BeNull("nothing has been verified");
        meta.TotalCount.Should().BeNull();
    }
}
