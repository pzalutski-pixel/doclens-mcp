using FluentAssertions;

namespace DocLensMcp.Tests;

// Where vectors are kept and how they are found: the exact in-memory index over unit vectors, the cache file a corpus
// keeps per model profile beside its indexes, named so no build of another format and no other profile reads it, and
// the sweep of the corpus's folder that deletes a cache of another format or profile no one has used for 14 days.
public sealed class VectorStorageTests : IDisposable
{
    private readonly TestCorpus _handbook = TestCorpus.CopyExample("handbook");

    public void Dispose() => _handbook.Dispose();

    private string DataDir => DataDirectory.Resolve(_handbook.DataDir);

    private string CorpusId => DataDirectory.CorpusIdFor(Path.GetFullPath(_handbook.Root));

    private static float[] Unit(params float[] v)
    {
        var norm = (float)Math.Sqrt(v.Sum(x => x * x));
        return v.Select(x => x / norm).ToArray();
    }

    /// <summary>The index ranks by cosine, nearest first and ties by id, and a removal moves the last vector into its slot.</summary>
    [Fact]
    public void TheIndex_RanksByCosine_AndKeepsEveryVectorThroughARemoval()
    {
        var index = new VectorIndex(2);
        index.Upsert("east", Unit(1, 0));
        index.Upsert("north", Unit(0, 1));
        index.Upsert("northeast", Unit(1, 1));
        index.Upsert("also-east", Unit(1, 0));

        index.Search(Unit(1, 0.1f), 3, null).Select(h => h.Id).Should().Equal("also-east", "east", "northeast");
        index.Remove("east");
        index.Count.Should().Be(3);
        index.Search(Unit(0, 1), 3, null).Select(h => h.Id).Should().Equal("north", "northeast", "also-east");
        index.Search(Unit(0, 1), 1, null).Single().Score.Should().BeApproximately(1f, 1e-6f);
        var wrong = () => index.Upsert("three", new float[3]);
        wrong.Should().Throw<ArgumentException>().WithMessage("a vector of 3 dimensions given to an index of 2*");
    }

    /// <summary>A cache lies in its corpus's folder, named by its profile's tag and its format; an index's name is no cache's.</summary>
    [Fact]
    public void ACachesName_SaysItsProfileAndFormat()
    {
        var file = DataDirectory.VectorCacheFile(DataDir, "notes-0123abcd", ModelProfiles.BgeSmall.Identity);

        Path.GetDirectoryName(file).Should().Be(DataDirectory.CorpusFolder(DataDir, "notes-0123abcd"));
        Path.GetFileName(file).Should().Be($"vectors-{ModelProfiles.BgeSmall.Identity[..12]}-v1.db");
        DataDirectory.VectorCacheFormat(Path.GetFileName(file)).Should().BeTrue();
        DataDirectory.VectorCacheFormat("vectors-0123456789ab-v0.db").Should().BeFalse();
        DataDirectory.VectorCacheFormat("index.build-0123456789ab.db").Should().BeNull();
        DataDirectory.VectorCacheFormat("vectors-NOTHEXNOTHEX-v1.db").Should().BeNull();
        DataDirectory.VectorCacheFormat("vectors-0123456789ab.db").Should().BeNull();
    }

    /// <summary>A cache keeps vectors by their profile and key; a file stamped with another profile is reset, not read.</summary>
    [Fact]
    public void ACache_KeepsVectorsByKey_AndResetsAFileOfAnotherProfile()
    {
        var file = Path.Combine(DataDir, "vectors-aaaaaaaaaaaa-v1.db");
        var said = new List<string>();
        using (var cache = new VectorCache(file, "profile-a", said.Add))
        {
            cache.Keep(new[] { ("k1", Unit(1, 0)), ("k2", Unit(0, 1)) }, "2026-09-18T12:00:00.000Z");
            cache.Use(new[] { "k1", "k3" }, "2026-09-18T12:00:00.000Z").Keys.Should().Equal("k1");
        }
        using (var other = new VectorCache(file, "profile-b", said.Add))
            other.Use(new[] { "k1" }, "2026-09-18T12:00:00.000Z").Should().BeEmpty();

        said.Should().Equal("could not be used (it is stamped profile profile-a, not profile-b); it is made again, and its texts are embedded again");
        using var again = new VectorCache(file, "profile-a", said.Add);
        again.Use(new[] { "k1" }, "2026-09-18T12:00:00.000Z").Should().BeEmpty("the reset file holds nothing of the first profile's");
    }

