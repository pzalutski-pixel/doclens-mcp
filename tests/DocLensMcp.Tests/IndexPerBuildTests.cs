using FluentAssertions;

namespace DocLensMcp.Tests;

// One index file per build. Two builds over one corpus do not take turns discarding and rebuilding
// each other's index: an index file is named for the build that made it, and a load deletes the
// corpus's indexes of other builds that no write has touched for 14 days.
public sealed class IndexPerBuildTests : IDisposable
{
    private readonly TestCorpus _handbook = TestCorpus.CopyExample("handbook");

    public void Dispose() => _handbook.Dispose();

    private string DataDir => DataDirectory.Resolve(_handbook.DataDir);

    private string CorpusId => DataDirectory.CorpusIdFor(Path.GetFullPath(_handbook.Root));

    private async Task<TestTools> LoadAsync(string build, FakeLog? log = null)
    {
        var tools = new TestTools(_handbook.Config with { Build = build }, () => TestCorpus.FixedNow, log: log);
        TestCorpus.Data(await tools.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));
        return tools;
    }

    /// <summary>
    /// Build A, build B, build A again: each opens its own file, so neither
    /// discards the other's index and A finds its own as it left it. With one
    /// file for both, each load would rebuild it for the other build.
    /// </summary>
    [Fact]
    public async Task TwoBuilds_EachKeepTheirOwnIndex_AndNeverDiscardTheOthers()
    {
        var log = new FakeLog();
        string first;
        using (var a = await LoadAsync("1.0.0/aaaa", log))
            first = a.Corpus.Index.FilePath;
        string second;
        using (var b = await LoadAsync("1.0.0/bbbb", log))
            second = b.Corpus.Index.FilePath;
        using (var again = await LoadAsync("1.0.0/aaaa", log))
            again.Corpus.Index.FilePath.Should().Be(first);

        second.Should().NotBe(first);
        Path.GetFileName(first).Should().Be(
            $"index.build-{DataDirectory.BuildTag("1.0.0/aaaa")}.cut-{ContentHash.Of(PieceSizing.Approximate.Cut)[..12]}.db");
        Path.GetDirectoryName(second).Should().Be(Path.GetDirectoryName(first), "both builds' indexes lie in the corpus's one folder");
        log.Lines.Should().NotContain(l => l.Contains("was discarded", StringComparison.Ordinal), "no build discards another's index");
    }

    /// <summary>
    /// A load deletes the corpus's indexes of other builds that no write has touched for 14 days, with their write-ahead
    /// logs, and logs one line for each; this build's own, another build's written yesterday, and files in the folder that
    /// are no doclens index of the corpus stay.
    /// </summary>
    [Fact]
    public async Task ALoad_DeletesTheCorpussIndexesOfOtherBuildsUntouchedFor14Days_OneLineEach()
    {
        var folder = DataDirectory.CorpusFolder(DataDir, CorpusId);
        Directory.CreateDirectory(folder);
        string Aged(string path, int daysAgo)
        {
            File.SetLastWriteTimeUtc(path, TestCorpus.FixedNow.AddDays(-daysAgo).UtcDateTime);
            return path;
        }
        string Plant(string name, int daysAgo)
        {
            File.WriteAllText(Path.Combine(folder, name), "x");
            return Aged(Path.Combine(folder, name), daysAgo);
        }
        string Index(string name, int daysAgo)
        {
            using (CorpusStore.Open(Path.Combine(folder, name), "0.9.0/cccc"))
            {
            }
            return Aged(Path.Combine(folder, name), daysAgo);
        }
        var stale = Index("index.build-dddddddddddd.db", 20);
        var staleWal = Plant("index.build-dddddddddddd.db-wal", 20);
        var older = Index("index.build-aaaaaaaaaaaa.db", 15);
        var recent = Index("index.build-bbbbbbbbbbbb.db", 1);
        var mine = Index(DataDirectory.IndexFileName("1.0.0/aaaa", PieceSizing.Approximate.Cut), 30);
        var notOurs = Plant("notes.db", 30);
        var namedOnly = Plant("index.build-cccccccccccc.db", 30);
        var log = new FakeLog();

        using (await LoadAsync("1.0.0/aaaa", log))
        {
        }

        File.Exists(stale).Should().BeFalse();
        File.Exists(staleWal).Should().BeFalse("an index's write-ahead log goes with it");
        File.Exists(older).Should().BeFalse("the corpus is loaded by this build now, so no index of another build is kept for it");
        new[] { recent, mine, notOurs, namedOnly }.Should().OnlyContain(f => File.Exists(f));
        log.Lines.Where(l => l.StartsWith("Information: data folder:", StringComparison.Ordinal)).Should().HaveCount(2);
    }
}
