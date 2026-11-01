using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// The outline an agent keeps loaded is answered a page at a time, each within about 4,000 tokens, the size a page of
// search is held to. A page lists documents and their headings in order while they fit, a document cut short goes on
// at the next page, a note says where and why a page stopped, and nextCursor goes on from there; the totals are the
// whole corpus's on every page.
public sealed class MapPageTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    private static string Number(int n) => n.ToString("0000", CultureInfo.InvariantCulture);

    /// <summary>A document of <paramref name="count"/> sections under one title, each a short paragraph.</summary>
    private static string Sections(string title, int count) =>
        $"# {title}\n\n" + string.Concat(Enumerable.Range(1, count).Select(n => $"## Section {Number(n)}\n\nThe text of section {Number(n)}.\n\n"));

    /// <summary>The answer as the wire writes it, its size stated, in tokens counted by the rule every answer states.</summary>
    private static int Tokens(ToolResult answer) => AnswerSize.TokensOf(JsonSerializer.Serialize(answer.Sized(4_000), Json.WireOptions).Length);

    /// <summary>Every page of the outline from the first on, each with its size in tokens.</summary>
    private static async Task<List<(JObject Page, int Tokens)>> Pages(TestTools tools, string detail = "full", int? limit = null)
    {
        var pages = new List<(JObject, int)>();
        string? cursor = null;
        do
        {
            var answer = await tools.MapAsync(detail, limit, cursor, CancellationToken.None);
            var page = TestCorpus.ToJObject(answer);
            page["success"]!.Value<bool>().Should().BeTrue($"each page answers: {page.ToString()[..Math.Min(300, page.ToString().Length)]}");
            pages.Add((page, Tokens(answer)));
            cursor = page["meta"]!["nextCursor"]!.Type == JTokenType.Null ? null : page["meta"]!["nextCursor"]!.Value<string>();
        } while (cursor != null && pages.Count < 100);
        return pages;
    }

    /// <summary>Each document's headings over every page, in the order the pages list them.</summary>
    private static Dictionary<string, List<string>> Headings(IEnumerable<JObject> pages)
    {
        var headings = new Dictionary<string, List<string>>();
        foreach (var document in pages.SelectMany(p => p["data"]!["documents"]!))
        {
            var source = document["source"]!.Value<string>()!;
            if (!headings.TryGetValue(source, out var list))
                headings[source] = list = new List<string>();
            list.AddRange(document["headings"]!.Select(h => h["heading"]!.Value<string>()!));
        }
        return headings;
    }

    /// <summary>
    /// A document of 3,000 sections is far more than one answer may hold. The default map stops within it, says so,
    /// and pages on: every page within about 4,000 tokens, every heading of the corpus on exactly one page and in
    /// document order, and the totals the whole corpus's on each.
    /// </summary>
    [Fact]
    public async Task TheDefaultMap_StaysWithinItsSize_AndPagesOnToEveryHeadingOnce()
    {
        _corpus.WriteSource("big.md", Sections("Big", 3_000));
        using var tools = await _corpus.LoadedAsync();

        var pages = await Pages(tools);

        pages.Should().HaveCountGreaterThan(5).And.HaveCountLessThan(100);
        pages.Select(p => p.Tokens).Should().OnlyContain(t => t <= MapPage.MaxTokens, "every page stays within its size");
        var first = pages[0].Page;
        first["data"]!["truncated"]!.Value<bool>().Should().BeTrue();
        first["data"]!["documents"]!.Select(d => d["source"]!.Value<string>()).Should().Equal("big.md");
        first["data"]!["notes"]!.Values<string>().Should().ContainSingle().Which.Should().MatchRegex(
            "^this page ends within document 1 of 5, after [0-9]+ of its 3001 headings, to keep this answer within about 4,000 tokens; "
            + "nextCursor goes on from there; detail=concise lists more documents to a page$");
        pages[1].Page["data"]!["notes"]![0]!.Value<string>().Should().MatchRegex(
            "^the first document goes on from its heading [0-9]+ of 3001, where the page before ended$");
        foreach (var (page, _) in pages)
        {
            page["data"]!["documentsTotal"]!.Value<int>().Should().Be(5);
            page["data"]!["totals"]!["sources"]!.Value<int>().Should().Be(5, "the totals are the whole corpus's on every page");
            page["meta"]!["totalCount"]!.Value<int>().Should().Be(5);
        }
        pages[^1].Page["data"]!["truncated"]!.Value<bool>().Should().BeFalse();

        var headings = Headings(pages.Select(p => p.Page));
        headings.Keys.Should().Equal("big.md", "docs/history.md", "docs/scheduler.md", "docs/workers.md", "notes/glossary.md");
        headings["big.md"].Should().Equal(new[] { "Big" }.Concat(Enumerable.Range(1, 3_000).Select(n => $"Big / Section {Number(n)}")));
        headings["docs/scheduler.md"].Should().Equal(
            "Job Scheduler", "Job Scheduler / Reordering", "Job Scheduler / Priorities", "Job Scheduler / Retries");
    }

    /// <summary>
    /// Forty documents of thirty sections each take several full pages; concise drops the headings, so one page lists
    /// every document.
    /// </summary>
    [Fact]
    public async Task Concise_ListsOnOnePageWhatFullTakesSeveralFor()
    {
        for (var n = 1; n <= 40; n++)
            _corpus.WriteSource($"many/m{Number(n)}.md", Sections($"Many {Number(n)}", 30));
        using var tools = await _corpus.LoadedAsync();

        var full = await Pages(tools);
        var concise = await Pages(tools, "concise");

        full.Should().HaveCountGreaterThan(1);
        full.Select(p => p.Tokens).Should().OnlyContain(t => t <= MapPage.MaxTokens);
        full[0].Page["data"]!["notes"]!.Values<string>().Should().ContainSingle().Which.Should().MatchRegex(
            "^this page ends within document [0-9]+ of 44, after [0-9]+ of its 31 headings, to keep this answer within about 4,000 tokens; "
            + "nextCursor goes on from there; detail=concise lists more documents to a page$");
        Headings(full.Select(p => p.Page)).Values.Sum(h => h.Count).Should().Be(40 * 31 + 4 + 3 + 2, "every heading once");
        concise.Should().ContainSingle();
        concise[0].Page["data"]!["documents"]!.Should().HaveCount(44);
        concise[0].Page["data"]!["notes"].Should().BeNull();
        concise[0].Page["meta"]!["nextCursor"]!.Type.Should().Be(JTokenType.Null);
    }

    /// <summary>The limit ends a page after that many documents, a note says so, and the cursor goes on with the rest.</summary>
    [Fact]
    public async Task TheLimit_EndsAPage_AndTheCursorGoesOn()
    {
        using var tools = await _corpus.LoadedAsync();

        var pages = await Pages(tools, "concise", 3);

        pages.Should().HaveCount(2);
        pages[0].Page["data"]!["notes"]!.Values<string>().Should().Equal(
            "this page ends after 3 of the 4 documents, as limit asks; nextCursor goes on from there");
        pages[0].Page["meta"]!["returned"]!.Value<int>().Should().Be(3);
        pages[1].Page["data"]!["documents"]!.Select(d => d["source"]!.Value<string>()).Should().Equal("notes/glossary.md");
        pages[1].Page["data"]!["notes"].Should().BeNull();
    }

    /// <summary>A cursor names the rows its page was cut from: once a document is added, it is refused and says why; one doclens did not issue is invalid.</summary>
    [Fact]
    public async Task ACursorFromAnotherOutline_IsRefused()
    {
        using var tools = await _corpus.LoadedAsync();
        var first = TestCorpus.ToJObject(await tools.MapAsync("full", 1, null, CancellationToken.None));
        var cursor = first["meta"]!["nextCursor"]!.Value<string>()!;
        cursor.Should().MatchRegex("^[0-9]+\\.[0-9a-f]{12}$");

        _corpus.WriteSource("docs/added.md", "# Added\n\nA new document.\n");
        var stale = TestCorpus.ErrorOf(await tools.MapAsync("full", 1, cursor, CancellationToken.None), ErrorCodes.InvalidParameter);
        stale["message"]!.Value<string>().Should().Be(
            $"The corpus changed since the page cursor '{cursor}' came from; the next page would be of another list");
        stale["hint"]!.Value<string>().Should().Be("Start again from the first page: call without a cursor.");

        TestCorpus.ErrorOf(await tools.MapAsync("full", null, "x", CancellationToken.None), ErrorCodes.InvalidParameter)["message"]!
            .Value<string>().Should().Be("Invalid cursor 'x'");
    }
}
