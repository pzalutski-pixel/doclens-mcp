using DocLensMcp.Ingestion.Text;
using FluentAssertions;

namespace DocLensMcp.Tests;

// A parser change reaches every index. The index is stamped with the build that made it, and
// another build rebuilds it, so it holds what a fresh index holds rather than what an older
// parser read from documents whose normalized text has not changed. Within one build a source is
// unchanged only when its bytes are, so a byte that normalizes to the same text as another is
// read again.
public sealed class BuildStampTests : IDisposable
{
    private readonly TestCorpus _handbook = TestCorpus.CopyExample("handbook");
    private readonly TestCorpus _fresh = TestCorpus.CopyExample("handbook");

    public void Dispose()
    {
        _handbook.Dispose();
        _fresh.Dispose();
    }

    private const string Replaced = "1 byte sequence is not valid utf-8 and read as U+FFFD";

    /// <summary>
    /// Stands in for an older build's Markdown format: it reads no headings at all, cutting
    /// every file into paragraph groups, and says nothing about a byte it could not read.
    /// </summary>
    private sealed class OlderMarkdown : IDocumentFormat
    {
        public string ContentType => "text/markdown";

        public DecodedText Decode(ReadOnlyMemory<byte> content) =>
            new(DocumentText.Decode(content.Span, declared: null).Text, null);

        public StructuredDocument Parse(string text, CancellationToken cancellationToken) => new PlainTextFormat().Parse(text, cancellationToken);
    }

    private static void WriteDocuments(TestCorpus corpus)
    {
        corpus.WriteSource("guide/readme.md", "Guide\n=====\n\nWelcome to the guide.\n\nInstall\n-------\n\nRun the installer.\n");
        var latin = corpus.SourcePath("latin.md");
        File.WriteAllBytes(latin, [.. "# Menu\n\nCaf"u8, 0xE9, .. " au lait.\n"u8]);
        File.SetLastWriteTimeUtc(latin, TestCorpus.FixedNow.AddMinutes(5).UtcDateTime);
    }

    private static List<string> Sections(TestTools tools, string sourceId) =>
        tools.Corpus.Units.LiveInSource(sourceId).Select(u => u.HeadingPath).ToList();

    private static List<string> Warnings(TestTools tools, string sourceId) =>
        SourceWarningsJson.Parse(tools.Store.Scalar<string>("SELECT warnings FROM sources WHERE id = $id", ("$id", sourceId))).ToList();

    /// <summary>Every live section of the corpus and every source's warnings, as one comparable list.</summary>
    private static List<string> Snapshot(TestTools tools) =>
        tools.Store.Query("SELECT source_id, heading_path, char_start, char_end, text FROM units WHERE state != 'removed'",
                r => $"{r.GetString(0)}#{r.GetString(1)}@{r.GetInt64(2)}-{r.GetInt64(3)}:{r.GetString(4)}")
            .Concat(tools.Store.Query("SELECT id, coalesce(warnings, '') FROM sources ORDER BY id", r => r.GetString(0) + "!" + r.GetString(1)))
            .Order(StringComparer.Ordinal).ToList();

    [Fact]
    public async Task AnIndexAnotherBuildMade_IsRebuilt_AndItsSectionsAreAFreshBuilds()
    {
        WriteDocuments(_handbook);
        var older = new IDocumentFormat[] { new OlderMarkdown(), new PlainTextFormat(), new HtmlFormat() };
        using (var before = new TestTools(_handbook.Config, () => TestCorpus.FixedNow, formats: older))
        {
            TestCorpus.Data(await before.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));
            Sections(before, "guide/readme.md").Should().Equal(new[] { "" }, "the older parser read no heading in it");
            before.Store.SetMeta("build", "0.9.0/an-older-build");
        }

        var log = new FakeLog();
        using var after = new TestTools(_handbook.Config, () => TestCorpus.FixedNow, log: log);
        TestCorpus.Data(await after.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None, force: true));

        after.LastSyncReport!.SourcesReadUnchanged.Should().Be(0, "a rebuilt index has nothing to be unchanged against");
        Sections(after, "guide/readme.md").Should().Equal("Guide", "Guide / Install");
        Warnings(after, "latin.md").Should().Equal(Replaced);
        log.Lines.Where(l => l.Contains("was discarded and is rebuilt", StringComparison.Ordinal)).Should().Equal(
            $"Information: index: {IndexFile(_handbook)} was discarded and is rebuilt from the sources: "
            + $"it was built by doclens 0.9.0/an-older-build and this is doclens {BuildIdentity.Current}");

        WriteDocuments(_fresh);
        using var fresh = new TestTools(_fresh.Config, () => TestCorpus.FixedNow);
        TestCorpus.Data(await fresh.LoadCorpusAsync(_fresh.Root, null, CancellationToken.None));
        Snapshot(after).Should().Equal(Snapshot(fresh), "the rebuilt index holds what a fresh build reads");
    }

    /// <summary>An index this build made is not rebuilt by this build: the stamp is the build's, and it matches.</summary>
    [Fact]
    public async Task AnIndexThisBuildMade_IsKept()
    {
        using (var first = new TestTools(_handbook.Config, () => TestCorpus.FixedNow))
        {
            TestCorpus.Data(await first.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));
            first.Store.GetMeta("build").Should().Be(BuildIdentity.Current);
        }
        var log = new FakeLog();
        using var again = new TestTools(_handbook.Config, () => TestCorpus.FixedNow, log: log);
        TestCorpus.Data(await again.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));

        again.LastSyncReport!.SourcesFetched.Should().Be(0, "nothing moved, so nothing is read");
        log.Lines.Should().NotContain(l => l.Contains("was discarded", StringComparison.Ordinal));
    }

    /// <summary>
    /// Within one build: a file holding a literal U+FFFD rewritten with the
    /// byte 0xE9 normalizes to the same text, which alone would keep its zero
    /// warnings. Its bytes moved, so it is read again and the replaced byte
    /// is stated.
    /// </summary>
    [Fact]
    public async Task ABytesChangeThatNormalizesToTheSameText_IsReadAgain()
    {
        var path = _handbook.SourcePath("cafe.md");
        File.WriteAllText(path, "# Menu\n\nCaf� au lait.\n");
        File.SetLastWriteTimeUtc(path, TestCorpus.FixedNow.AddMinutes(1).UtcDateTime);
        using var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow);
        TestCorpus.Data(await tools.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));
        Warnings(tools, "cafe.md").Should().BeEmpty("a U+FFFD written as UTF-8 is a character like any other");

        File.WriteAllBytes(path, [.. "# Menu\n\nCaf"u8, 0xE9, .. " au lait.\n"u8]);
        File.SetLastWriteTimeUtc(path, TestCorpus.FixedNow.AddMinutes(2).UtcDateTime);
        TestCorpus.Data(await tools.MapAsync(CancellationToken.None));

        Warnings(tools, "cafe.md").Should().Equal(Replaced);
        tools.LastSyncReport!.SourcesChanged.Should().Be(1, "its bytes changed, whatever its text reads as");
    }

    private static string IndexFile(TestCorpus corpus) => CorpusLocation.Slashes(DataDirectory.IndexFile(
        DataDirectory.Resolve(corpus.DataDir), DataDirectory.CorpusIdFor(Path.GetFullPath(corpus.Root)), BuildIdentity.Current,
        PieceSizing.Approximate.Cut));
}
