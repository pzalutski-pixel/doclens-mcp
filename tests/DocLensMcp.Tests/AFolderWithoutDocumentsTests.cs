using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

/// <summary>
/// A folder that holds no documents says so in every answer, with what it holds instead: how many files the include globs
/// leave out, by extension, the most common first, and how many documents and whole folders the exclude globs do, each by its
/// setting's name.
/// A corpus with a document says, wherever it is asked what it holds, how many files of document types doclens does not read
/// lie beside its documents, and nothing of the other files.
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

    /// <summary>
    /// Documents of types doclens does not read are counted wherever the walk meets them, before its first document or after
    /// it, but for those the exclude globs claim; code, images and data are not named. Once no document is left, every file is.
    /// </summary>
    [Fact]
    public async Task ACorpusWithADocument_TellsOfTheDocumentsOfTypesItDoesNotRead_AndOfNoOtherFile()
    {
        foreach (var file in new[]
                 {
                     "a/early.rst", "late.PDF", "z/last.pdf", "z/page.mdx", "node_modules/pkg/manual.pdf", ".cache/x.pdf",
                     "main.cs", "a/code.py", "logo.png", "z/data.json", "Makefile"
                 })
        {
            _corpus.WriteSource(file, "Text.\n");
        }
        _corpus.WriteSource("m/note.md", "# Note\n\nText.\n");
        using var tools = _corpus.NewTools();
        const string Expected = "corpus-wide: 4 files beside the documents are of document types doclens does not read: 2 .pdf, 1 .mdx, 1 .rst";

        Reasons(await tools.LoadCorpusAsync(_corpus.Root, null, CancellationToken.None)).Should().Equal(Expected);
        var map = await tools.MapAsync(CancellationToken.None);
        Reasons(map).Should().Equal(Expected);
        TestCorpus.Meta(map)["completeness"]!.Value<string>().Should().Be("best_effort");
        Reasons(await tools.GetHealthCheckAsync(CancellationToken.None)).Should().Contain(Expected);

        _corpus.DeleteSource("m/note.md");
        Reasons(await tools.MapAsync(CancellationToken.None)).Should().Equal("corpus-wide: the folder holds no documents: "
            + "DOCLENS_INCLUDE leaves out 9 files (2 .pdf, 1 with no extension, 1 .cs, 1 .json, 1 .mdx, 3 of other kinds); "
            + "DOCLENS_EXCLUDE leaves out 2 files or folders");
    }

    /// <summary>An answer about one folder, one key or one question does not say what lies elsewhere.</summary>
    [Fact]
    public async Task AnAnswerAboutPartOfACorpus_SaysNothingOfUnreadTypes()
    {
        _corpus.WriteSource("paper.pdf", "Text.\n");
        _corpus.WriteSource("m/note.md", "# Note\n\nText.\n");
        using var tools = await _corpus.LoadedAsync();

        Reasons(await tools.MapAsync(CancellationToken.None, path: "m")).Should().BeEmpty();
        Reasons(await tools.GetAsync("m/note.md", null, CancellationToken.None)).Should().BeEmpty();
        Reasons(await tools.SearchAsync("text", null, null, CancellationToken.None)).Should().NotContain(r => r!.Contains(".pdf", StringComparison.Ordinal));
    }
}
