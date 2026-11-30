using FluentAssertions;

namespace DocLensMcp.Tests;

// Index files never live inside the source tree, and a corpus keeps the same
// id across sessions so its index is found again. Two corpora that
// merely share a folder name must never share an index.
public class DataDirectoryTests
{
    /// <summary>The volume root of this machine ("C:\" or "/"), so the cases below are absolute yet portable.</summary>
    private static string Root => Path.GetPathRoot(Path.GetFullPath("."))!;

    [Fact]
    public void Resolve_ReturnsTheFullPathOfAConfiguredDirectory()
    {
        var relative = Path.Combine("some", "path");
        var resolved = DataDirectory.Resolve(relative);

        Path.IsPathRooted(resolved).Should().BeTrue("a data directory is always absolute");
        resolved.Should().Be(Path.GetFullPath(relative));
        resolved.Should().EndWith(Path.Combine("some", "path"));
    }

    [Fact]
    public void Resolve_CollapsesDotSegments()
    {
        var messy = Path.Combine(Root, "data", "sub", "..", "doclens-x");

        DataDirectory.Resolve(messy).Should().Be(Path.Combine(Root, "data", "doclens-x"));
    }

    [Fact]
    public void Resolve_WithNothingConfigured_EndsInDoclens()
    {
        var fallback = DataDirectory.Resolve(null);

        Path.IsPathRooted(fallback).Should().BeTrue();
        Path.GetFileName(fallback).Should().Be("doclens");
        fallback.Should().EndWith($"{Path.DirectorySeparatorChar}doclens");
        fallback.Should().Be(Path.Combine(DataDirectory.PlatformBase(), "doclens"));
        DataDirectory.Resolve("").Should().Be(fallback, "an empty setting is no setting");
        DataDirectory.Resolve("   ").Should().Be(fallback, "a whitespace setting is no setting");
    }

    [Fact]
    public void CorpusIdFor_IsStableForTheSamePath()
    {
        var dir = Path.Combine(Root, "corpora", "docs");

        var first = DataDirectory.CorpusIdFor(dir);
        DataDirectory.CorpusIdFor(dir).Should().Be(first, "the same corpus must find its index again next session");
        first.Should().MatchRegex("^docs-[0-9a-f]{8}$");
        first.Length.Should().Be(13, "'docs' + '-' + 8 hex");
    }

    [Fact]
    public void CorpusIdFor_IgnoresATrailingSeparator()
    {
        var dir = Path.Combine(Root, "corpora", "docs");

        var id = DataDirectory.CorpusIdFor(dir + Path.DirectorySeparatorChar);
        id.Should().Be(DataDirectory.CorpusIdFor(dir));
        id.Should().MatchRegex("^docs-[0-9a-f]{8}$", "the trailing separator is not part of the leaf name");
    }

    [Fact]
    public void CorpusIdFor_IgnoresTheSeparatorSpelling()
    {
        var canonical = Path.Combine(Root, "corpora", "docs");
        var doubled = Path.Combine(Root, "corpora") + Path.DirectorySeparatorChar + Path.DirectorySeparatorChar + "docs";

        DataDirectory.CorpusIdFor(doubled).Should().Be(DataDirectory.CorpusIdFor(canonical));
        DataDirectory.CorpusIdFor(doubled).Should().MatchRegex("^docs-[0-9a-f]{8}$");
        if (OperatingSystem.IsWindows())
        {
            DataDirectory.CorpusIdFor(@"C:\X\Docs").Should().Be(DataDirectory.CorpusIdFor("C:/X/Docs"),
                "Windows accepts either slash for the same directory");
        }
        else
        {
            DataDirectory.CorpusIdFor("/x/docs/").Should().Be(DataDirectory.CorpusIdFor("/x/docs"));
        }
    }

    [Fact]
    public void CorpusIdFor_DiffersForTwoDirectoriesWithTheSameLeafName()
    {
        var a = DataDirectory.CorpusIdFor(Path.Combine(Root, "team-a", "docs"));
        var b = DataDirectory.CorpusIdFor(Path.Combine(Root, "team-b", "docs"));

        a.Should().StartWith("docs-");
        b.Should().StartWith("docs-");
        a.Should().NotBe(b, "the 8 hex chars hash the full path, not the leaf name");
    }

    [Fact]
    public void CorpusIdFor_SlugsTheLeafName()
    {
        var id = DataDirectory.CorpusIdFor(Path.Combine(Root, "corpora", "My Docs!"));

        // "My Docs!" -> lower-cased, every non-alphanumeric run becomes '-', the trailing '-' is trimmed.
        id[..8].Should().Be("my-docs-");
        id.Should().MatchRegex("^my-docs-[0-9a-f]{8}$");
        id.Length.Should().Be(16, "'my-docs' + '-' + 8 hex");
    }

    [Fact]
    public void CorpusIdFor_TruncatesALongSlugToFortyChars()
    {
        var id = DataDirectory.CorpusIdFor(Path.Combine(Root, new string('a', 50)));

        id.Should().StartWith(new string('a', 40) + "-");
        id.Length.Should().Be(49, "40 slug chars + '-' + 8 hex");
    }

