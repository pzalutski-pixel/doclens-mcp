using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// Each corpus keeps its files in a folder of its own in the data directory, corpora/<corpus id>/, and the model files in
// models/ are shared. A server writes and sweeps only its own corpus's files: another corpus's folder and every file in
// the data directory's root stay as they are.
public sealed class CorpusFolderTests : IDisposable
{
    private readonly TestCorpus _handbook = TestCorpus.CopyExample("handbook");

    public void Dispose() => _handbook.Dispose();

    private string DataDir => DataDirectory.Resolve(_handbook.DataDir);

    private string CorpusId => DataDirectory.CorpusIdFor(Path.GetFullPath(_handbook.Root));

    private string Folder => DataDirectory.CorpusFolder(DataDir, CorpusId);

    private static async Task LoadAndSettleAsync(TestTools tools, string corpusPath)
    {
        TestCorpus.Data(await tools.LoadCorpusAsync(corpusPath, null, CancellationToken.None));
        await tools.Composed.Embeddings.SettledAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static string Aged(string path, int daysAgo)
    {
        File.SetLastWriteTimeUtc(path, TestCorpus.FixedNow.AddDays(-daysAgo).UtcDateTime);
        return path;
    }

    /// <summary>A doclens index of another build, last written 30 days ago.</summary>
    private static string PlantIndex(string folder, string name)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        using (CorpusStore.Open(path, "0.9.0/cccc"))
        {
        }
        return Aged(path, 30);
    }

    private static string Plant(string folder, string name, string text, int daysAgo = 30)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, text);
        return Aged(path, daysAgo);
    }

    /// <summary>What every file under <paramref name="root"/> outside <paramref name="except"/> holds and when it was written.</summary>
    private static Dictionary<string, (string Hash, DateTime Written)> Fingerprints(string root, string except, SearchOption depth) =>
        Directory.EnumerateFiles(root, "*", depth)
            .Where(f => !f.StartsWith(except + Path.DirectorySeparatorChar, StringComparison.Ordinal) && f != except)
            .Order(StringComparer.Ordinal)
            .ToDictionary(f => f, f => (Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))),
                File.GetLastWriteTimeUtc(f)));

    /// <summary>
    /// A load keeps the index and the vector cache in the corpus's own folder and writes nothing else in the data
    /// directory; health_check names the folder.
    /// </summary>
    [Fact]
    public async Task ACorpus_KeepsItsIndexAndVectorCacheInItsOwnFolder_AndHealthCheckNamesIt()
    {
        var embedder = new FakeEmbedder();
        using (var tools = FakeEmbedder.Tools(_handbook.Config, embedder))
        {
            await LoadAndSettleAsync(tools, _handbook.Root);
            var corpus = TestCorpus.Data(await tools.GetHealthCheckAsync(CancellationToken.None))["corpus"]!;
            corpus["dataFolder"]!.Value<string>().Should().Be(CorpusLocation.Slashes(Folder));
            corpus["indexFile"]!.Value<string>().Should().Be(
                CorpusLocation.Slashes(DataDirectory.IndexFile(DataDir, CorpusId, _handbook.Config.Build, PieceSizing.Approximate.Cut)));
        }

        Directory.EnumerateFileSystemEntries(DataDir).Select(Path.GetFileName).Should().Equal("corpora");
        Directory.EnumerateFileSystemEntries(Path.Combine(DataDir, "corpora")).Select(Path.GetFileName).Should().Equal(CorpusId);
        Directory.EnumerateFiles(Folder).Select(Path.GetFileName).Should()
            .Contain(new[]
            {
                DataDirectory.IndexFileName(_handbook.Config.Build, PieceSizing.Approximate.Cut), DataDirectory.VectorCacheFileName(embedder.Identity)
            })
            .And.OnlyContain(name => IsAnIndexOrCache(name!));
        Path.GetDirectoryName(DataDirectory.ModelsFolder(DataDir)).Should().Be(DataDir, "the models folder is shared, beside corpora");
    }

    /// <summary>
    /// Two corpora in one data directory: another corpus's folder, with an index of another build and a vector cache of
    /// another format each 30 days unwritten, and the data directory's root, with an index of another build and a vector
    /// cache of another format each 30 days unwritten and a user's file, are left exactly as they were by this corpus's
    /// load and sweep.
    /// </summary>
    [Fact]
    public async Task TwoCorporaInOneDataDirectory_NeverTouchEachOthersFolders_NorTheRoot()
    {
        var otherRoot = Path.Combine(Path.GetDirectoryName(_handbook.Root)!, "other");
        Plant(otherRoot, "notes.md", "# Notes\n\nThe queue drains oldest first.\n", 0);
        var otherId = DataDirectory.CorpusIdFor(otherRoot);
        using (var other = new TestTools(_handbook.Config with { Build = "1.0.0/bbbb" }, () => TestCorpus.FixedNow))
            TestCorpus.Data(await other.LoadCorpusAsync(otherRoot, null, CancellationToken.None));
        var otherFolder = DataDirectory.CorpusFolder(DataDir, otherId);
        Aged(DataDirectory.IndexFile(DataDir, otherId, "1.0.0/bbbb", PieceSizing.Approximate.Cut), 30);
        PlantIndex(otherFolder, "index.build-dddddddddddd.db");
        Plant(otherFolder, "vectors-aaaaaaaaaaaa-v0.db", "SQLite format 3");
        Plant(otherFolder, "readme.txt", "another corpus's");
        PlantIndex(DataDir, "index.build-dddddddddddd.db");
        Plant(DataDir, "vectors-aaaaaaaaaaaa-v0.db", "SQLite format 3");
        Plant(DataDir, "notes.db", "the user's own");
        var before = Fingerprints(DataDir, Folder, SearchOption.AllDirectories);

        using (var tools = new TestTools(_handbook.Config with { Build = "1.0.0/aaaa" }, () => TestCorpus.FixedNow))
            TestCorpus.Data(await tools.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));

        Fingerprints(DataDir, Folder, SearchOption.AllDirectories).Should().Equal(before,
            "no file outside the corpus's own folder is written, deleted or given a companion");
        Directory.EnumerateFiles(Folder).Select(Path.GetFileName).Should().OnlyContain(name => IsAnIndexOrCache(name!));
    }

    /// <summary>Whether a name in a corpus's folder is one of its index files or vector caches, or a companion of one.</summary>
    private static bool IsAnIndexOrCache(string name) =>
        name.StartsWith("index.build-", StringComparison.Ordinal) || name.StartsWith("vectors-", StringComparison.Ordinal);
}
