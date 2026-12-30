using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DocLensMcp.Storage;

/// <summary>
/// The corpus index: one SQLite file in WAL mode, opened once per session, with thin helpers over Microsoft.Data.Sqlite.
/// It is a cache of the sources, so a file of another schema or another doclens build is rebuilt rather than
/// migrated. Every write path runs in an immediate transaction, so concurrent sessions serialize on SQLite's
/// own lock and the busy timeout.
/// </summary>
internal sealed class CorpusStore : IDisposable
{
    public const int BusyTimeoutSeconds = 30;

    public string FilePath { get; }

    /// <summary>The build of doclens this store is opened by, which is the build every index it keeps is stamped with.</summary>
    private readonly string _build;

    // The driver handle never leaves this class: every caller goes through
    // Execute/Query/Scalar or an immediate transaction.
    private SqliteConnection Connection { get; }

    private CorpusStore(string filePath, SqliteConnection connection, string build)
    {
        FilePath = filePath;
        Connection = connection;
        _build = build;
    }

    /// <summary>
    /// Opens the index at <paramref name="filePath"/> for <paramref name="build"/> of doclens. An index another build made
    /// is discarded and built again, because how a document reads depends on the parsers, and a build can vouch only for its own.
    /// </summary>
    public static CorpusStore Open(string filePath, string build)
    {
        // The index file always lives inside the data directory, so it has a parent.
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = filePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            DefaultTimeout = BusyTimeoutSeconds,
            Pooling = false
        };
        var store = new CorpusStore(filePath, new SqliteConnection(csb.ConnectionString), build);
        try
        {
            // Opened inside the try, so a connection that fails to open, or meets a file SQLite cannot use, is released.
            store.Connection.Open();
            // SQLite's own busy handler. The connection string's DefaultTimeout is only Microsoft.Data.Sqlite's managed
            // retry around commands; what SQLite decides itself (a commit waiting on a reader, the last connection's
            // checkpoint) consults the busy handler.
            store.Execute($"PRAGMA busy_timeout={BusyTimeoutSeconds * 1000}");
            store.Execute("PRAGMA journal_mode=WAL");
            store.Execute("PRAGMA synchronous=NORMAL");
            // A deleted row is overwritten where it lay, and SQLite's working copies of rows stay in memory, so no text is
            // left behind in the file or in a temporary file outside the corpus's folder.
            store.Execute("PRAGMA secure_delete=ON");
            store.Execute("PRAGMA temp_store=MEMORY");
            // Off while the schema is decided: a discarded index drops parent tables before their children.
            store.Execute("PRAGMA foreign_keys=OFF");
            store.RebuiltBecause = store.EnsureSchema();
            store.Execute("PRAGMA foreign_keys=ON");
        }
        catch
        {
            // The caller never receives the store, so nothing else can close the connection it opened.
            store.Dispose();
            throw;
        }
        return store;
    }

    /// <summary>
    /// Why the file this store opened was discarded and built again, or null when it was already a current index of this
    /// build or had never been one. Storage may depend only on Domain, so it states the reason and the catalog logs it.
    /// </summary>
    public string? RebuiltBecause { get; private set; }

    /// <summary>
    /// The rebuild rule: an index is the current schema made by this build, or it is emptied and built again from
    /// <see cref="CorpusSchema.Statements"/>. An empty file is simply built; one stamped with any other schema version or
    /// build, or with none, or missing a declared table, is emptied first. Returns why the file was discarded, or null.
    ///
    /// The check and the build share one immediate transaction, so two processes opening one fresh file build it once.
    /// Foreign keys must be off, since parent tables are dropped before their children.
    /// </summary>
    private string? EnsureSchema()
    {
        using var tx = BeginImmediate();
        var held = Query("SELECT type, name FROM sqlite_master WHERE name NOT LIKE 'sqlite_%'", r => (Type: r.GetString(0), Name: r.GetString(1)));
        var tables = held.Where(h => h.Type == "table").Select(h => h.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stamp = tables.Contains("meta") ? GetMeta(SchemaVersionKey) : null;
        var builtBy = tables.Contains("meta") ? GetMeta(BuildKey) : null;
        var missing = CorpusSchema.DeclaredTables().Where(t => !tables.Contains(t)).ToList();
        var current = CorpusSchema.Version.ToString(CultureInfo.InvariantCulture);
        string? why = null;
        if (held.Count > 0)
        {
            if (stamp != current)
                why = $"it was built at schema version {stamp ?? "(none)"} and this doclens builds version {current}";
            else if (missing.Count > 0)
                why = $"it is missing table(s) {string.Join(", ", missing)}";
            else if (builtBy != _build)
                why = $"it was built by doclens {builtBy ?? "(an unstamped build)"} and this is doclens {_build}";
        }
        if (why == null && held.Count > 0)
            return null;
        if (why != null)
            Rebuild();
        else
            BuildSchema();
        tx.Commit();
        return why;
    }

    /// <summary>
    /// Builds the schema into an empty file and stamps it with the schema version, this build and a new generation. A
    /// connection that read the file before it was emptied sees the generation change, so a count of writes it kept, which
    /// starts again from nothing, is never taken for the same index (<see cref="MetaRepository.TextVersion"/>).
    /// </summary>
    private void BuildSchema()
    {
        foreach (var statement in CorpusSchema.SplitStatements(CorpusSchema.Statements))
            Execute(statement);
        SetMeta(SchemaVersionKey, CorpusSchema.Version.ToString(CultureInfo.InvariantCulture));
        SetMeta(BuildKey, _build);
        SetMeta(GenerationKey, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)));
    }

    /// <summary>Empties the file and builds the schema again, the text it held counted as deleted, for the load to erase.</summary>
    private void Rebuild()
    {
        DropEverything();
        BuildSchema();
        TextErasure.MarkDue(this);
    }

    /// <summary>
    /// The cut rule: an index holds pieces cut one way, which <paramref name="cut"/> names, so an index whose pieces were cut
    /// another way (by another model's tokens, or by none) is emptied and built again, and an index with no cut recorded
    /// records this one. <see cref="RebuiltBecause"/> then says why, unless the schema rule had already rebuilt it.
    /// </summary>
    public void EnsureCut(string cut)
    {
        var held = GetMeta(CutKey);
        if (held == cut)
            return;
        if (held != null)
        {
            // Off outside the transaction, where SQLite reads the pragma: parent tables are dropped before their children.
            Execute("PRAGMA foreign_keys=OFF");
            using (var tx = BeginImmediate())
            {
                Rebuild();
                SetMeta(CutKey, cut);
                tx.Commit();
            }
            Execute("PRAGMA foreign_keys=ON");
            RebuiltBecause ??= $"its pieces were cut by {held}, and this load cuts them by {cut}";
            return;
        }
        SetMeta(CutKey, cut);
    }

    /// <summary>The schema version an index is built at; the store's own meta key, as the build is.</summary>
    private const string SchemaVersionKey = "schema_version";

    /// <summary>The build of doclens that built an index.</summary>
    private const string BuildKey = "build";

    /// <summary>How the pieces of an index were cut: the token counter and the sizes it cut them to.</summary>
    private const string CutKey = "cut";

    /// <summary>Which build of its schema the file holds: new each time the file is built or emptied and built again.</summary>
    public const string GenerationKey = "generation";

    /// <summary>Every view, trigger and table the file holds, virtual tables first so their own shadow tables go with them.</summary>
    private void DropEverything()
    {
        static string Quoted(string name) => "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        foreach (var (type, name) in Query("SELECT type, name FROM sqlite_master WHERE type IN ('view', 'trigger') AND name NOT LIKE 'sqlite_%'",
                     r => (r.GetString(0), r.GetString(1))))
            Execute($"DROP {type.ToUpperInvariant()} IF EXISTS {Quoted(name)}");
        foreach (var name in Query("SELECT name FROM sqlite_master WHERE type = 'table' AND sql LIKE '%VIRTUAL TABLE%'", r => r.GetString(0)))
            Execute($"DROP TABLE IF EXISTS {Quoted(name)}");
        foreach (var name in Query("SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'", r => r.GetString(0)))
            Execute($"DROP TABLE IF EXISTS {Quoted(name)}");
    }

    /// <summary>The write statements this connection keeps prepared.</summary>
    private readonly PreparedWrites _prepared = new();

    /// <summary>The transaction this connection last began; a prepared statement runs in it while it is open.</summary>
    private SqliteTransaction? _transaction;

    public SqliteTransaction BeginImmediate() => _transaction = Connection.BeginTransaction(deferred: false);

    public int Execute(string sql, params (string Name, object? Value)[] args)
    {
        if (_prepared.For(Connection, sql) is not { } cmd)
        {
            using var once = Command(sql, args);
            return once.ExecuteNonQuery();
        }
        cmd.Transaction = _transaction?.Connection != null ? _transaction : null;
        cmd.Parameters.Clear();
        foreach (var (name, value) in args)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd.ExecuteNonQuery();
    }

    /// <summary>The id of the row this connection last inserted.</summary>
    public long LastInsertId => Scalar<long>("SELECT last_insert_rowid()");

    /// <summary>The size of the index: all its pages, those still in the log among them.</summary>
    public long Bytes => Scalar<long>("PRAGMA page_count") * Scalar<long>("PRAGMA page_size");

    /// <summary>
    /// Moves the log into the file and empties it. False when another connection kept the log in use for a second: no
    /// answer depends on the log being empty, so it waits no longer.
    /// </summary>
    public bool EmptyLog()
    {
        Execute("PRAGMA busy_timeout=1000");
        try
        {
            return Scalar<long>("PRAGMA wal_checkpoint(TRUNCATE)") == 0;
        }
        finally
        {
            Execute($"PRAGMA busy_timeout={BusyTimeoutSeconds * 1000}");
        }
    }

    public T? Scalar<T>(string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = Command(sql, args);
        using var reader = cmd.ExecuteReader();
        var value = reader.Read() ? reader.GetValue(0) : null;
        if (value == null || value is DBNull)
            return default;
        return (T)Convert.ChangeType(value, typeof(T), CultureInfo.InvariantCulture);
    }

    public List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] args)
    {
        using var cmd = Command(sql, args);
        using var reader = cmd.ExecuteReader();
        var list = new List<T>();
        while (reader.Read())
            list.Add(map(reader));
        return list;
    }

    public T? QueryOne<T>(string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] args) where T : class
    {
        using var cmd = Command(sql, args);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? map(reader) : null;
    }

    public string? GetMeta(string key) =>
        Scalar<string>("SELECT value FROM meta WHERE key = $k", ("$k", key));

    /// <summary>The values of two meta keys, read in one statement, so both come from one snapshot of the file.</summary>
    public (string? First, string? Second) GetMeta(string first, string second) =>
        Query("SELECT (SELECT value FROM meta WHERE key = $a), (SELECT value FROM meta WHERE key = $b)",
            r => (r.IsDBNull(0) ? null : r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1)), ("$a", first), ("$b", second)).Single();

    public void SetMeta(string key, string? value) =>
        Execute("INSERT INTO meta(key, value) VALUES ($k, $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
            ("$k", key), ("$v", value));

    private SqliteCommand Command(string sql, (string Name, object? Value)[] args)
    {
        var cmd = Connection.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args)
        {
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }
        return cmd;
    }

    public void Dispose()
    {
        _prepared.Dispose();
        Connection.Dispose();
    }
}