    /// <summary>A prune marks used what an index still holds and deletes what no index has used for 14 days.</summary>
    [Fact]
    public void APrune_KeepsWhatIsUsed_AndDeletesWhatIsNot()
    {
        using var cache = new VectorCache(Path.Combine(DataDir, "vectors-aaaaaaaaaaaa-v1.db"), "profile-a", _ => { });
        cache.Keep(new[] { ("old-used", Unit(1, 0)), ("old-unused", Unit(0, 1)) }, "2026-08-01T00:00:00.000Z");

        cache.Prune(new[] { "old-used" }, "2026-09-18T12:00:00.000Z", "2026-09-04T12:00:00.000Z").Should().Be(1);
        cache.Use(new[] { "old-used", "old-unused" }, "2026-09-18T12:00:00.000Z").Keys.Should().Equal("old-used");
    }

    /// <summary>A vector cache of <paramref name="profile"/> holding key <c>k</c>, last written <paramref name="daysAgo"/> days ago.</summary>
    private static string PlantCache(string folder, string name, int daysAgo, string profile = "profile")
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        using (var cache = new VectorCache(path, profile, _ => { }))
            cache.Keep(new[] { ("k", Unit(1, 0)) }, "2026-09-18T12:00:00.000Z");
        File.SetLastWriteTimeUtc(path, TestCorpus.FixedNow.AddDays(-daysAgo).UtcDateTime);
        return path;
    }

    /// <summary>
    /// A load with a profile deletes from the corpus's folder its caches of another format, and of another profile, once
    /// unwritten for 14 days; the profile it is opened with keeps its cache however old, a cache used 13 days ago stays,
    /// and another corpus's caches, in its folder or the data directory's root, are never touched.
    /// </summary>
    [Fact]
    public async Task ALoad_DeletesTheCorpussCachesOfOtherFormatsAndProfilesNoOneHasUsedFor14Days()
    {
        var embedder = new FakeEmbedder();
        var folder = DataDirectory.CorpusFolder(DataDir, CorpusId);
        var inUse = PlantCache(folder, DataDirectory.VectorCacheFileName(embedder.Identity), 20, embedder.Identity);
        var otherFormat = PlantCache(folder, "vectors-bbbbbbbbbbbb-v0.db", 15);
        var dropped = PlantCache(folder, "vectors-aaaaaaaaaaaa-v1.db", 15);
        var recent = PlantCache(folder, "vectors-cccccccccccc-v1.db", 13);
        var anotherCorpus = PlantCache(DataDirectory.CorpusFolder(DataDir, "gone-22222222"), "vectors-aaaaaaaaaaaa-v1.db", 30);
        var inTheRoot = PlantCache(DataDir, "vectors-aaaaaaaaaaaa-v1.db", 30);
        var log = new FakeLog();

        using (var tools = FakeEmbedder.Tools(_handbook.Config, embedder, log: log))
        {
            TestCorpus.Data(await tools.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));
            await tools.Composed.Embeddings.SettledAsync(CancellationToken.None);
        }

        File.Exists(otherFormat).Should().BeFalse("no build of this format reads a cache of another");
        File.Exists(dropped).Should().BeFalse("the corpus is opened with another profile, and this one was unused for 15 days");
        File.Exists(recent).Should().BeTrue("it was used 13 days ago");
        File.Exists(anotherCorpus).Should().BeTrue("another corpus's folder is never swept by this corpus's server");
        File.Exists(inTheRoot).Should().BeTrue("nor the data directory's root");
        using (var kept = new VectorCache(inUse, embedder.Identity, _ => { }))
            kept.Use(new[] { "k" }, "2026-09-18T12:00:00.000Z").Keys.Should().Equal(new[] { "k" }, "the profile in use keeps its cache");
        log.Lines.Where(l => l.StartsWith("Information: data folder:", StringComparison.Ordinal)).Should().HaveCount(2);
    }
}
