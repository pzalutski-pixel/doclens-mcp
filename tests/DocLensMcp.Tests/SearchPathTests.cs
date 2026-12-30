using System.Globalization;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// A search given a path looks in that folder or document alone, in every list before it is cut, so a small folder still
/// fills a page. The path is a source id or the folders one starts with, written any way a path is; one that names nothing
/// is an error, and a key names its document. The topic embedder ranks every piece for any question, nearest first, as a model does.
/// </summary>
public sealed class SearchPathTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public SearchPathTests()
    {
        Directory.Delete(_corpus.Root, recursive: true);
        Directory.CreateDirectory(_corpus.Root);
        foreach (var file in new[] { "docs/a/one.md", "docs/a/deep/two.md", "docs/ab/three.md", "docs/a.md", "100%_done/four.md", "100xydone/five.md" })
            _corpus.WriteSource(file, $"# Note\n\nThe apple grows in {file.Replace('/', ' ')}.\n");
    }

    public void Dispose() => _corpus.Dispose();

    private Task<TestTools> LoadedAsync() => VectorSearchTests.LoadedAsync(_corpus, SearchWeights.Default, new TopicEmbedder());

    private static async Task<JObject> AskAsync(TestTools tools, string? path, string query = "apple", int? limit = null, string? cursor = null) =>
        TestCorpus.ToJObject(await tools.SearchAsync(query, limit, cursor, CancellationToken.None, path));

    /// <summary>The documents a page names, each once, by id.</summary>
    private static IEnumerable<string> Documents(JObject answer) =>
        VectorSearchTests.Sources(answer).Distinct().Order(StringComparer.Ordinal);

    [Theory]
    [InlineData("docs/a")]
    [InlineData("docs/a/")]
    [InlineData("/docs/a")]
    [InlineData("./docs//a")]
    [InlineData(@"docs\a\")]
    [InlineData(" docs/a ")]
    [InlineData("<corpus>/docs/a")]
    public async Task AFolder_IsItsDocumentsAndNoOthers_HoweverItsPathIsWritten(string path)
    {
        using var tools = await LoadedAsync();

        Documents(await AskAsync(tools, path.Replace("<corpus>", _corpus.Root, StringComparison.Ordinal)))
            .Should().Equal("docs/a/deep/two.md", "docs/a/one.md");
    }

    /// <summary>
    /// A key get takes, given as a path, names its document, wherever the # of a name and of a heading stand; a folder or a
    /// document whose own name holds the # is itself.
    /// </summary>
    [Theory]
    [InlineData("docs/a.md#Note", "docs/a.md")]
    [InlineData("docs/a.md#Note / Deep@2", "docs/a.md")]
    [InlineData("docs/a.md:3-3", "docs/a.md")]
    [InlineData("<corpus>/docs/a/one.md#Note@1", "docs/a/one.md")]
    [InlineData("issue #7.md", "issue #7.md")]
    [InlineData("issue #7.md#Note / C#", "issue #7.md")]
    [InlineData("C#", "C#/five.md")]
    [InlineData("C#/five.md#Note", "C#/five.md")]
    public async Task AKey_NamesItsDocument(string path, string document)
    {
        _corpus.WriteSource("issue #7.md", "# Note\n\nThe apple of issue seven.\n");
        _corpus.WriteSource("C#/five.md", "# Note\n\nThe apple in a folder.\n");
        using var tools = await LoadedAsync();
        path = path.Replace("<corpus>", _corpus.Root, StringComparison.Ordinal);

        (await AskAsync(tools, path))["data"]!["passages"]!.Select(p => p["key"]!.Value<string>()).Should().Equal(document + "#Note@1");
        var map = TestCorpus.Data(await tools.MapAsync(CancellationToken.None, path: path));
        map["documents"]!.Select(d => d["source"]!.Value<string>()).Should().Equal(document);
    }

    [Theory]
    [InlineData("docs/a.md", "docs/a.md")]
    [InlineData(@"docs\a\deep\two.md", "docs/a/deep/two.md")]
    [InlineData("100%_done", "100%_done/four.md")]
    public async Task ADocument_OrAFolderWhoseNameHoldsAPatternsCharacters_IsItselfAlone(string path, string document)
    {
        using var tools = await LoadedAsync();

        Documents(await AskAsync(tools, path)).Should().Equal(document);
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("./")]
    [InlineData("/")]
    [InlineData("<corpus>")]
    public async Task AnEmptyPath_ADot_AndTheCorpusItself_AreTheWholeCorpus(string path)
    {
        using var tools = await LoadedAsync();

        (await AskAsync(tools, path.Replace("<corpus>", _corpus.Root, StringComparison.Ordinal)))["data"]!.ToString()
            .Should().Be((await AskAsync(tools, null))["data"]!.ToString());
    }

    [Theory]
    [InlineData("docs/b")]
    [InlineData("docs/a/on")]
    [InlineData("docs/a/one")]
    [InlineData("Docs/A")]
    [InlineData("docs/../docs/a")]
    [InlineData("/docs/a\0")]
    public async Task APathThatNamesNothing_IsAnError(string path)
    {
        using var tools = await LoadedAsync();

        var error = TestCorpus.ErrorOf(await tools.SearchAsync("apple", null, null, CancellationToken.None, path), ErrorCodes.SourceNotFound);

        error["message"]!.Value<string>().Should().Be($"No folder or document '{path}' in the corpus");
    }

    /// <summary>
    /// A hundred and twenty documents outside the folder match the words better and lie nearer in meaning, more than any
    /// list is deep; the folder's three are still found, each by both searches, one of them alike, name and text, to a
    /// document outside, so the two share a vector.
    /// </summary>
    [Fact]
    public async Task ASmallFolder_IsRankedAsIfItWereTheCorpus()
    {
        for (var n = 1; n <= 120; n++)
            _corpus.WriteSource(string.Create(CultureInfo.InvariantCulture, $"many/{n:000}.txt"), "A note.\n" + string.Concat(Enumerable.Repeat("apple ", n + 1)));
        _corpus.WriteSource("few/x.txt", "A note.\napple stone stone");
        _corpus.WriteSource("few/y.txt", "A note.\napple stone stone stone river");
        foreach (var folder in new[] { "few", "many" })
            _corpus.WriteSource(folder + "/z.txt", "A note.\napple apple");
        using var tools = await LoadedAsync();

        var answer = await AskAsync(tools, "few");

        Documents(answer).Should().Equal("few/x.txt", "few/y.txt", "few/z.txt");
        answer["data"]!["passages"]!.Select(p => string.Join(' ', p["found"]!.Values<string>())).Should().AllBe("words meaning");
        answer["meta"]!["totalCount"]!.Value<int>().Should().Be(3);
    }

    /// <summary>A cursor goes on with the question and in the path it came from, however that is written, and with no other.</summary>
    [Fact]
    public async Task ACursor_BelongsToItsQuestionAndItsPath()
    {
        using var tools = await LoadedAsync();
        var first = await AskAsync(tools, "docs/a", limit: 1);
        var cursor = first["meta"]!["nextCursor"]!.Value<string>()!;

        foreach (var (query, path) in new[] { ("apple", null), ("apple", "docs"), ("apple", "docs/ab"), ("grows", "docs/a"), ("Apple", "docs/a") })
        {
            var refused = await AskAsync(tools, path, query, limit: 1, cursor: cursor);
            refused["success"]!.Value<bool>().Should().BeFalse($"{query} in {path} is another search");
            refused["error"]!["message"]!.Value<string>().Should().Be($"The page cursor '{cursor}' was issued for another query or path");
        }
        var second = await AskAsync(tools, @"docs\a\", " apple ", limit: 1, cursor: cursor);
        Documents(first).Concat(Documents(second)).Should().BeEquivalentTo(new[] { "docs/a/deep/two.md", "docs/a/one.md" });
    }

    /// <summary>
    /// What a folder does not hold is said of the folder, and what no document holds of the corpus: "grows" is no
    /// misspelling where the folder's own documents do not say it, only a word they do not hold.
    /// </summary>
    [Fact]
    public async Task TheNotesOnTheWords_SayWhetherTheySpeakOfTheFolderOrTheCorpus()
    {
        _corpus.WriteSource("pears/pear.md", "# Pear\n\nThe pear ripens late.\n");
        using var tools = await LoadedAsync();

        (await AskAsync(tools, "pears", "what grows"))["data"]!["notes"]!.Values<string>().Should().Equal(
            "nothing in 'pears' holds any of the words searched for: these passages are only the nearest in meaning, and may be unrelated");
        (await AskAsync(tools, "pears", "grows zeppelin"))["data"]!["notes"]!.Values<string>().Should().Equal(
            "nothing in 'pears' holds any of the words searched for: these passages are only the nearest in meaning, and may be unrelated",
            "no document in the corpus holds the word 'zeppelin'");

        using var words = await VectorSearchTests.LoadedAsync(_corpus, new SearchWeights(1, 1, 0), null);
        (await AskAsync(words, "pears", "grows"))["data"]!["notes"]!.Values<string>().Should().Equal(
            "nothing in 'pears' matches the query: no piece there holds any of its words, or a word near one of them");
    }
}
