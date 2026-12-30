using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// map answers at the deepest level that fits about 4,000 tokens, the size a page of search is held to: every document
// with its headings, else every document, else the folders. It names the level and says how to see more. A level asked for
// that does not fit is answered a page at a time: a document cut short goes on at the next page, a note says where a page
// stopped, and nextCursor goes on from there.
public sealed class MapLevelTests : IDisposable
{
    private const string MoreThanDocuments =
        "headings are not listed: pass a folder or document as path to see it deeper, or detail=headings to page through them all";

    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    private static string Number(int n) => n.ToString("0000", CultureInfo.InvariantCulture);

    /// <summary>A document of <paramref name="count"/> sections under one title, each a short paragraph.</summary>
    private static string Sections(string title, int count) =>
        $"# {title}\n\n" + string.Concat(Enumerable.Range(1, count).Select(n => $"## Section {Number(n)}\n\nThe text of section {Number(n)}.\n\n"));

    /// <summary>Every page of a map from the first on, each held to the size a page has.</summary>
    internal static async Task<List<JObject>> Pages(TestTools tools, string? path = null, string? detail = null)
    {
        var pages = new List<JObject>();
        string? cursor = null;
        do
        {
            var answer = await tools.MapAsync(CancellationToken.None, path, detail, cursor);
            var page = TestCorpus.ToJObject(answer);
            page["success"]!.Value<bool>().Should().BeTrue($"each page answers: {page.ToString()[..Math.Min(300, page.ToString().Length)]}");
            AnswerSize.TokensOf(JsonSerializer.Serialize(answer.Sized(4_000), Json.WireOptions).Length).Should().BeLessThanOrEqualTo(MapPage.MaxTokens,
                "every page stays within its size");
            pages.Add(page);
            cursor = page["meta"]!["nextCursor"]!.Type == JTokenType.Null ? null : page["meta"]!["nextCursor"]!.Value<string>();
        } while (cursor != null && pages.Count < 100);
        return pages;
    }

    private static string Detail(JObject page) => page["data"]!["detail"]!.Value<string>()!;

    private static IEnumerable<string?> Notes(JObject page) => page["data"]!["notes"]?.Values<string>() ?? Array.Empty<string>();

    private static List<string> Sources(IEnumerable<JObject> pages) =>
        pages.SelectMany(p => p["data"]!["documents"]!).Select(d => d["source"]!.Value<string>()!).ToList();

    /// <summary>Each document's headings over every page, in the order the pages list them.</summary>
    private static Dictionary<string, List<string>> Headings(IEnumerable<JObject> pages) =>
        pages.SelectMany(p => p["data"]!["documents"]!).GroupBy(d => d["source"]!.Value<string>()!)
            .ToDictionary(d => d.Key, d => d.SelectMany(part => part["headings"]!).Select(h => h["heading"]!.Value<string>()!).ToList());

    /// <summary>
    /// Forty documents of thirty sections each: their headings take several pages and the documents one, so the documents
    /// are what the map answers with, and a path to one of them goes deeper.
    /// </summary>
    [Fact]
    public async Task WhenTheHeadingsDoNotFit_TheMapIsTheDocuments_InOneAnswer_AndSaysHowToSeeMore()
    {
        for (var n = 1; n <= 40; n++)
            _corpus.WriteSource($"many/m{Number(n)}.md", Sections($"Many {Number(n)}", 30));
        using var tools = await _corpus.LoadedAsync();

        var map = (await Pages(tools)).Should().ContainSingle().Subject;

        Detail(map).Should().Be("documents");
        Notes(map).Should().Equal(MoreThanDocuments);
        map["data"]!["documents"]!.Should().HaveCount(44).And.OnlyContain(d => d["headings"] == null && d["pieces"]!.Value<int>() > 0);
        (map["meta"]!["totalCount"]!.Value<int>(), map["meta"]!["returned"]!.Value<int>()).Should().Be((44, 44));

        var one = (await Pages(tools, "many/m0007.md")).Should().ContainSingle().Subject;
        Detail(one).Should().Be("headings");
        Notes(one).Should().BeEmpty();
        Headings(new[] { one })["many/m0007.md"].Should().HaveCount(31);
    }

