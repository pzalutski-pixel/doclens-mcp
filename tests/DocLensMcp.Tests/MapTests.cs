using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// map is the outline an agent keeps loaded: every document and the corpus totals. Ordering is part
// of the contract — documents by source id, headings in document order — so the tests lock the
// sequence, not just the set.
public sealed class MapTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    private static async Task<JToken> MapData(TestTools service, string detail = "full", int? limit = null) =>
        TestCorpus.Data(await service.MapAsync(detail, limit, CancellationToken.None));

    [Fact]
    public async Task Documents_AreOrderedBySourceIdWithTitlesAndHeadings()
    {
        using var service = await _corpus.LoadedAsync();
        var documents = (await MapData(service))["documents"]!.ToList();

        documents.Count.Should().Be(4);
        // ORDER BY id on the relative forward-slash source ids.
        documents.Select(d => d["source"]!.Value<string>()).Should().Equal(
            "docs/history.md", "docs/scheduler.md", "docs/workers.md", "notes/glossary.md");
        // The title is the first H1; glossary.md has none, so it falls back to the file name.
        documents.Select(d => d["title"]!.Value<string>()).Should().Equal(
            "Decision History", "Job Scheduler", "Workers", "glossary");
        foreach (var document in documents)
        {
            document["status"]!.Type.Should().Be(JTokenType.Null, "no fixture document states a status");
            document["metadata"]!.Should().BeEmpty("no fixture document states a field in front matter");
            document["warnings"]!.Should().BeEmpty();
        }

        // Heading paths in document order (units ORDER BY ordinal), H1 included, each with the lines of
        // scheduler.md its section occupies from its heading on (hand-counted) and its one piece.
        documents[1]["headings"]!.Select(h => (h["heading"]!.Value<string>(), h["lines"]!["first"]!.Value<int>(),
            h["lines"]!["last"]!.Value<int>(), h["pieces"]!.Value<int>())).Should().Equal(
            ("Job Scheduler", 1, 3, 1), ("Job Scheduler / Reordering", 5, 8, 1), ("Job Scheduler / Priorities", 10, 12, 1),
            ("Job Scheduler / Retries", 14, 16, 1));
        documents[3]["headings"]!.Should().BeEmpty("glossary.md has no headings: its single fallback unit has an empty heading path");
    }

    [Fact]
    public async Task Totals_CountTheWholeCorpus()
    {
        using var service = await _corpus.LoadedAsync();
        var data = await MapData(service);
        var totals = data["totals"]!;

        totals["sources"]!.Value<int>().Should().Be(4);
        totals["units"]!.Value<int>().Should().Be(10, "4 in scheduler.md + 3 in workers.md + 2 in history.md + 1 fallback unit in glossary.md");
        totals["sourcesWithWarnings"]!.Value<int>().Should().Be(0);
        data["documentsTotal"]!.Value<int>().Should().Be(4);
        data["truncated"]!.Value<bool>().Should().BeFalse();
    }

    [Fact]
    public async Task CorpusBlock_IdentifiesTheLoadedCorpus()
    {
        using var service = await _corpus.LoadedAsync();
        var corpus = (await MapData(service))["corpus"]!;

        // DataDirectory.CorpusIdFor: slug of the directory name + 8 hex chars of its path hash.
        corpus["id"]!.Value<string>().Should().MatchRegex("^corpus-[0-9a-f]{8}$");
        corpus["path"]!.Value<string>().Should().Be(_corpus.Root.Replace('\\', '/'), "paths go out with forward slashes on every OS");
        corpus["sync"]!.Value<string>().Should().Be("strict");
    }

    [Fact]
    public async Task Meta_IsCompleteAndSuggestsTheReadingTools()
    {
        using var service = await _corpus.LoadedAsync();
        var envelope = await service.MapAsync(CancellationToken.None);
        var meta = TestCorpus.Meta(envelope);
        meta["completeness"]!.Value<string>().Should().Be("complete");
        meta["reasons"]!.Should().BeEmpty();
        meta["verifiedAt"]!.Value<string>().Should().Be("2026-09-18T12:00:00.000Z", "strict mode verified during this query");
        TestCorpus.ToJObject(envelope)["suggestedNextTools"]!.Values<string>().Should().Equal("search", "get");
    }

    /// <summary>Concise drops the metadata and the headings and counts the warnings; the limit cuts the list, never the totals.</summary>
    [Fact]
    public async Task ConciseAndLimit_ShortenTheListAndKeepTheTotals()
    {
        using var service = await _corpus.LoadedAsync();
        var data = await MapData(service, "concise", 2);

        data["detail"]!.Value<string>().Should().Be("concise");
        var documents = data["documents"]!.ToList();
        documents.Select(d => d["source"]!.Value<string>()).Should().Equal("docs/history.md", "docs/scheduler.md");
        documents[0]["headings"].Should().BeNull("a concise document carries no headings");
        documents[0]["warnings"]!.Value<int>().Should().Be(0, "a concise document counts its warnings");
        data["documentsTotal"]!.Value<int>().Should().Be(4);
        data["truncated"]!.Value<bool>().Should().BeTrue();
    }

    [Fact]
    public async Task DeletedDocument_DropsFromTheMap()
    {
        using var service = await _corpus.LoadedAsync();
        _corpus.DeleteSource("docs/workers.md"); // strict mode re-verifies inside MapAsync
        var data = await MapData(service);

        data["documents"]!.Select(d => d["source"]!.Value<string>()).Should().Equal(
            "docs/history.md", "docs/scheduler.md", "notes/glossary.md");
        data["totals"]!["units"]!.Value<int>().Should().Be(7, "the deleted document's three sections went with it");
    }

    [Fact]
    public async Task AbsolutePathsConfig_PrefixesEverySourceIdWithTheCorpusRoot()
    {
        using var absolute = TestCorpus.Copy(config: new DocLensConfig { AbsolutePaths = true });
        using var service = await absolute.LoadedAsync();
        var root = absolute.Root.Replace('\\', '/');

        var documents = (await MapData(service))["documents"]!.ToList();
        documents.Select(d => d["source"]!.Value<string>()).Should().Equal(
            root + "/docs/history.md", root + "/docs/scheduler.md", root + "/docs/workers.md", root + "/notes/glossary.md");
    }
}
