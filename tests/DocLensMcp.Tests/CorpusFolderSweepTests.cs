using FluentAssertions;
using Microsoft.Data.Sqlite;

namespace DocLensMcp.Tests;

// A server sweeps the folder of the corpus it opens, and only what it can prove is that corpus's and unused. A name proves
// nothing: a file named as the corpus's index is proved an index by reads that write nothing before its lock is taken, so
// a user's database named like one stays as it is, with no lock left beside it, and an index a server has open is held
// against the sweep by the lock every server with it open shares.
public sealed class CorpusFolderSweepTests : IDisposable
{
    private readonly TestCorpus _handbook = TestCorpus.CopyExample("handbook");

    public void Dispose() => _handbook.Dispose();

    private string DataDir => DataDirectory.Resolve(_handbook.DataDir);

    private string CorpusId => DataDirectory.CorpusIdFor(Path.GetFullPath(_handbook.Root));

    private string Folder => DataDirectory.CorpusFolder(DataDir, CorpusId);

    /// <summary>A build of doclens over the handbook, loaded.</summary>
    private async Task<TestTools> LoadAsync(string build)
    {
        var tools = new TestTools(_handbook.Config with { Build = build }, () => TestCorpus.FixedNow);
        TestCorpus.Data(await tools.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));
        return tools;
    }

    /// <summary>The handbook's folder swept as a server of the test build, cutting approximately with no embedding profile, opens it.</summary>
    private IReadOnlyList<SweptFile> Sweep() =>
        CorpusFolderSweep.Sweep(Folder, _handbook.Config.Build, PieceSizing.Approximate.Cut, null, TestCorpus.FixedNow);

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ConnectionString);
        connection.Open();
        return connection;
    }

    private static List<string> Strings(string path, string sql)
    {
        using var connection = Open(path);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var found = new List<string>();
        while (reader.Read())
            found.Add(reader.GetString(0));
        return found;
    }

    private static string Aged(string path, int daysAgo)
    {
        File.SetLastWriteTimeUtc(path, TestCorpus.FixedNow.AddDays(-daysAgo).UtcDateTime);
        return path;
    }

    /// <summary>A doclens index of another build in the handbook's folder, last written <paramref name="daysAgo"/> days ago.</summary>
    private string PlantIndex(string name, int daysAgo)
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, name);
        using (CorpusStore.Open(path, "0.9.0/cccc"))
        {
        }
        return Aged(path, daysAgo);
    }

    /// <summary>A database holding photos in the handbook's folder, last written <paramref name="daysAgo"/> days ago.</summary>
    private string PlantPhotos(string name, int daysAgo)
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, name);
        using (var connection = Open(path))
        {
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE photos (id INTEGER PRIMARY KEY, name TEXT); INSERT INTO photos(name) VALUES ('beach.jpg');";
            command.ExecuteNonQuery();
        }
        return Aged(path, daysAgo);
    }

    /// <summary>A WAL-mode database holding notes in the handbook's folder, last written 30 days ago.</summary>
    private string PlantWalNotes(string name)
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, name);
        using (var connection = Open(path))
        {
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode = WAL; CREATE TABLE notes (id INTEGER PRIMARY KEY, body TEXT); INSERT INTO notes(body) VALUES ('milk');";
            command.ExecuteNonQuery();
        }
        return Aged(path, 30);
    }

    /// <summary>What a file holds and when it was written: the sweep must leave both as they were.</summary>
    private static (string Hash, DateTime Written) Fingerprint(string path) =>
        (Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))), File.GetLastWriteTimeUtc(path));

    /// <summary>
    /// A database named as an index of another build of the handbook and holding photos, as old as a real index of another
    /// build beside it: the load opens it, reads it, finds no doclens index, and it stays with its rows and no lock beside
    /// it. The real index is deleted.
    /// </summary>
    [Fact]
    public async Task ALoad_KeepsAnIndexNamedDatabaseHoldingOtherTables_AndLeavesNoLockBesideIt()
    {
        var stale = PlantIndex("index.build-bbbbbbbbbbbb.db", 30);
        var photos = PlantPhotos("index.build-0123456789ab.db", 30);

        using (await LoadAsync("1.0.0/aaaa"))
        {
        }

        File.Exists(stale).Should().BeFalse("an index of another build unwritten for 14 days goes");
        File.Exists(photos).Should().BeTrue("a file named like an index and holding photos is not doclens's");
        Strings(photos, "SELECT name FROM photos").Should().Equal("beach.jpg");
        File.Exists(photos + IndexLock.Suffix).Should().BeFalse("the sweep leaves no lock beside a file it did not delete");
    }

    /// <summary>
    /// A user's database named as an index of the handbook, with the user's own lock file beside it, and WAL-mode databases
    /// named as an index and as a vector cache of the handbook, untouched for 30 days, are left exactly as they are. Locking
    /// a file before proving it would delete the user's lock on release, and a plain read-only open of a WAL database can
    /// leave a log and a shared-memory file, so proof comes first by reads that write nothing (the header, then an immutable
    /// read-only open), and only a file proved doclens's is locked.
    /// </summary>
    [Fact]
    public void TheSweep_TouchesNothingItCannotProve_NotALockBesideIt_NorAWalDatabasesSidecars()
    {
        var photos = PlantPhotos("index.build-aaaaaaaaaaaa.db", 30);
        var userLock = photos + IndexLock.Suffix;
        File.WriteAllText(userLock, "the user's own");
        Aged(userLock, 30);
        PlantWalNotes("index.build-cccccccccccc.db");
        PlantWalNotes("vectors-aaaaaaaaaaaa-v0.db");
        var before = Directory.EnumerateFiles(Folder).Order(StringComparer.Ordinal).ToDictionary(f => f, Fingerprint);
        before.Keys.Select(Path.GetFileName).Should().Equal("index.build-aaaaaaaaaaaa.db", "index.build-aaaaaaaaaaaa.db.lock",
            "index.build-cccccccccccc.db", "vectors-aaaaaaaaaaaa-v0.db");

        Sweep().Should().BeEmpty();

        Directory.EnumerateFiles(Folder).Order(StringComparer.Ordinal).ToDictionary(f => f, Fingerprint).Should().Equal(before,
            "no file the sweep cannot prove is doclens's is written, deleted or given a companion");
    }

    /// <summary>
    /// A server holds the lock beside the index it has open, and the sweep cannot take it alone until the
    /// server closes. Two servers of one build on one corpus, two sessions in one repository, open one
    /// index together: the lock is shared by every server that holds it, and only the sweep takes it alone.
    /// </summary>
    [Fact]
    public async Task AnIndexAServerHasOpen_IsHeldAgainstTheSweep()
    {
        var index = DataDirectory.IndexFile(DataDir, CorpusId, "1.0.0/aaaa", PieceSizing.Approximate.Cut);
        using (var first = await LoadAsync("1.0.0/aaaa"))
        {
            using (var second = await LoadAsync("1.0.0/aaaa"))
            {
                second.Corpus.Index.FilePath.Should().Be(first.Corpus.Index.FilePath);
                TestCorpus.Data(await first.MapAsync(CancellationToken.None));
                TestCorpus.Data(await second.MapAsync(CancellationToken.None));
                IndexLock.TakeAlone(index).Should().BeNull("two servers hold it");
            }
            IndexLock.TakeAlone(index).Should().BeNull("the server still open holds it");
            using var other = IndexLock.Keep(index, TimeProvider.System, CancellationToken.None);
        }

        using var alone = IndexLock.TakeAlone(index);
        alone.Should().NotBeNull("no server holds it now");
    }

    /// <summary>
    /// An index of another build, unwritten for 30 days, that a server of that build holds open stays through a load of
    /// this build, which sweeps the folder; once that server lets it go, the next sweep deletes it with its lock.
    /// </summary>
    [Fact]
    public async Task AnIndexOfAnotherBuildThatAServerHolds_StaysThroughALoad_AndGoesOnceLetGo()
    {
        var stale = PlantIndex("index.build-bbbbbbbbbbbb.db", 30);
        using (IndexLock.Keep(stale, TimeProvider.System, CancellationToken.None))
        {
            using (await LoadAsync("1.0.0/aaaa"))
            {
            }
            File.Exists(stale).Should().BeTrue("a server of its build holds it");
        }

        Sweep().Select(s => s.Path).Should().Equal(stale);
        File.Exists(stale).Should().BeFalse();
        File.Exists(stale + IndexLock.Suffix).Should().BeFalse("its lock goes with it");
    }
}