    /// <summary>A level asked for is given whatever its size: the headings of those forty-four documents, each once and in order.</summary>
    [Fact]
    public async Task ALevelAskedFor_ThatDoesNotFit_IsPagedToItsEnd()
    {
        for (var n = 1; n <= 40; n++)
            _corpus.WriteSource($"many/m{Number(n)}.md", Sections($"Many {Number(n)}", 30));
        using var tools = await _corpus.LoadedAsync();

        var pages = await Pages(tools, detail: "Headings");

        pages.Should().HaveCountGreaterThan(5).And.HaveCountLessThan(100).And.OnlyContain(p => Detail(p) == "headings");
        Notes(pages[0]).Should().ContainSingle().Which.Should().MatchRegex(
            "^this page ends within document [0-9]+ of 44, after [0-9]+ of its 31 headings, to keep this answer within about 4,000 tokens; "
            + "nextCursor goes on from there$");
        Notes(pages[1]).First().Should().MatchRegex("^the first document goes on from its heading [0-9]+ of 31, where the page before ended$");
        Headings(pages)["docs/scheduler.md"].Should().Equal(
            "Job Scheduler", "Job Scheduler / Reordering", "Job Scheduler / Priorities", "Job Scheduler / Retries");
        Headings(pages)["many/m0040.md"].Should().Equal(Enumerable.Range(1, 30).Select(n => $"Many 0040 / Section {Number(n)}").Prepend("Many 0040"));
        Headings(pages).Values.Sum(h => h.Count).Should().Be(40 * 31 + 4 + 3 + 2, "every heading once");
        pages.Should().OnlyContain(p => p["data"]!["totals"]!["sources"]!.Value<int>() == 44 && p["meta"]!["totalCount"]!.Value<int>() == 44);
    }

    /// <summary>A document of 3,000 sections has nothing shallower to give, so its own map is its headings, paged.</summary>
    [Fact]
    public async Task ADocumentTooLongForOnePage_IsPagedByItsHeadings()
    {
        _corpus.WriteSource("big.md", Sections("Big", 3_000));
        using var tools = await _corpus.LoadedAsync();

        Detail((await Pages(tools)).Should().ContainSingle().Subject).Should().Be("documents", "the corpus has other documents to tell of");
        var pages = await Pages(tools, "big.md");

        pages.Should().HaveCountGreaterThan(5).And.HaveCountLessThan(100);
        Headings(pages)["big.md"].Should().Equal(Enumerable.Range(1, 3_000).Select(n => $"Big / Section {Number(n)}").Prepend("Big"));
    }

    /// <summary>Seven hundred documents in one folder hold no folder to open, so the map is the documents, whether folders are asked for or not.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("folders")]
    public async Task AFlatFolderOfManyDocuments_IsItsDocuments_APageAtATime(string? detail)
    {
        for (var n = 1; n <= 700; n++)
            _corpus.WriteSource($"flat/note-{Number(n)}.md", $"# Note {n}\n\n## Why\n\nA note.\n");
        using var tools = await _corpus.LoadedAsync();

        var pages = await Pages(tools, "flat", detail);

        pages.Should().HaveCountGreaterThan(3).And.HaveCountLessThan(10).And.OnlyContain(p => Detail(p) == "documents");
        Notes(pages[0]).Should().HaveCount(2).And.HaveElementAt(1, MoreThanDocuments);
        Notes(pages[0]).First().Should().MatchRegex(
            "^this page ends after [0-9]+ of the 700 documents, to keep this answer within about 4,000 tokens; nextCursor goes on from there$");
        Sources(pages).Should().Equal(Enumerable.Range(1, 700).Select(n => $"flat/note-{Number(n)}.md"));
    }

