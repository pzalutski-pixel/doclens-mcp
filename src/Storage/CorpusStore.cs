using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DocLensMcp.Storage;

/// <summary>
/// The corpus index: one SQLite file in WAL mode, opened once per session, with thin helpers over Microsoft.Data.Sqlite.
/// It is a cache of the sources, so a file that is damaged or is no index of this identity is refused, for
/// <see cref="CorpusIndex"/> to have it built again, never repaired or migrated. Every write path runs in an immediate
/// transaction, so concurrent sessions serialize on SQLite's own lock and the busy timeout.
/// </summary>
internal sealed class CorpusStore : IDisposable
{
    public const int BusyTimeoutSeconds = 30;

    public string FilePath { get; }

    // The driver handle never leaves this class: every caller goes through
    // Execute/Query/Scalar or an immediate transaction.
    private SqliteConnection Connection { get; }

    private CorpusStore(string filePath, SqliteConnection connection)
    {
        FilePath = filePath;
        Connection = connection;
    }

    /// <summary>
    /// Opens the index at <paramref name="filePath"/>, which holds what <paramref name="identity"/> says, building one in an
    /// empty file. A file that is damaged, now or as <paramref name="known"/> says it was found to be, or that is no such
    /// index, is refused with <see cref="UnusableFileException"/>; with <paramref name="anew"/> it is emptied and built again.
    /// </summary>
    public static CorpusStore Open(string filePath, string identity, IndexDamage? known = null, bool anew = false)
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
        var store = new CorpusStore(filePath, new SqliteConnection(csb.ConnectionString));
        try
        {
            // Opened inside the try, so a connection that fails to open, or meets a file SQLite cannot use, is released.
            store.Connection.Open();
            // SQLite's own busy handler. The connection string's DefaultTimeout is only Microsoft.Data.Sqlite's managed
            // retry around commands; what SQLite decides itself (a commit waiting on a reader, the last connection's
            // checkpoint) consults the busy handler.
            store.Execute($"PRAGMA busy_timeout={BusyTimeoutSeconds * 1000}");
            if (anew)
                DamagedDatabase.Empty(store.Connection);
            store.Execute("PRAGMA journal_mode=WAL");
            store.Execute("PRAGMA synchronous=NORMAL");
            // A deleted row is overwritten where it lay, and SQLite's working copies of rows stay in memory, so no text is
            // left behind in the file or in a temporary file outside the corpus's folder.
            store.Execute("PRAGMA secure_delete=ON");
            store.Execute("PRAGMA temp_store=MEMORY");
            store.Execute("PRAGMA foreign_keys=ON");
            store.EnsureSchema(identity, known, anew);
        }
        catch (Exception ex)
        {
            // The caller never receives the store, so nothing else can close the connection it opened.
            store.Dispose();
            if (ex is SqliteException damaged && DamagedDatabase.Is(damaged))
                throw new UnusableFileException(ex.Message, ex);
            throw;
        }
        return store;
    }

    /// <summary>
    /// The damage a statement of this connection met, or null. A file is damaged for good, so once one is noted the index is
    /// opened again, and built again, before it answers anything else.
    /// </summary>
    public IndexDamage? Damage { get; private set; }

    /// <summary>Which build of its file this connection opened.</summary>
    private string _generation = "";

    /// <summary>
    /// Builds an empty file, and refuses one that is no index of <paramref name="identity"/> at the current schema, or is
    /// still the one <paramref name="known"/> was found in. The check and the build share one immediate transaction, so two
    /// processes opening one fresh file build it once. What a file emptied for this (<paramref name="anew"/>) held counts as
    /// deleted text, for the load to erase.
    /// </summary>
    private void EnsureSchema(string identity, IndexDamage? known, bool anew)
    {
        using var tx = BeginImmediate();
        var held = Query("SELECT type, name FROM sqlite_master WHERE name NOT LIKE 'sqlite_%'", r => (Type: r.GetString(0), Name: r.GetString(1)));
        if (held.Count == 0)
        {
            BuildSchema(identity);
            if (anew)
                TextErasure.MarkDue(this);
        }
        else if (WhyNot(held.Where(h => h.Type == "table").Select(h => h.Name).ToHashSet(StringComparer.OrdinalIgnoreCase), identity) is { } why)
        {
            throw new UnusableFileException(why);
        }
        _generation = GetMeta(GenerationKey) ?? "";
        if (_generation == known?.Generation)
            throw new UnusableFileException(known.Why);
        tx.Commit();
    }

    /// <summary>Why a file holding <paramref name="tables"/> is no index of <paramref name="identity"/> at the current schema, or null.</summary>
    private string? WhyNot(HashSet<string> tables, string identity)
    {
        var current = CorpusSchema.Version.ToString(CultureInfo.InvariantCulture);
        var (version, stamp) = tables.Contains("meta") ? GetMeta(SchemaVersionKey, IdentityKey) : (null, null);
        if (version != current)
            return $"it was built at schema version {version ?? "(none)"} and this doclens builds version {current}";
        var missing = CorpusSchema.DeclaredTables().Where(t => !tables.Contains(t)).ToList();
        if (missing.Count > 0)
            return $"it is missing table(s) {string.Join(", ", missing)}";
        return stamp == identity ? null : "it is stamped as another index than its name says";
    }

    /// <summary>
    /// Builds the schema into an empty file and stamps it with the schema version, what it is an index of and a new
    /// generation. A connection that read the file before it was emptied sees the generation change, so a count of writes it
    /// kept, which starts again from nothing, is never taken for the same index (<see cref="MetaRepository.TextVersion"/>).
    /// </summary>
    private void BuildSchema(string identity)
    {
        foreach (var statement in CorpusSchema.SplitStatements(CorpusSchema.Statements))
            Execute(statement);
        SetMeta(SchemaVersionKey, CorpusSchema.Version.ToString(CultureInfo.InvariantCulture));
        SetMeta(IdentityKey, identity);
        SetMeta(GenerationKey, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)));
    }

    /// <summary>The schema version an index is built at; the store's own meta key, as its identity is.</summary>
    private const string SchemaVersionKey = "schema_version";

    /// <summary>Everything that decides what the index holds (<see cref="IndexIdentity.Stamp"/>), of which its file's name is a tag.</summary>
    private const string IdentityKey = "identity";

    /// <summary>Which build of its schema the file holds: new each time the file is built or emptied and built again.</summary>
    public const string GenerationKey = "generation";

    /// <summary>The write statements this connection keeps prepared.</summary>
    private readonly PreparedWrites _prepared = new();

    /// <summary>The transaction this connection last began; a prepared statement runs in it while it is open.</summary>
    private SqliteTransaction? _transaction;

    public SqliteTransaction BeginImmediate() => Noting(() => _transaction = Connection.BeginTransaction(deferred: false));

    public int Execute(string sql, params (string Name, object? Value)[] args) => Noting(() =>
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
    });

    /// <summary>Runs one use of the connection, noting the damage SQLite says it met before the exception goes on.</summary>
    private T Noting<T>(Func<T> use)
    {
        try
        {
            return use();
        }
        catch (SqliteException ex) when (DamagedDatabase.Is(ex))
        {
            Damage ??= new IndexDamage(_generation, ex.Message);
            throw;
        }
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

    public T? Scalar<T>(string sql, params (string Name, object? Value)[] args) => Read(sql, args, reader =>
    {
        var value = reader.Read() ? reader.GetValue(0) : null;
        return value == null || value is DBNull ? default : (T)Convert.ChangeType(value, typeof(T), CultureInfo.InvariantCulture);
    });

    public List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] args) => Read(sql, args, reader =>
    {
        var list = new List<T>();
        while (reader.Read())
            list.Add(map(reader));
        return list;
    });

    public T? QueryOne<T>(string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] args) where T : class =>
        Read(sql, args, reader => reader.Read() ? map(reader) : null);

    private T Read<T>(string sql, (string Name, object? Value)[] args, Func<SqliteDataReader, T> read) => Noting(() =>
    {
        using var cmd = Command(sql, args);
        using var reader = cmd.ExecuteReader();
        return read(reader);
    });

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
