using FluentAssertions;
using Microsoft.Data.Sqlite;

namespace DocLensMcp.Tests;

/// <summary>
/// The index file itself: what <c>CorpusStore.Open</c> creates, what it
/// refuses, and the statement splitter the schema is applied through. Nothing
/// here goes near a corpus — a store is a file.
/// </summary>
public sealed class CorpusStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "doclens-tests", "store-" + Guid.NewGuid().ToString("N"));

    private string File(string name) => Path.Combine(_dir, name);

    /// <summary>
    /// Deletes every index this class opened. A failure here is not swallowed: it means a
    /// CorpusStore was left open, which is what these tests exist to catch.
    /// </summary>
    public void Dispose()
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (Directory.Exists(_dir))
                    Directory.Delete(_dir, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 10)
                    throw new IOException($"{_dir} still held after {attempt} attempts: {ex.Message}", ex);
                Thread.Sleep(50);
            }
        }
    }

    [Fact]
    public void AFreshFile_GetsTheCurrentSchemaAndItsVersion()
    {
        using var store = CorpusStore.Open(File("fresh.db"), BuildIdentity.Current);

        store.GetMeta("schema_version").Should().Be("32", "a new index is stamped with the version that built it");
        CorpusSchema.Version.Should().Be(32, "an index holds the sources, the pieces they are cut into with the key of the text each is embedded from "
            + "and the label of the list item each is a piece of and what each is searched by when that is not its text, "
            + "and the pieces' full-text index and its vocabulary, "
            + "and a schema that changed is a new version, so each index built before it is rebuilt once");

        var tables = store.Query("SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name",
            r => r.GetString(0));
        tables.Where(t => !t.StartsWith("units_fts_", StringComparison.Ordinal) && !t.StartsWith("sqlite_", StringComparison.Ordinal))
            .Should().Equal(new[] { "meta", "sources", "units", "units_fts", "units_vocab" },
                "the schema's tables and no other, beside the full-text index's own and SQLite's");
    }

    [Fact]
    public void TheSchemaIndexesUnitsBySourceAndTextKey()
    {
        using var store = CorpusStore.Open(File("indexes.db"), BuildIdentity.Current);

        store.GetMeta("schema_version").Should().Be("32");

        var indexes = store.Query("SELECT name FROM sqlite_master WHERE type = 'index' AND name LIKE 'ix_%' ORDER BY name",
            r => r.GetString(0));

        // A sync reads a source's sections for every changed document; without this it scans every unit.
        indexes.Should().Equal(new[] { "ix_units_embed_key", "ix_units_source" },
            "a sync reads a document's units by its source, and the embedding worker reads a text by its key");
    }

    [Fact]
    public void ReopeningAnIndex_IsANoOp_AndKeepsTheData()
    {
        var path = File("reopen.db");
        using (var first = CorpusStore.Open(path, BuildIdentity.Current))
        {
            first.SetMeta("corpus_id", "corpus-abcd1234");
        }
        SqliteConnection.ClearAllPools();

        using var again = CorpusStore.Open(path, BuildIdentity.Current);
        again.GetMeta("schema_version").Should().Be("32");
        again.GetMeta("corpus_id").Should().Be("corpus-abcd1234", "opening an index of the current schema changes nothing");
    }

    /// <summary>
    /// A path SQLite cannot open at all - a directory where the index file
    /// belongs. Open fails, and every object it made on the way is released:
    /// the connection is opened inside the try that disposes the store, so
    /// there is no path out of Open that leaves a handle behind.
    /// </summary>
    [Fact]
    public void APathThatCannotBeOpened_IsRefused_AndLeavesNothingHoldingIt()
    {
        var path = File("not-a-file.db");
        Directory.CreateDirectory(path);

        var open = () => CorpusStore.Open(path, BuildIdentity.Current);
        open.Should().Throw<SqliteException>().Which.SqliteErrorCode.Should().Be(14, "SQLITE_CANTOPEN");

        var delete = () => Directory.Delete(path);
        delete.Should().NotThrow("a store the caller never received must not leave an open connection behind");
        Directory.Exists(path).Should().BeFalse();
    }

    [Fact]
    public void SplitStatements_EndsAStatementOnASemicolon_ButNotOneInsideALiteral()
    {
        // A DDL default like 'a;b' is one value, not two statements. The splitter
        // that applies the schema has to know the difference, or a future default
        // with a semicolon in it would silently apply half a CREATE TABLE.
        CorpusSchema.SplitStatements("CREATE TABLE t (a TEXT DEFAULT 'a;b');\nCREATE INDEX i ON t(a);")
            .Should().Equal("CREATE TABLE t (a TEXT DEFAULT 'a;b')", "CREATE INDEX i ON t(a)");

        // A doubled quote is an escaped quote inside the literal, not the end of it.
        CorpusSchema.SplitStatements("INSERT INTO t VALUES ('it''s; fine'); SELECT 1;")
            .Should().Equal("INSERT INTO t VALUES ('it''s; fine')", "SELECT 1");

        // Empty pieces and a missing trailing semicolon are both fine.
        CorpusSchema.SplitStatements(";;\n  SELECT 1  ;;\nSELECT 2").Should().Equal("SELECT 1", "SELECT 2");
        CorpusSchema.SplitStatements("   ").Should().BeEmpty();

        // The real schema splits into the statements it is written as: one list,
        // every statement a CREATE, nothing an older file needs replayed.
        var statements = CorpusSchema.SplitStatements(CorpusSchema.Statements).ToList();
        statements.Count.Should().Be(7, "5 tables, 2 indexes");
        statements.Should().OnlyContain(s => s.StartsWith("CREATE", StringComparison.Ordinal),
            "an index is rebuilt, never migrated: no ALTER, no UPDATE");
    }

    /// <summary>
    /// The connection's own patience for a lock somebody else holds. It is not
    /// the same thing as the connection string's DefaultTimeout: that one is
    /// Microsoft.Data.Sqlite's managed retry around a command it prepares, and
    /// it is not consulted by anything SQLite does on its own — a commit that
    /// has to wait for a reader, or the checkpoint sqlite3_close runs on the
    /// last connection out. Those ask SQLite's busy handler, and a busy handler
    /// of zero gives up the instant it is asked.
    /// </summary>
    [Fact]
    public void AnOpenedIndex_GivesSqlitesOwnBusyHandlerTheTimeoutTheClassPromises()
    {
        using var store = CorpusStore.Open(File("busy.db"), BuildIdentity.Current);

        store.Scalar<long>("PRAGMA busy_timeout").Should().Be(CorpusStore.BusyTimeoutSeconds * 1000,
            "concurrent sessions serialize on SQLite's lock and the busy timeout");
        CorpusStore.BusyTimeoutSeconds.Should().Be(30);
    }

    /// <summary>
    /// Every MCP client starts its own doclens, and two of them pointed at one
    /// data directory create the index at the same instant. The decision to
    /// build and the build are one immediate transaction, so the loser of the
    /// race waits for the winner and then finds every table already there —
    /// never builds over tables the winner has not committed, and never takes
    /// the winner's fresh index for one to rebuild.
    /// </summary>
    [Fact]
    public void ManyOpenersOfOneFreshIndex_AllReachTheCurrentSchema()
    {
        var path = File("parallel.db");
        var failures = new System.Collections.Concurrent.ConcurrentBag<string>();
        var versions = new System.Collections.Concurrent.ConcurrentBag<string?>();

        Parallel.For(0, 8, _ =>
        {
            try
            {
                using var store = CorpusStore.Open(path, BuildIdentity.Current);
                versions.Add(store.GetMeta("schema_version"));
                store.Scalar<long>("SELECT count(*) FROM units_fts").Should().Be(0,
                    "the table has to exist by the time this opener is handed a store");
            }
            catch (Exception ex)
            {
                failures.Add($"{ex.GetType().Name}: {ex.Message}");
            }
        });

        failures.Should().BeEmpty("eight openers of one fresh index all have to succeed:"
            + Environment.NewLine + string.Join(Environment.NewLine, failures));
        versions.Should().HaveCount(8).And.OnlyContain(v => v == "32");

        using var reader = CorpusStore.Open(path, BuildIdentity.Current);
        reader.Query("SELECT name FROM sqlite_master WHERE type = 'index' AND name LIKE 'ix_%' ORDER BY name",
            r => r.GetString(0))
            .Should().Contain("ix_units_source", "the race left the indexes in place exactly once");
    }

    // ---- the rebuild rule ---------------------------------------------------

    /// <summary>Why the index at <paramref name="path"/> was built again when a server opened it, or null.</summary>
    private static string? RebuiltBecause(string path)
    {
        using var index = CorpusIndex.Open(path, BuildIdentity.Current, null, TimeProvider.System, CancellationToken.None);
        return index.RebuiltBecause;
    }

    /// <summary>
    /// An index stamped with any version but this build's is a cache of
    /// something else: older or newer, it is emptied and built again, and
    /// says why; neither is migrated in place or refused.
    /// </summary>
    [Theory]
    [InlineData("1")]
    [InlineData("31")]
    [InlineData("33")]
    public void AnIndexStampedWithAnotherVersion_IsEmptiedAndBuiltAgain(string stamp)
    {
        var path = File($"v{stamp}.db");
        using (var seed = CorpusStore.Open(path, BuildIdentity.Current))
        {
            seed.SetMeta("schema_version", stamp);
            seed.SetMeta("corpus_id", "corpus-stale");
        }
        SqliteConnection.ClearAllPools();

        RebuiltBecause(path).Should().Be($"it was built at schema version {stamp} and this doclens builds version 32");

        using var store = CorpusStore.Open(path, BuildIdentity.Current);
        store.GetMeta("schema_version").Should().Be("32");
        store.GetMeta("corpus_id").Should().BeNull("a rebuild keeps nothing the discarded index held");
        TableNames(store).Should().Contain(CorpusSchema.DeclaredTables());
    }

    /// <summary>A file stamped with this build's version but missing a table is not an index this build answers from.</summary>
    [Fact]
    public void AFileMissingATable_IsEmptiedAndBuiltAgain()
    {
        var path = File("dropped.db");
        using (var seed = CorpusStore.Open(path, BuildIdentity.Current))
            seed.SetMeta("corpus_id", "corpus-dropped");
        SqliteConnection.ClearAllPools();
        PlantRaw(path, "DROP TABLE units_fts");

        RebuiltBecause(path).Should().Be("it is missing table(s) units_fts");

        using var store = CorpusStore.Open(path, BuildIdentity.Current);
        store.Scalar<long>("SELECT count(*) FROM units_fts").Should().Be(0);
        store.GetMeta("corpus_id").Should().BeNull();
    }

    /// <summary>
    /// A file holding something the schema cannot be built over — a view
    /// answering to a table's name, and no stamp — is emptied too, rather
    /// than refused: whatever it was, it is no index, and the index is a cache.
    /// </summary>
    [Fact]
    public void AFileHoldingSomethingElse_IsEmptiedAndBuiltAgain()
    {
        var path = File("shadowed.db");
        PlantRaw(path, "CREATE VIEW units AS SELECT 1 AS id");

        RebuiltBecause(path).Should().Be("it was built at schema version (none) and this doclens builds version 32");

        using var store = CorpusStore.Open(path, BuildIdentity.Current);
        store.Scalar<string>("SELECT type FROM sqlite_master WHERE name = 'units'").Should().Be("table");
    }

    /// <summary>The table list every opened index is checked against is read out of the schema text itself.</summary>
    [Fact]
    public void TheExpectedTables_AreDerivedFromTheSchemaText()
    {
        CorpusSchema.DeclaredTables().Should().Equal("meta", "sources", "units", "units_fts", "units_vocab");

        CorpusSchema.DeclaredTable("CREATE INDEX IF NOT EXISTS ix_units_state ON units(state)").Should().BeNull();
        CorpusSchema.DeclaredTable("CREATE VIRTUAL TABLE IF NOT EXISTS units_fts USING fts5(id)").Should().Be("units_fts");
        CorpusSchema.DeclaredTable("CREATE TABLE t(a TEXT)").Should().Be("t");
    }

    /// <summary>Runs raw statements on the file through a connection of its own, outside CorpusStore, and leaves nothing holding it.</summary>
    private static void PlantRaw(string path, params string[] statements)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var raw = new SqliteConnection(Raw(path)))
        {
            raw.Open();
            foreach (var statement in statements)
            {
                using var cmd = raw.CreateCommand();
                cmd.CommandText = statement;
                cmd.ExecuteNonQuery();
            }
        }
        SqliteConnection.ClearAllPools();
    }

    private static List<string> TableNames(CorpusStore store) =>
        store.Query("SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name", r => r.GetString(0));

    private static string Raw(string path) => new SqliteConnectionStringBuilder
    {
        DataSource = path,
        Mode = SqliteOpenMode.ReadWriteCreate,
        Pooling = false
    }.ConnectionString;
}