    [Fact]
    public void CorpusIdFor_FallsBackToCorpusWhenTheLeafHasNoAlphanumerics()
    {
        var id = DataDirectory.CorpusIdFor(Path.Combine(Root, "corpora", "!!!"));

        id.Should().MatchRegex("^corpus-[0-9a-f]{8}$");
        id.Length.Should().Be(15, "'corpus' + '-' + 8 hex");
    }

    [Fact]
    public void CorpusIdFor_CaseFoldingFollowsTheFileSystem()
    {
        if (OperatingSystem.IsWindows())
        {
            // SHA-256("c:/x/docs") begins fd1e92c9; the slug is always lower-cased.
            DataDirectory.CorpusIdFor(@"C:\X\Docs").Should().Be("docs-fd1e92c9");
            DataDirectory.CorpusIdFor(@"c:\x\docs").Should().Be("docs-fd1e92c9",
                "Windows treats the two casings as the same directory");
        }
        else
        {
            DataDirectory.CorpusIdFor("/X/Docs").Should().NotBe(DataDirectory.CorpusIdFor("/x/docs"),
                "POSIX paths are case sensitive, so these are two different corpora");
            DataDirectory.CorpusIdFor("/X/Docs").Should().MatchRegex("^docs-[0-9a-f]{8}$",
                "the slug is lower-cased even where the path is not folded");
        }
    }

    /// <summary>
    /// Containment depends on where a directory is, not how it is spelled, so the check reads through
    /// links. The data directory usually does not exist on a first run, so the nearest existing
    /// ancestor is resolved and the segments below it are put back on.
    /// </summary>
    [Fact]
    public void IsInside_ReadsThroughALink_EvenForAPathThatDoesNotExistYet()
    {
        var root = Path.Combine(Path.GetTempPath(), "doclens-linkcheck-" + Guid.NewGuid().ToString("N")[..8]);
        var corpus = Path.Combine(root, "corpus");
        Directory.CreateDirectory(Path.Combine(corpus, "index"));
        var link = Path.Combine(root, "data");

        var problem = PlatformLinks.TryLinkDirectory(link, Path.Combine(corpus, "index"));
        try
        {
            if (problem != null)
            {
                PlatformLinks.RefusedByThePlatform(problem);
                return;
            }

            DataDirectory.IsInside(link, corpus).Should().BeTrue(
                "the link's own path is outside the corpus and the directory it names is inside it");
            DataDirectory.IsInside(Path.Combine(link, "not-created-yet"), corpus).Should().BeTrue(
                "a data directory doclens has not created yet leads wherever its nearest existing ancestor leads");
            DataDirectory.IsInside(root, corpus).Should().BeFalse(
                "the directory the corpus sits in is not inside the corpus");
        }
        finally
        {
            if (Directory.Exists(link))
                Directory.Delete(link);
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// An index file is named by the build's tag and .db, so each build keeps its own index, and lies
    /// in the corpus's own folder under corpora, named by the corpus id, beside its vector caches.
    /// </summary>
    [Fact]
    public void IndexFile_IsTheBuildsTagAndDb_InTheCorpussOwnFolder()
    {
        var dir = Path.Combine(Root, "data", "doclens");
        var tag = DataDirectory.BuildTag("1.0.0/abc");
        var folder = Path.Combine(dir, "corpora", "docs-fd1e92c9");

        tag.Should().MatchRegex("^[0-9a-f]{12}$");
        DataDirectory.BuildTag("1.0.0/abd").Should().NotBe(tag, "another build is another file");
        DataDirectory.CorpusFolder(dir, "docs-fd1e92c9").Should().Be(folder);
        var cut = ContentHash.Of("approximate tokens of four characters, at most 400 a piece")[..12];
        DataDirectory.IndexFile(dir, "docs-fd1e92c9", "1.0.0/abc", PieceSizing.Approximate.Cut)
            .Should().Be(Path.Combine(folder, $"index.build-{tag}.cut-{cut}.db"), "the folder names the corpus, so the names inside do not repeat its id");
        DataDirectory.IndexFile(dir, "docs-fd1e92c9", "1.0.0/abc", "the tokens of a model, at most 400 a piece within a window of 512")
            .Should().NotBe(DataDirectory.IndexFile(dir, "docs-fd1e92c9", "1.0.0/abc", PieceSizing.Approximate.Cut),
                "pieces cut another way are another file");
        DataDirectory.VectorCacheFile(dir, "docs-fd1e92c9", "0123456789abcdef").Should().Be(Path.Combine(folder, "vectors-0123456789ab-v1.db"));
        Path.GetExtension(DataDirectory.IndexFile(dir, "scheduler-0123abcd", "1.0.0/abc", PieceSizing.Approximate.Cut)).Should().Be(".db");
        DataDirectory.ModelsFolder(dir).Should().Be(Path.Combine(dir, "models"), "the model files are shared, outside every corpus's folder");
    }
}
