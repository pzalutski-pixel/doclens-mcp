using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// Search: FTS5 BM25 over the corpus's pieces, and words near misspelled ones, best first, paged by a cursor, always
// best_effort. The page shape, passages and pointers within the answer's size, is SearchPageTests'.
public sealed class SearchTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    private static Task<ToolResult> Search(TestTools s, string query, int? limit = null, string? cursor = null) =>
        s.SearchAsync(query, limit, cursor, CancellationToken.None);

    /// <summary>The keys a page names in the order an agent reads them: its passages, then its pointers.</summary>
    private static List<string> Keys(JToken data) =>
        data["passages"]!.Concat(data["pointers"]!).Select(u => u["key"]!.Value<string>()!).ToList();

    /// <summary>
    /// A hit is a piece, given whole: its key, document, heading path, the lines of the file it occupies (hand-counted in
    /// workers.md), the file's date, its score and its text as the document holds it.
    /// </summary>
    [Fact]
    public async Task Keyword_FindsThePiece_WithItsKeyLinesDateAndText()
    {
        using var service = await _corpus.LoadedAsync();
        var data = TestCorpus.Data(await Search(service, "heartbeats"));

        data["query"]!.Value<string>().Should().Be("heartbeats");
        var passages = data["passages"]!.ToList();
        passages.Count.Should().Be(1);
        passages[0]["key"]!.Value<string>().Should().Be("docs/workers.md#Workers / Heartbeats@1", "a key get resolves");
        passages[0]["source"]!.Value<string>().Should().Be("docs/workers.md");
        passages[0]["heading"]!.Value<string>().Should().Be("Workers / Heartbeats");
        passages[0]["lines"]!["first"]!.Value<int>().Should().Be(9);
        passages[0]["lines"]!["last"]!.Value<int>().Should().Be(9);
        passages[0]["date"]!.Value<string>().Should().Be(
            Timestamps.Format(new DateTimeOffset(File.GetLastWriteTimeUtc(_corpus.SourcePath("docs/workers.md")), TimeSpan.Zero)),
            "a piece is dated by its file's modification time");
        passages[0]["score"]!.Value<double>().Should().BePositive("a better match scores higher");
        passages[0]["text"]!.Value<string>().Should().Be("A worker that misses three heartbeats is marked offline.");
        data["pointers"]!.Should().BeEmpty("one piece matches, and it is a passage");
        data["notes"].Should().BeNull("a page that holds what it could says nothing more");
    }

    [Fact]
    public async Task IsAlwaysBestEffort_WithTheSearchReason()
    {
        using var service = await _corpus.LoadedAsync();
        var meta = TestCorpus.Meta(await Search(service, "heartbeats"));
        meta["completeness"]!.Value<string>().Should().Be("best_effort");
        meta["reasons"]!.Values<string>().Should().Equal("search results are ranked, not exhaustive",
            "corpus-wide: 8 pieces have no vector, and none is made: bge-small-en-v1.5-f16.gguf is not downloaded yet; `doclens models` downloads it");
        meta["totalCount"]!.Value<int>().Should().Be(1);
        meta["returned"]!.Value<int>().Should().Be(1);
        TestCorpus.ToJObject(await Search(service, "heartbeats"))["suggestedNextTools"]!.Values<string>()
            .Should().Equal("get", "map");
    }

    [Fact]
    public async Task Ranking_PrefersMoreMatchingTerms()
    {
        using var service = await _corpus.LoadedAsync();
        // Priorities holds "priority" and "submission"; the history entry holds "submission" alone.
        Keys(TestCorpus.Data(await Search(service, "priority submission"))).Should().Equal(
            "docs/scheduler.md#Job Scheduler / Priorities@1",
            "docs/history.md#Decision History / 2025-01 Priority ordering@1");
    }

    [Fact]
    public async Task Stemming_MatchesEveryFormOfAWord()
    {
        _corpus.WriteSource("docs/storage.md", "# Storage\n\n## Racks\n\nEach rack holds twelve servers.\n\n## Tape\n\nOld logs are stored on tape.\n");
        using var service = await _corpus.LoadedAsync();

        // "rack", "racks" and "Racks" are all held as "rack"; "storing" and "stored" both as "store"; "reroute" and
        // "rerouting" as "rerout".
        Keys(TestCorpus.Data(await Search(service, "racks"))).Should().Equal("docs/storage.md#Storage / Racks@1");
        Keys(TestCorpus.Data(await Search(service, "rack"))).Should().Equal("docs/storage.md#Storage / Racks@1");
        Keys(TestCorpus.Data(await Search(service, "storing"))).Should().Equal("docs/storage.md#Storage / Tape@1");
        Keys(TestCorpus.Data(await Search(service, "reroute"))).Should().Equal("docs/scheduler.md#Job Scheduler / Reordering@1");
    }

    [Fact]
    public async Task OnlyAWordTheIndexDoesNotHold_MatchesAsAPrefix()
    {
        _corpus.WriteSource("docs/space.md", "# Space\n\n## Plans\n\nThe plan is due on Monday.\n\n## Planets\n\nMars is a planet.\n\n"
            + "## Setup\n\nThe configuration lives in one file.\n");
        using var service = await _corpus.LoadedAsync();

        // "plan" is held, so it matches "plan" and "plans" and not "planet", which merely begins with it.
        Keys(TestCorpus.Data(await Search(service, "plan"))).Should().Equal("docs/space.md#Space / Plans@1");
        // "config" and "priorit" are not, so they match as prefixes: of "configuration" and of "priority".
        Keys(TestCorpus.Data(await Search(service, "config"))).Should().Equal("docs/space.md#Space / Setup@1");
        Keys(TestCorpus.Data(await Search(service, "priorit"))).Should().Equal(
            "docs/scheduler.md#Job Scheduler / Priorities@1", "docs/history.md#Decision History / 2025-01 Priority ordering@1");
    }

    /// <summary>
    /// The cache rules mention eviction in a short text; the notes have it only in a heading, over a longer text. A word of
    /// a heading path counts half a word of the text by default, so the mention ranks first; with DOCLENS_KEYWORD_WEIGHTS
    /// counting it three times, the heading does.
    /// </summary>
    [Fact]
    public async Task AMatchInAHeading_CountsAsTheKeywordWeightsSay()
    {
        const string notes = "# Notes\n\n## Eviction\n\nEntries leave the store oldest first, one at a time, once the store is full.\n";
        const string cache = "# Cache\n\n## Rules\n\nEviction runs when full.\n";
        _corpus.WriteSource("docs/notes.md", notes);
        _corpus.WriteSource("docs/cache.md", cache);
        using var service = await _corpus.LoadedAsync();

        Keys(TestCorpus.Data(await Search(service, "eviction"))).Should().Equal(
            "docs/cache.md#Cache / Rules@1", "docs/notes.md#Notes / Eviction@1");

        using var weighted = TestCorpus.Copy(config: new DocLensConfig { Keyword = new KeywordWeights(1, 2, 3) });
        weighted.WriteSource("docs/notes.md", notes);
        weighted.WriteSource("docs/cache.md", cache);
        using var headingFirst = await weighted.LoadedAsync();

        Keys(TestCorpus.Data(await Search(headingFirst, "eviction"))).Should().Equal(
            "docs/notes.md#Notes / Eviction@1", "docs/cache.md#Cache / Rules@1");
    }

    [Fact]
    public async Task ANewTitle_IsSearchedForInThePiecesTheDocumentAlreadyHad()
    {
        // Only the front matter's title changes, so the piece is kept as it was, and its full-text row takes the new title.
        _corpus.WriteSource("docs/fleet.md", "---\ntitle: Fleet handbook\n---\n# Ops\n\nNodes restart nightly.\n");
        using var service = await _corpus.LoadedAsync();
        Keys(TestCorpus.Data(await Search(service, "handbook"))).Should().Equal("docs/fleet.md#Ops@1");

        _corpus.WriteSource("docs/fleet.md", "---\ntitle: Fleet manual\n---\n# Ops\n\nNodes restart nightly.\n");
        Keys(TestCorpus.Data(await Search(service, "manual"))).Should().Equal("docs/fleet.md#Ops@1");
        Keys(TestCorpus.Data(await Search(service, "handbook"))).Should().BeEmpty();
        Keys(TestCorpus.Data(await Search(service, "restart"))).Should().Equal("docs/fleet.md#Ops@1");
    }

    [Fact]
    public async Task AMisspelledWord_FindsThePieceThroughItsCorrection_WhichKeywordSearchAloneCannot()
    {
        using var service = await _corpus.LoadedAsync();
        Keys(TestCorpus.Data(await Search(service, "heartbeets"))).Should().Equal("docs/workers.md#Workers / Heartbeats@1");

        using var keywordOnly = TestCorpus.Copy(config: new DocLensConfig { Search = SearchWeights.Default with { Fuzzy = 0 } });
        using var keywordService = await keywordOnly.LoadedAsync();
        var keywordAlone = TestCorpus.Data(await Search(keywordService, "heartbeets"));
        Keys(keywordAlone).Should().BeEmpty();
        keywordAlone["notes"]!.Values<string>().Should().Equal("nothing matches the query: no piece holds any of its words");
    }

    [Fact]
    public async Task WhenNoWordNeedsCorrecting_TheRankingIsTheKeywordLists()
    {
        using var service = await _corpus.LoadedAsync();
        using var keywordOnly = TestCorpus.Copy(config: new DocLensConfig { Search = SearchWeights.Default with { Fuzzy = 0 } });
        using var keywordService = await keywordOnly.LoadedAsync();

        foreach (var query in new[] { "job worker step", "priority submission", "heartbeats" })
        {
            TestCorpus.Data(await Search(service, query)).ToString().Should().Be(
                TestCorpus.Data(await Search(keywordService, query)).ToString(), query);
        }
    }

    [Fact]
    public async Task UnitsWithoutHeadings_AreSearchableToo()
    {
        using var service = await _corpus.LoadedAsync();
        var data = TestCorpus.Data(await Search(service, "dispatcher"));
        data["passages"]!.Single()["key"]!.Value<string>().Should().Be("notes/glossary.md#@1", "a piece of text under no heading has the empty path");
        data["passages"]!.Single()["text"]!.Value<string>().Should().Be(
            "The dispatcher is the older name for the scheduler.\n\nWorkers are sometimes called agents in old documents.");
    }

    [Fact]
    public async Task Pagination_WalksPiecesExactlyOnce()
    {
        using var service = await _corpus.LoadedAsync();
        var seen = new List<string>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var envelope = await Search(service, "job worker step", limit: 2, cursor: cursor);
            var meta = TestCorpus.Meta(envelope);
            meta["totalCount"]!.Value<int>().Should().Be(8);
            seen.AddRange(Keys(TestCorpus.Data(envelope)));
            cursor = meta["nextCursor"]?.Type == JTokenType.Null ? null : meta["nextCursor"]?.Value<string>();
            pages++;
        } while (cursor != null);
        pages.Should().Be(4, "8 pieces at page size 2");
        seen.Should().OnlyHaveUniqueItems();
        seen.Should().BeEquivalentTo(
            "docs/scheduler.md#Job Scheduler@1", "docs/scheduler.md#Job Scheduler / Reordering@1",
            "docs/scheduler.md#Job Scheduler / Priorities@1", "docs/scheduler.md#Job Scheduler / Retries@1",
            "docs/workers.md#Workers / Capacity@1", "docs/workers.md#Workers / Heartbeats@1",
            "docs/history.md#Decision History / 2025-01 Priority ordering@1", "notes/glossary.md#@1");
    }

    /// <summary>A query nothing matches is an empty success that says nothing matched, and why.</summary>
    [Fact]
    public async Task NoHits_IsAnEmptySuccess_ThatSaysNothingMatched()
    {
        using var service = await _corpus.LoadedAsync();
        var envelope = await Search(service, "zeppelin");
        var data = TestCorpus.Data(envelope);
        data["passages"]!.Should().BeEmpty();
        data["pointers"]!.Should().BeEmpty();
        data["notes"]!.Values<string>().Should().Equal("nothing matches the query: no piece holds any of its words, or a word near one of them");
        TestCorpus.Meta(envelope)["totalCount"]!.Value<int>().Should().Be(0);
        TestCorpus.Meta(envelope)["nextCursor"]!.Type.Should().Be(JTokenType.Null);
    }

    [Theory]
    [InlineData("", "query must contain at least one word")]
    [InlineData("!!! ---", "query must contain at least one word")]
    public async Task EmptyQuery_IsAnError(string query, string message)
    {
        using var service = await _corpus.LoadedAsync();
        TestCorpus.ErrorOf(await Search(service, query), ErrorCodes.InvalidParameter)["message"]!.Value<string>().Should().Be(message);
    }

    [Fact]
    public async Task ACursorDoclensNeverIssued_IsAnError()
    {
        using var service = await _corpus.LoadedAsync();
        TestCorpus.ErrorOf(await Search(service, "job", cursor: "x"), ErrorCodes.InvalidParameter)["message"]!.Value<string>().Should().Be("Invalid cursor 'x'");
    }

    [Fact]
    public async Task FtsOperatorsInTheQuery_AreNeutralized()
    {
        using var service = await _corpus.LoadedAsync();
        // Unbalanced quotes and operators would be an FTS5 syntax error if passed through.
        Keys(TestCorpus.Data(await Search(service, "\"heartbeats AND NOT ("))).Should().Contain("docs/workers.md#Workers / Heartbeats@1");
    }

    /// <summary>
    /// Two sections with equal keyword scores, each in a file of its own, rank by document and place
    /// whichever file is older, so a checkout's file times can never reorder a ranking.
    /// </summary>
    [Fact]
    public async Task SectionsOfEqualScore_RankByDocumentAndPlace_WhateverTheTimesOfTheirFiles()
    {
        var ranked = new List<List<(string Key, double Score)>>();
        foreach (var older in new[] { "docs/tie-a.md", "docs/tie-b.md" })
        {
            using var corpus = TestCorpus.Copy();
            foreach (var (file, word) in new[] { ("docs/tie-a.md", "alpha"), ("docs/tie-b.md", "gamma") })
            {
                corpus.WriteSource(file, $"# Tie\n\nZephyrquorum rule {word} holds.\n");
                File.SetLastWriteTimeUtc(corpus.SourcePath(file), TestCorpus.FixedNow.AddHours(file == older ? -2 : -1).UtcDateTime);
            }
            using var service = await corpus.LoadedAsync();
            ranked.Add(TestCorpus.Data(await Search(service, "zephyrquorum"))["passages"]!
                .Select(u => (u["key"]!.Value<string>()!, u["score"]!.Value<double>())).ToList());
        }

        ranked[0].Select(r => r.Key).Should().Equal("docs/tie-a.md#Tie@1", "docs/tie-b.md#Tie@1");
        ranked[1].Should().Equal(ranked[0], "the files' times are no part of a ranking");
    }
}