    /// <summary>
    /// Whatever the number of documents, a map of folders with documents in them takes one answer: as it grows the level
    /// steps from headings to documents to folders, and never back.
    /// </summary>
    [Fact]
    public async Task AsACorpusGrows_TheLevelStepsUp_AndTheMapStaysOneAnswer()
    {
        using var tools = await _corpus.LoadedAsync();
        var levels = new List<string>();
        for (var n = 1; n <= 160; n++)
        {
            _corpus.WriteSource($"area{n % 7}/note-{Number(n)}.md", $"# Note {n}\n\n## Why\n\nA note.\n");
            if (n % 5 != 0)
                continue;
            var map = (await Pages(tools)).Should().ContainSingle($"{n + 4} documents in folders").Subject;
            map["data"]!["totals"]!["sources"]!.Value<int>().Should().Be(n + 4);
            levels.Add(Detail(map));
        }

        levels.Distinct().Should().Equal("headings", "documents", "folders");
        levels.Should().BeInAscendingOrder(Comparer<string>.Create((a, b) =>
            Array.IndexOf(new[] { "headings", "documents", "folders" }, a).CompareTo(Array.IndexOf(new[] { "headings", "documents", "folders" }, b))));
    }

    /// <summary>
    /// A cursor goes on in the map it came from: with the level named as the page named it, too. Another path, another
    /// level or a corpus that changed is another list, refused by a message that is true of each; one doclens did not
    /// issue is invalid.
    /// </summary>
    [Fact]
    public async Task ACursor_GoesOnInItsOwnMap_AndIsRefusedInAnother()
    {
        for (var n = 1; n <= 300; n++)
            _corpus.WriteSource($"flat/note-{Number(n)}.md", $"# Note {n}\n\nA note.\n");
        using var tools = await _corpus.LoadedAsync();
        var cursor = TestCorpus.Meta(await tools.MapAsync(CancellationToken.None, "flat"))["nextCursor"]!.Value<string>()!;

        async Task Refused(string? path, string? detail)
        {
            var error = TestCorpus.ErrorOf(await tools.MapAsync(CancellationToken.None, path, detail, cursor), ErrorCodes.InvalidParameter);
            error["message"]!.Value<string>().Should().Be(
                $"The page cursor '{cursor}' is of another map: the corpus changed since, or path or detail did");
        }

        (await tools.MapAsync(CancellationToken.None, "flat/", "documents", cursor)).Success.Should().BeTrue("it is the page's own map, written another way");
        await Refused(null, "documents");
        await Refused("flat", "headings");
        _corpus.WriteSource("flat/note-0000.md", "# Added\n\nA note.\n");
        await Refused("flat", null);

        TestCorpus.ErrorOf(await tools.MapAsync(CancellationToken.None, cursor: "x"), ErrorCodes.InvalidParameter)["message"]!
            .Value<string>().Should().Be("Invalid cursor 'x'");
    }

    /// <summary>What a line is counted as is what the wire writes for it, its comma included, so a page is filled and never overfilled.</summary>
    [Fact]
    public void ALinesSize_IsWhatTheWireWritesForIt()
    {
        var facts = new DocumentFacts("in \"force\"", null, "2026-10-31");
        var lines = new object[]
        {
            new MapFolder("docs/design", 120, 12, 3_400, "2026-10-31"),
            new MapFolder(".", 7, null, 9, null),
            new MapDocument("docs/a.md", new string('t', 300), facts, 1_204, 31, null, null, null),
            new MapDocument("docs/b.md", "B", new DocumentFacts(null, null, null), null, 0, null, new[] { "read to\nthe end", new string('w', 3_000) }, null),
            new MapDocument("docs/c.md", "C", facts, 3, 1, new Dictionary<string, string> { ["owner"] = "hr", ["applies \"to\""] = new string('v', 500) }, null, null)
        };

        foreach (var line in lines)
        {
            var written = JsonSerializer.Serialize(line, Json.WireOptions).Length + 1;
            MapPage.Size(line).Should().BeInRange(written, written + 2, $"{line} is written in {written} characters");
        }
    }
}
