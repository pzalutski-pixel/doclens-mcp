using FluentAssertions;

namespace DocLensMcp.Tests;

/// <summary>
/// A folder that holds no documents says so in every answer, with what it holds instead: how many files the include globs
/// leave out, by extension, the most common first, and how many documents and whole folders the exclude globs do, each by its
/// setting's name.
/// A corpus with a document says nothing of the files that are none.
/// </summary>
public sealed class AFolderWithoutDocumentsTests : IDisposable
{
    private readonly TestCorpus _corpus = TestCorpus.Copy(config: new DocLensConfig { ExcludeGlobs = DocLensConfig.DefaultExcludeGlobs });

    public AFolderWithoutDocumentsTests()
    {
        Directory.Delete(_corpus.Root, recursive: true);
        Directory.CreateDirectory(_corpus.Root);
    }

    public void Dispose() => _corpus.Dispose();

    private static IEnumerable<string?> Reasons(ToolResult answer) => TestCorpus.Meta(answer)["reasons"]!.Values<string>();

    [Fact]
    public async Task EveryAnswer_SaysWhichFilesEachSettingLeavesOut_TheMostCommonExtensionFirst()
    {
        foreach (var file in new[]
                 {
                     "guide/intro.rst", "guide/usage.RST", "guide/api.rst", "paper.pdf", "old/paper.pdf", "LICENSE", "a.docx", "b.adoc", "c.org", "d.tex",
                     "node_modules/pkg/index.js", "node_modules/pkg/lib.js", "node_modules/pkg/util.js", "node_modules/pkg/more.js",
                     "node_modules/pkg/README.md"
                 })
        {
            _corpus.WriteSource(file, "Text.\n");
        }
        using var tools = _corpus.NewTools();
        const string Expected = "corpus-wide: the folder holds no documents: DOCLENS_INCLUDE leaves out 10 files (3 .rst, 2 .pdf, 1 with no extension, "
            + "1 .adoc, 1 .docx, 2 of other kinds); DOCLENS_EXCLUDE leaves out 1 file or folder";

        Reasons(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None)).Should().Equal(Expected);
        var map = await tools.MapAsync(CancellationToken.None);
        Reasons(map).Should().Equal(Expected);
        TestCorpus.Data(map)["documents"]!.Should().BeEmpty();
        Reasons(await tools.SearchAsync("intro", null, null, CancellationToken.None)).Should().Contain(Expected);
    }

    [Fact]
    public async Task AnEmptyFolder_HoldsNoDocuments()
    {
        using var tools = await _corpus.LoadedAsync();

        Reasons(await tools.MapAsync(CancellationToken.None)).Should().Equal("corpus-wide: the folder holds no documents");
    }

    /// <summary>One document is enough: the files that are none are not told of, wherever the walk meets them.</summary>
    [Fact]
    public async Task ACorpusWithADocument_SaysNothingOfOtherFiles()
    {
        foreach (var file in new[] { "a/early.rst", "late.pdf", "z/last.pdf" })
            _corpus.WriteSource(file, "Text.\n");
        _corpus.WriteSource("m/note.md", "# Note\n\nText.\n");
        using var tools = await _corpus.LoadedAsync();

        Reasons(await tools.MapAsync(CancellationToken.None)).Should().BeEmpty();

        _corpus.DeleteSource("m/note.md");
        Reasons(await tools.MapAsync(CancellationToken.None)).Should().Equal(
            "corpus-wide: the folder holds no documents: DOCLENS_INCLUDE leaves out 3 files (2 .pdf, 1 .rst)");
    }
}
