using System.Globalization;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// A corpus too large to list by its documents is mapped by its folders: each with how many documents and pieces lie under
// it, how many documents lie in it directly when it holds folders too, and the day one was last saved, each folder before
// its own. A chain of folders that hold one folder each is one line. Folders are opened level by level while they fit, the
// ones with the most documents first, and never in part.
public sealed class MapFoldersTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public MapFoldersTests()
    {
        Directory.Delete(_corpus.Root, recursive: true);
        Directory.CreateDirectory(_corpus.Root);
    }

    public void Dispose() => _corpus.Dispose();

    private void Write(string folder, int documents)
    {
        for (var n = 1; n <= documents; n++)
            _corpus.WriteSource(string.Create(CultureInfo.InvariantCulture, $"{folder}/note-{n:000}.md"), "# Note\n\nWhy.\n\n## More\n\nBecause.\n");
    }

    private static string Line(JToken folder) => string.Join(' ', ((JObject)folder).Properties().Select(p => p.Value.ToString()));

    private static List<string> Folders(JObject map) => map["data"]!["folders"]!.Select(f => f["folder"]!.Value<string>()!).ToList();

    [Fact]
    public async Task EachFolder_SaysWhatLiesUnderIt_AndAChainOfFoldersIsOneLine()
    {
        Write("docs/design", 2);
        Write("docs/design/old", 1);
        Write("src/main/java/com/docs", 3);
        Write("src/main/java/com/docs/api", 1);
        Write("notes-2026", 1);
        _corpus.WriteSource("README.md", "# Read me\n\nFirst.\n");
        File.SetLastWriteTimeUtc(_corpus.SourcePath("docs/design/old/note-001.md"), new DateTime(2026, 10, 31, 12, 0, 0, DateTimeKind.Utc));
        using var tools = await _corpus.LoadedAsync();

        var map = (await MapLevelTests.Pages(tools, detail: "folders")).Should().ContainSingle().Subject;

        // folder, documents under it, documents directly in it when it holds folders too, pieces, last saved.
        map["data"]!["folders"]!.Select(Line).Should().Equal(
            ". 9 1 17 2026-10-31",
            "docs/design 3 2 6 2026-10-31",
            "docs/design/old 1 2 2026-10-31",
            "notes-2026 1 2 2026-09-18",
            "src/main/java/com/docs 4 3 8 2026-09-18",
            "src/main/java/com/docs/api 1 2 2026-09-18");
        map["data"]!["documents"].Should().BeNull();
        map["data"]!["notes"]!.Values<string>().Should().Equal(
            "documents are not listed: pass a folder as path to see inside it, or detail=documents to page through every document");

        foreach (var folder in map["data"]!["folders"]!)
        {
            var inside = TestCorpus.Data(await tools.MapAsync(CancellationToken.None, folder["folder"]!.Value<string>()));
            inside["totals"]!["sources"]!.Value<int>().Should().Be(folder["documents"]!.Value<int>(), "a folder listed is a path map takes");
            inside["totals"]!["units"]!.Value<int>().Should().Be(folder["pieces"]!.Value<int>());
        }
    }

    /// <summary>
    /// Ten areas of forty folders each are more than a page holds. Every area is told of, the folders of as many as fit are
    /// listed, whole, and the areas that hold the most documents are the ones opened.
    /// </summary>
    [Fact]
    public async Task FoldersTooManyForOnePage_AreOpenedLevelByLevel_TheOnesWithTheMostDocumentsFirst()
    {
        for (var area = 0; area < 10; area++)
        {
            for (var n = 0; n < 40; n++)
                Write(string.Create(CultureInfo.InvariantCulture, $"area{area}/part{n:00}"), area >= 8 ? 2 : 1);
        }
        using var tools = await _corpus.LoadedAsync();

        var map = (await MapLevelTests.Pages(tools)).Should().ContainSingle("a map with no arguments is one answer").Subject;

        map["data"]!["detail"]!.Value<string>().Should().Be("folders");
        var folders = Folders(map);
        folders.Where(f => !f.Contains('/')).Should().Equal(Enumerable.Range(0, 10).Select(a => $"area{a}").Prepend("."));
        var opened = folders.Where(f => f.Contains('/')).GroupBy(f => f.Split('/')[0]).ToDictionary(a => a.Key, a => a.Count());
        opened.Values.Should().OnlyContain(listed => listed == 40, "a folder is opened whole or not at all");
        opened.Keys.Should().Equal("area0", "area1", "area8", "area9");
        folders.Should().OnlyHaveUniqueItems();
        folders.IndexOf("area1").Should().Be(folders.IndexOf("area0") + 41, "a folder's own folders come right after it");
        (map["meta"]!["totalCount"]!.Value<int>(), map["meta"]!["returned"]!.Value<int>()).Should().Be((411, folders.Count));
        map["data"]!["notes"]!.Values<string>().Should().Equal(
            $"documents, and {411 - folders.Count} folders deeper down, are not listed: pass a folder as path to see inside it, "
            + "or detail=documents to page through every document");
        map["data"]!["folders"]!.Single(f => f["folder"]!.Value<string>() == "area5")["direct"]!.Value<int>().Should().Be(0,
            "a folder left closed says that all it holds lies in folders of its own");
    }

    /// <summary>Four hundred folders side by side do not fit a page, and there is nothing shallower: they are paged, each once.</summary>
    [Fact]
    public async Task AFolderOfTooManyFolders_ListsThemAPageAtATime()
    {
        for (var n = 0; n < 400; n++)
            Write(string.Create(CultureInfo.InvariantCulture, $"services/service-{n:000}"), 1);
        using var tools = await _corpus.LoadedAsync();

        var pages = await MapLevelTests.Pages(tools);

        pages.Should().HaveCountGreaterThan(1).And.HaveCountLessThan(6);
        pages[0]["data"]!["notes"]![0]!.Value<string>().Should().MatchRegex("^this page ends after [0-9]+ of the 401 folders, ");
        pages.SelectMany(Folders).Should().Equal(
            Enumerable.Range(0, 400).Select(n => string.Create(CultureInfo.InvariantCulture, $"services/service-{n:000}")).Prepend("services"));
    }
}
