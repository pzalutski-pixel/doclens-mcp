using Microsoft.Data.Sqlite;

namespace DocLensMcp.Storage;

/// <summary>
/// The SQLite file of a <see cref="VectorCache"/>, opened on first use. Its name carries its table version and the profile, so
/// a build never opens a cache of another format and a profile never reads another's vectors. Only a file that cannot be used
/// (<see cref="DamagedDatabase"/>), damaged or stamped with another version or profile, is emptied and made again, which is
/// reported, the use a miss. Any other failure (busy, locked, I/O) is a reported miss for that use alone and the file is kept,
/// since another server may be writing it; a file that cannot be made again turns the cache off until the corpus is loaded
/// again. The worker and a tool call can use it at once, so every use holds one lock, and a closed cache answers nothing.
/// </summary>
internal sealed class VectorCacheStore : IDisposable
{
    /// <summary>The version of the tables below, which the file's name carries; a file under that name stamped otherwise is not used.</summary>
    internal const string Version = "2";

    private const string Schema = """
        CREATE TABLE IF NOT EXISTS vectors (profile TEXT NOT NULL, key TEXT NOT NULL, vector BLOB NOT NULL,
            used_at TEXT NOT NULL, PRIMARY KEY (profile, key)) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_vectors_used ON vectors(used_at);
        CREATE TABLE IF NOT EXISTS leases (key TEXT PRIMARY KEY, holder TEXT NOT NULL, expires_at TEXT NOT NULL) WITHOUT ROWID;
        """;

    private readonly string _path;
    private readonly string _profile;
    private readonly Action<string> _report;
    private readonly object _gate = new();
    private SqliteConnection? _connection;
    private bool _off;

    public VectorCacheStore(string path, string profile, Action<string> report)
    {
        _path = path;
        _profile = profile;
        _report = report;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _off = true;
            Close();
        }
    }

    /// <summary>
    /// One use of the file, answering <paramref name="miss"/> when it cannot be had. A file that is damaged or another's is
    /// made again; anything else is this use's miss, said in <paramref name="failed"/>, and the file stays for the next.
    /// </summary>
    public T Use<T>(string failed, T miss, Func<SqliteConnection, T> body)
    {
        lock (_gate)
        {
            if (_off)
                return miss;
            try
            {
                return body(Open());
            }
            catch (Exception ex) when (ex is UnusableFileException || (ex is SqliteException damaged && DamagedDatabase.Is(damaged)))
            {
                Reset(ex.Message);
            }
            catch (SqliteException ex)
            {
                _report($"{failed} ({ex.Message})");
            }
            return miss;
        }
    }

    /// <summary>Closes the file, empties it and makes it again; one sentence says why.</summary>
    private void Reset(string why)
    {
        Close();
        try
        {
            Open(anew: true);
            _report($"could not be used ({why}); it is made again, and its texts are embedded again");
        }
        catch (Exception ex) when (ex is SqliteException or UnusableFileException)
        {
            _off = true;
            _report($"could not be used ({why}) and could not be made again ({ex.Message}); texts are embedded without it "
                + "until the corpus is loaded again");
        }
    }

    private void Close()
    {
        _connection?.Dispose();
        _connection = null;
    }

    /// <summary>
    /// The connection, opened on first use with the tables this version keeps, in a file emptied first with
    /// <paramref name="anew"/>; a file stamped as another version's or profile's is refused.
    /// </summary>
    private SqliteConnection Open(bool anew = false)
    {
        if (_connection != null)
            return _connection;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = _path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            DefaultTimeout = CorpusStore.BusyTimeoutSeconds,
            Pooling = false
        };
        var connection = new SqliteConnection(csb.ConnectionString);
        try
        {
            connection.Open();
            Run(connection, null, $"PRAGMA busy_timeout={CorpusStore.BusyTimeoutSeconds * 1000}");
            if (anew)
                DamagedDatabase.Empty(connection);
            Run(connection, null, "PRAGMA journal_mode=WAL");
            Run(connection, null, "PRAGMA synchronous=NORMAL");
            using var tx = connection.BeginTransaction(deferred: false);
            Run(connection, tx, "CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT)");
            // The name says which version and profile this file holds; a file that says otherwise is no cache to read.
            if (Stamp(connection, tx, "version") is { } version && version != Version)
                throw new UnusableFileException($"it is stamped version {version}, not {Version}");
            if (Stamp(connection, tx, "profile") is { } profile && profile != _profile)
                throw new UnusableFileException($"it is stamped profile {profile}, not {_profile}");
            foreach (var statement in CorpusSchema.SplitStatements(Schema))
                Run(connection, tx, statement);
            using var stamp = Command(connection, tx, "INSERT OR REPLACE INTO meta(key, value) VALUES ('version', $v), ('profile', $p)");
            Bind(stamp, ("$v", Version), ("$p", _profile));
            stamp.ExecuteNonQuery();
            tx.Commit();
        }
        catch
        {
            connection.Dispose();
            throw;
        }
        _connection = connection;
        return connection;
    }

    private static string? Stamp(SqliteConnection connection, SqliteTransaction tx, string key)
    {
        using var read = Command(connection, tx, "SELECT value FROM meta WHERE key = $k");
        Bind(read, ("$k", key));
        return read.ExecuteScalar() as string;
    }

    private static void Run(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        using var command = Command(connection, transaction, sql);
        command.ExecuteNonQuery();
    }

    public static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    /// <summary>Sets a command's parameters for one run, replacing those of the last.</summary>
    public static void Bind(SqliteCommand command, params (string Name, object Value)[] args)
    {
        command.Parameters.Clear();
        foreach (var (name, value) in args)
            command.Parameters.AddWithValue(name, value);
    }
}
