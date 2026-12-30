using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// A key that names a heading gives what a reader of the document finds under it: its text and its subsections, each headed
/// as the document heads it, up to the next heading of its level or above, with the lines they lie on. A document gives its
/// headings at the levels it has them.
/// </summary>
public sealed class ASectionWithItsSubsectionsTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    /// <summary>The text and lines get gives for <paramref name="key"/>, and whether it says it is all of what the key names.</summary>
    private async Task<(string Text, int First, int Last, bool Complete)> Get(string content, string key)
    {
        _corpus.WriteSource("guide.md", content);
        using var tools = await _corpus.LoadedAsync();
        var answer = await tools.GetAsync(key, null, CancellationToken.None);
        var data = TestCorpus.Data(answer);
        return (data["text"]!.Value<string>()!, data["lines"]!["first"]!.Value<int>(), data["lines"]!["last"]!.Value<int>(),
            TestCorpus.Meta(answer)["completeness"]!.Value<string>() == "complete");
    }

    [Theory]
    [InlineData("guide.md#Design", "### Storage\n\nBytes.\n\n### Network\n\nPackets.", 3, 11)]
    [InlineData("guide.md#Storage", "Bytes.", 5, 7)]
    [InlineData("guide.md#Guide", "## Design\n\n### Storage\n\nBytes.\n\n### Network\n\nPackets.\n\n## Other\n\nElse.", 1, 15)]
    public async Task AHeading_GivesEverythingUnderIt_ToTheNextOfItsLevelOrAbove(string key, string text, int first, int last)
    {
        const string Nested = "# Guide\n\n## Design\n\n### Storage\n\nBytes.\n\n### Network\n\nPackets.\n\n## Other\n\nElse.\n";

        (await Get(Nested, key)).Should().Be((text, first, last, true));
    }

    /// <summary>Levels a document skips are levels all the same: a level 4 lies under a level 2, and a level 2 ends a level 3 before it.</summary>
    [Theory]
    [InlineData("guide.md#Start", "s\n\n#### Under\n\nu", 1, 7)]
    [InlineData("guide.md#Two", "two\n\n#### Deep\n\nd\n\n### Three\n\nt", 9, 19)]
    public async Task LevelsADocumentSkips_AreKept(string key, string text, int first, int last)
    {
        const string Uneven = "### Start\n\ns\n\n#### Under\n\nu\n\n## Two\n\ntwo\n\n#### Deep\n\nd\n\n### Three\n\nt\n\n# One\n\none\n";

        (await Get(Uneven, key)).Should().Be((text, first, last, true));
    }

    [Fact]
    public async Task AWholeDocument_HasItsHeadingsAtTheirLevels_AndInTheirWords()
    {
        const string Written = "### Start\n\ns\n\n## Input / Output\n\nio\n\n#### Deep\n\nd";
        _corpus.WriteSource("guide.md", Written + "\n");
        using var tools = await _corpus.LoadedAsync();

        TestCorpus.Data(await tools.GetAsync("guide.md", null, CancellationToken.None))["text"]!.Value<string>().Should().Be(Written);
    }

    /// <summary>An edit of a heading's level alone, which moves no text and no line, moves its section under another.</summary>
    [Fact]
    public async Task AnEditOfALevelAlone_ChangesWhatLiesUnderAHeading()
    {
        (await Get("# A\n\na\n\n### B\n\nb\n\n## C\n\nc\n", "guide.md#B")).Text.Should().Be("b");
        using var tools = await _corpus.LoadedAsync();
        _corpus.WriteSource("guide.md", "# A\n\na\n\n# B\n\nb\n\n## C\n\nc\n");

        TestCorpus.Data(await tools.GetAsync("guide.md#B", null, CancellationToken.None))["text"]!.Value<string>().Should().Be("b\n\n## C\n\nc");
        TestCorpus.Data(await tools.GetAsync("guide.md#A", null, CancellationToken.None))["text"]!.Value<string>().Should().Be("a");
    }

    /// <summary>A heading that holds a slash is not under the one its first word repeats, though their paths read as if it were.</summary>
    [Fact]
    public async Task AHeadingWithASlashInIt_IsNotASubsectionOfTheOneBeforeIt()
    {
        const string Slashed = "# Guide\n\n## Input\n\nin\n\n## Input / Output\n\nboth\n\n### Format\n\nf\n";

        (await Get(Slashed, "guide.md#Guide / Input")).Should().Be(("in", 3, 5, true));
        (await Get(Slashed, "guide.md#Input / Output")).Should().Be(("both\n\n### Format\n\nf", 7, 13, true));
    }

    /// <summary>A heading repeated under one parent gives the first with its own subsections alone, and says there is another.</summary>
    [Fact]
    public async Task AHeadingRepeatedUnderOneParent_GivesTheFirstWithItsOwnSubsections_AndSaysSo()
    {
        const string Repeated = "# A\n\n## Notes\n\nfirst\n\n### Sub\n\nfs\n\n## Notes\n\nsecond\n\n### Sub\n\nss\n";

        (await Get(Repeated, "guide.md#A / Notes")).Should().Be(("first\n\n### Sub\n\nfs", 3, 9, false));
    }

    /// <summary>A heading repeated in its own subsection names two sections, and the answer that holds both leaves none out.</summary>
    [Fact]
    public async Task AHeadingRepeatedUnderItself_IsGivenWhole()
    {
        (await Get("# A\n\n## Notes\n\nouter\n\n### Notes\n\ninner\n", "guide.md#Notes")).Should().Be(("outer\n\n### Notes\n\ninner", 3, 9, true));
    }

    /// <summary>Text before the first heading has nothing under it, whatever follows.</summary>
    [Fact]
    public async Task TheTextBeforeTheFirstHeading_IsItself()
    {
        (await Get("Lead.\n\n# A\n\na\n", "guide.md#")).Should().Be(("Lead.", 1, 1, true));
    }

    [Fact]
    public async Task AnHtmlHeading_GivesItsSubsectionsAtTheirLevels()
    {
        _corpus.WriteSource("page.html", "<h1>Service</h1>\n<h2>Design</h2>\n<h4>Storage<br>engine</h4>\n<p>Bytes.</p>\n<h2>Other</h2>\n<p>Else.</p>\n");
        using var tools = await _corpus.LoadedAsync();

        var design = TestCorpus.Data(await tools.GetAsync("page.html#Design", null, CancellationToken.None));

        design["text"]!.Value<string>().Should().Be("#### Storage engine\n\nBytes.");
        ((JObject)design["lines"]!).ToString(Newtonsoft.Json.Formatting.None).Should().Be("{\"first\":2,\"last\":4}");
    }
}
