using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// map is the overview an agent asks for first. On a corpus that fits one answer it gives every document with its
// headings and the totals; given a path it gives the part under it, and a document's own map alone gives the document's
// numbered items and front matter. Ordering is part of the contract — documents by source id, headings in document
// order — so the tests lock the sequence, not just the set.
public sealed class MapTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    private static async Task<JToken> MapData(TestTools service, string? path = null, string? detail = null) =>
        TestCorpus.Data(await service.MapAsync(CancellationToken.None, path, detail));

    private static (int Sources, int Units) Totals(JToken totals) => (totals["sources"]!.Value<int>(), totals["units"]!.Value<int>());

    [Fact]
    public async Task Documents_AreOrderedBySourceId_WithTitlesLinesPiecesAndHeadings()
    {
        using var service = await _corpus.LoadedAsync();
        var data = await MapData(service);
        var documents = data["documents"]!.ToList();

        data["detail"]!.Value<string>().Should().Be("headings", "four small documents fit whole");
        data["notes"].Should().BeNull("there is nothing deeper to see");
        // ORDER BY id on the relative forward-slash source ids; the title is the first H1, and glossary.md, which has none,
        // falls back to the file name. The lines are the files' own.
        documents.Select(d => (d["source"]!.Value<string>(), d["title"]!.Value<string>(), d["lines"]!.Value<int>(), d["pieces"]!.Value<int>()))
            .Should().Equal(("docs/history.md", "Decision History", 5, 2), ("docs/scheduler.md", "Job Scheduler", 16, 4),
                ("docs/workers.md", "Workers", 9, 3), ("notes/glossary.md", "glossary", 3, 1));
        foreach (var document in documents)
        {
            document["status"].Should().BeNull("no fixture document states a status");
            document["warnings"].Should().BeNull("every fixture document was read whole");
            document["metadata"].Should().BeNull("a document's other fields are in its own map alone");
        }

        // Heading paths in document order (units ORDER BY ordinal), H1 included, each with the lines of
        // scheduler.md its section occupies from its heading on (hand-counted) and its one piece.
        documents[1]["headings"]!.Select(h => (h["heading"]!.Value<string>(), h["lines"]!["first"]!.Value<int>(),
            h["lines"]!["last"]!.Value<int>(), h["pieces"]!.Value<int>())).Should().Equal(
            ("Job Scheduler", 1, 3, 1), ("Job Scheduler / Reordering", 5, 8, 1), ("Job Scheduler / Priorities", 10, 12, 1),
            ("Job Scheduler / Retries", 14, 16, 1));
        documents[3]["headings"]!.Should().BeEmpty("glossary.md has no headings, and says so");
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

    /// <summary>
    /// 4 pieces in scheduler.md, 3 in workers.md, 2 in history.md and 1 in glossary.md: the totals are those of the folder
    /// asked for, and the corpus's own stay beside them.
    /// </summary>
    [Fact]
    public async Task APath_GivesWhatIsUnderIt_AndItsTotals_BesideTheCorpuss()
    {
        using var service = await _corpus.LoadedAsync();

        var whole = await MapData(service);
        (Totals(whole["totals"]!), Totals(whole["corpus"]!["totals"]!)).Should().Be(((4, 10), (4, 10)));
        var docs = await MapData(service, @"docs\");

        docs["documents"]!.Select(d => d["source"]!.Value<string>()).Should().Equal("docs/history.md", "docs/scheduler.md", "docs/workers.md");
        (Totals(docs["totals"]!), Totals(docs["corpus"]!["totals"]!)).Should().Be(((3, 9), (4, 10)));
    }

    [Fact]
    public async Task APathThatNamesNothing_IsAnErrorWithTheClosestOnes()
    {
        using var service = await _corpus.LoadedAsync();

        var error = TestCorpus.ErrorOf(await service.MapAsync(CancellationToken.None, "doc/schedular.md"), ErrorCodes.SourceNotFound);

        error["message"]!.Value<string>().Should().Be("No folder or document 'doc/schedular.md' in the corpus");
        error["context"]!["closest"]!.Values<string>().Should().Equal("docs/scheduler.md");
    }

    /// <summary>
    /// The labels of numbered items and the front matter's other fields are what one document's map adds; an overview gives
    /// neither, so it does not spend its size on them.
    /// </summary>
    [Fact]
    public async Task ADocumentsOwnMap_AddsItsNumberedItemsAndItsOtherFields_WhichNoOverviewGives()
    {
        var rule = string.Concat(Enumerable.Repeat("The rule holds for every worker of the night shift. ", 12));
        _corpus.WriteSource("docs/rules.md", $"---\nstatus: final\nowner: hr\nreaders: [ops, legal]\n---\n# Rules\n\n1. First. {rule}\n2. Second. {rule}\n");
        using var service = await _corpus.LoadedAsync();

        foreach (var detail in new[] { null, "headings", "documents" })
        {
            var listed = (await MapData(service, "docs", detail))["documents"]!.Single(d => d["source"]!.Value<string>() == "docs/rules.md");
            listed["status"]!.Value<string>().Should().Be("final");
            listed["metadata"].Should().BeNull();
            (listed["headings"]?.Any(h => h["items"] != null) ?? false).Should().BeFalse();
        }
        foreach (var detail in new[] { null, "headings", "documents", "folders" })
        {
            var data = await MapData(service, "docs/rules.md", detail);
            data["detail"]!.Value<string>().Should().Be("headings", "a document has nothing shallower to give");
            var own = data["documents"]!.Single();
            ((JObject)own["metadata"]!).Properties().Select(p => (p.Name, p.Value.Value<string>())).Should().Equal(("owner", "hr"), ("readers", "ops, legal"));
            own["headings"]!.Single()["items"]!.Select(i => (i["position"]!.Value<int>(), i["label"]!.Value<string>()))
                .Should().Equal((1, "1. First."), (2, "2. Second."));
            Totals(data["totals"]!).Should().Be((1, 3), "the front matter is a piece beside the two items");
        }
    }

    /// <summary>
    /// Every document says how many lines its file has, counted as get counts them, and how many pieces it holds: one with
    /// no headings, an empty one, HTML, and one whose lines end as Windows ends them. One in no format doclens reads has
    /// no lines it could count.
    /// </summary>
    [Fact]
    public async Task EveryDocument_HasItsLinesAndPieces_HeadingsOrNot()
    {
        _corpus.WriteSource("a/empty.md", "");
        _corpus.WriteSource("a/page.html", "<h1>Page</h1>\n\n<p>Badges expire\nyearly.</p>\n\n\n");
        _corpus.WriteSource("a/plain.txt", "Release notes\r\n\r\nStaging is frozen\r\non Fridays.\r\n\r\n");
        _corpus.WriteSource("a/image.svg", "<svg/>");
        var config = _corpus.Config with { IncludeGlobs = new[] { "**/*.md", "**/*.html", "**/*.txt", "**/*.svg" } };
        using var tools = new TestTools(config, () => TestCorpus.FixedNow);
        TestCorpus.Data(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));

        foreach (var detail in new[] { "headings", "documents" })
        {
            (await MapData(tools, "a", detail))["documents"]!.Select(d => (d["source"]!.Value<string>(), d["lines"]!.Value<int?>(), d["pieces"]!.Value<int>()))
                .Should().Equal(("a/empty.md", 0, 0), ("a/image.svg", null, 0), ("a/page.html", 6, 1), ("a/plain.txt", 5, 1));
        }
        foreach (var (key, lines) in new[] { ("a/page.html:1", 6), ("a/plain.txt:1", 5) })
            TestCorpus.Data(await tools.GetAsync(key, null, CancellationToken.None))["fileLines"]!.Value<int>().Should().Be(lines);
    }

    [Fact]
    public async Task DeletedDocument_DropsFromTheMap()
    {
        using var service = await _corpus.LoadedAsync();
        _corpus.DeleteSource("docs/workers.md"); // strict mode re-verifies inside MapAsync
        var data = await MapData(service);

        data["documents"]!.Select(d => d["source"]!.Value<string>()).Should().Equal(
            "docs/history.md", "docs/scheduler.md", "notes/glossary.md");
        Totals(data["totals"]!).Should().Be((3, 7), "the deleted document's three sections went with it");
    }

    [Fact]
    public async Task AbsolutePathsConfig_PrefixesEverySourceIdWithTheCorpusRoot()
    {
        using var absolute = TestCorpus.Copy(config: new DocLensConfig { AbsolutePaths = true });
        using var service = await absolute.LoadedAsync();
        var root = absolute.Root.Replace('\\', '/');

        (await MapData(service))["documents"]!.Select(d => d["source"]!.Value<string>()).Should().Equal(
            root + "/docs/history.md", root + "/docs/scheduler.md", root + "/docs/workers.md", root + "/notes/glossary.md");
        var folders = (await MapData(service, detail: "folders"))["folders"]!.Select(f => f["folder"]!.Value<string>()!).ToList();
        folders.Should().Equal(root, root + "/docs", root + "/notes");
        foreach (var folder in folders)
            (await service.MapAsync(CancellationToken.None, folder)).Success.Should().BeTrue($"{folder} is passed back as path");
    }
}
