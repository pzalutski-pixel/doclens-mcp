using System.Globalization;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// An id the corpus does not hold is answered with the ids closest to it, by get, search and map alike: those of the same
/// file name in another folder, then those whose name is a likely misspelling of it; a path is also answered with folders.
/// When nothing is near, nothing is suggested.
/// </summary>
public sealed class ClosestIdsTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public ClosestIdsTests()
    {
        Directory.Delete(_corpus.Root, recursive: true);
        Directory.CreateDirectory(_corpus.Root);
        foreach (var file in new[]
                 {
                     "docs/design/map.md", "docs/design/search.md", "guides/map.md", "guides/maps.md", "guides/map.txt", "runbooks/staging.md",
                     "adr/0001-storage.md", "a.md", "b.md", "issue #12.md"
                 })
        {
            _corpus.WriteSource(file, "# Note\n\nThe apple.\n");
        }
    }

    public void Dispose() => _corpus.Dispose();

    /// <summary>The ids an error suggests, closest first; none when it suggests nothing.</summary>
    private static IEnumerable<string> Suggested(ToolResult answer) =>
        TestCorpus.ErrorOf(answer, ErrorCodes.SourceNotFound)["context"] is JObject context ? context["closest"]!.Values<string>().Select(id => id!) : Array.Empty<string>();

    private static async Task<IEnumerable<string>> ByGet(TestTools tools, string key) =>
        Suggested(await tools.GetAsync(key, null, CancellationToken.None));

    private static async Task<IEnumerable<string>> ByPath(TestTools tools, string path) =>
        Suggested(await tools.SearchAsync("apple", null, null, CancellationToken.None, path));

    [Theory]
    [InlineData("map.md", "guides/map.md,docs/design/map.md,guides/map.txt,guides/maps.md")]
    [InlineData("docs/map.md", "guides/map.md,docs/design/map.md,guides/map.txt,guides/maps.md")]
    [InlineData("docs/desing/map.md#Note@1", "docs/design/map.md,guides/map.md,guides/map.txt,guides/maps.md")]
    [InlineData("runbooks/stagin.md:3-9", "runbooks/staging.md")]
    [InlineData("Runbooks/Staging.md", "runbooks/staging.md")]
    [InlineData("runbooks/staging", "runbooks/staging.md")]
    [InlineData("adr/0001-storgae.md", "adr/0001-storage.md")]
    public async Task ADocumentTheCorpusDoesNotHold_IsAnsweredWithTheClosest_TheSameNameFirst(string key, string closest)
    {
        using var tools = await _corpus.LoadedAsync();

        (await ByGet(tools, key)).Should().Equal(closest.Split(','));
    }

    [Theory]
    [InlineData("docs/design/zeppelin.md")]
    [InlineData("docs/design/runbook.md")]
    [InlineData("c.md")]
    public async Task ADocumentNothingIsNear_IsAnsweredWithNoSuggestion(string key)
    {
        using var tools = await _corpus.LoadedAsync();

        (await ByGet(tools, key)).Should().BeEmpty();
    }

    [Theory]
    [InlineData("design", "docs/design")]
    [InlineData("docs/desgin/", "docs/design")]
    [InlineData(@"doc\runbook", "runbooks")]
    [InlineData("guides/staging.md", "runbooks/staging.md")]
    [InlineData("docs/design/../search", "docs/design/search.md")]
    [InlineData("runbooks/stagin.md#Note / Map", "runbooks/staging.md")]
    [InlineData("issue #21.md", "issue #12.md")]
    [InlineData("nowhere", "")]
    public async Task APathTheCorpusDoesNotHold_IsAnsweredWithTheClosestFoldersAndDocuments(string path, string closest)
    {
        using var tools = await _corpus.LoadedAsync();

        (await ByPath(tools, path)).Should().Equal(closest.Split(',', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Of three hundred documents of one name, the five whose paths are fewest edits from the one asked for.</summary>
    [Fact]
    public async Task OfManyDocumentsOfOneName_TheFiveOfTheNearestPathsAreSuggested()
    {
        for (var n = 0; n < 300; n++)
            _corpus.WriteSource(string.Create(CultureInfo.InvariantCulture, $"services/s{n:000}/README.md"), "# Service\n\nA service.\n");
        using var tools = await _corpus.LoadedAsync();

        (await ByGet(tools, "service/s120/README.md")).Should().Equal(
            "services/s120/README.md", "services/s020/README.md", "services/s100/README.md", "services/s102/README.md", "services/s110/README.md");
    }

    /// <summary>With absolute paths on, a suggestion is written as every id is, so it can be passed back.</summary>
    [Fact]
    public async Task ASuggestion_IsWrittenAsEveryIdIs()
    {
        using var tools = new TestTools(_corpus.Config with { AbsolutePaths = true }, () => TestCorpus.FixedNow);
        TestCorpus.Data(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None));

        var suggested = (await ByGet(tools, "runbooks/stagin.md")).Single();

        suggested.Should().Be(_corpus.Root.Replace('\\', '/') + "/runbooks/staging.md");
        TestCorpus.Data(await tools.GetAsync(suggested, null, CancellationToken.None))["title"]!.Value<string>().Should().Be("Note");
    }
}
