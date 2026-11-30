using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;

namespace DocLensMcp.Storage;

/// <summary>
/// The vectors one model profile made for one corpus, kept apart from every index: one SQLite file beside the corpus's
/// indexes in its folder of the data directory, holding each vector as float32 bytes under the profile's identity and the hash of the text it was
/// made from. An index rebuilt for any reason reads its vectors here, and only a text no vector was kept for is embedded.
///
/// The file is opened on first use, and its name carries its table version and the profile, so a build never opens a cache
/// of another format and a profile never reads another's vectors. Only a damaged file (SQLite's corrupt or not-a-database
/// error, or another version's or profile's stamp) is reset: deleted, made again and reported to <c>report</c>, the read a
/// miss. Any other failure (busy, locked, I/O) is a reported miss for that use alone and the file is kept, since another
/// server may be writing it; a file that cannot be deleted turns the cache off until the corpus is loaded again. Every
/// vector records when it was last used, for <see cref="Prune"/>, and the file when it was last pruned. The worker and a
/// tool call can use it at once, so every use holds one lock, and a closed cache answers nothing.
/// </summary>
internal sealed class VectorCache : IDisposable
{
    /// <summary>The version of the tables below, which the file's name carries; a file under that name stamped otherwise is damaged.</summary>
    internal const string Version = "1";

    /// <summary>SQLite's result codes for a file whose content is damaged: corrupt, and not a database.</summary>
    private const int Corrupt = 11, NotADatabase = 26;

    private const string Schema = """
        CREATE TABLE IF NOT EXISTS vectors (profile TEXT NOT NULL, key TEXT NOT NULL, vector BLOB NOT NULL,
            used_at TEXT NOT NULL, PRIMARY KEY (profile, key)) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_vectors_used ON vectors(used_at);
        """;

    private readonly string _profile;
    private readonly Action<string> _report;
    private readonly object _gate = new();
    private SqliteConnection? _connection;
    private bool _off;

    /// <summary>The cache at <paramref name="filePath"/> of the profile whose identity is <paramref name="profile"/>.</summary>
    public VectorCache(string filePath, string profile, Action<string> report)
    {
        FilePath = filePath;
        _profile = profile;
        _report = report;
    }

    /// <summary>The cache file, whether or not anything has been kept in it yet.</summary>
    public string FilePath { get; }

    /// <summary>
    /// The vectors kept for these text keys, by key; each one found is marked used at <paramref name="now"/> by the
    /// statement that reads it.
    /// </summary>
    public Dictionary<string, float[]> Use(IReadOnlyCollection<string> keys, string now) =>
        Guarded("could not be read", new Dictionary<string, float[]>(StringComparer.Ordinal), connection =>
        {
            var found = new Dictionary<string, float[]>(StringComparer.Ordinal);
            using var tx = connection.BeginTransaction(deferred: false);
            using var touch = Command(connection, tx, "UPDATE vectors SET used_at = $now WHERE profile = $p AND key = $k RETURNING vector");
            foreach (var key in keys)
            {
                Bind(touch, ("$now", now), ("$p", _profile), ("$k", key));
                if (touch.ExecuteScalar() is byte[] { Length: > 0 } blob && blob.Length % sizeof(float) == 0)
                    found[key] = MemoryMarshal.Cast<byte, float>(blob).ToArray();
            }
            tx.Commit();
            return found;
        });

    /// <summary>Keeps each vector under its text's key, used at <paramref name="now"/>.</summary>
    public void Keep(IReadOnlyCollection<(string Key, float[] Vector)> vectors, string now) =>
        Guarded("could not keep these vectors; they are made again when the index is", 0, connection =>
        {
            using var tx = connection.BeginTransaction(deferred: false);
            using var write = Command(connection, tx,
                "INSERT OR REPLACE INTO vectors(profile, key, vector, used_at) VALUES ($p, $k, $v, $now)");
            foreach (var (key, vector) in vectors)
            {
                Bind(write, ("$p", _profile), ("$k", key), ("$v", MemoryMarshal.AsBytes(vector.AsSpan()).ToArray()), ("$now", now));
                write.ExecuteNonQuery();
            }
            tx.Commit();
            return 0;
        });

    /// <summary>
    /// Marks used at <paramref name="now"/> every vector an open index still holds (<paramref name="used"/>), deletes every
    /// vector no index has used since <paramref name="unusedSince"/>, and records when the file was pruned. Returns how many
    /// vectors were deleted.
    /// </summary>
    public int Prune(IReadOnlyCollection<string> used, string now, string unusedSince) =>
        Guarded("could not be pruned; it is kept as it is", 0, connection =>
        {
            using var tx = connection.BeginTransaction(deferred: false);
            using (var touch = Command(connection, tx, "UPDATE vectors SET used_at = $now WHERE profile = $p AND key = $k"))
            {
                foreach (var key in used)
                {
                    Bind(touch, ("$now", now), ("$p", _profile), ("$k", key));
                    touch.ExecuteNonQuery();
                }
            }
            using var delete = Command(connection, tx, "DELETE FROM vectors WHERE used_at < $since");
            Bind(delete, ("$since", unusedSince));
            var deleted = delete.ExecuteNonQuery();
            using var pruned = Command(connection, tx, "INSERT OR REPLACE INTO meta(key, value) VALUES ('pruned_at', $now)");
            Bind(pruned, ("$now", now));
            pruned.ExecuteNonQuery();
            tx.Commit();
            return deleted;
        });

    /// <summary>Closes the file; the cache answers nothing from here on.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _off = true;
            Close();
        }
    }

    /// <summary>
    /// One use of the cache, answering <paramref name="miss"/> when the cache cannot: an unreadable cache holds nothing,
    /// never failing the load or a call. A damaged file is reset; anything else is this use's miss, said in
    /// <paramref name="failed"/>, and the file stays for the next.
    /// </summary>
    private T Guarded<T>(string failed, T miss, Func<SqliteConnection, T> body)
    {
        lock (_gate)
        {
            if (_off)
                return miss;
            try
            {
                return body(Open());
            }
            catch (SqliteException ex) when ((ex.SqliteErrorCode & 0xFF) is Corrupt or NotADatabase)
            {
                Reset(ex.Message);
            }
            catch (NotThisCacheException ex)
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

    /// <summary>A file under this cache's name stamped with another version or profile: no cache this build can read, so a damaged one.</summary>
    private sealed class NotThisCacheException : Exception
    {
        public NotThisCacheException(string what, string held, string expected) : base($"it is stamped {what} {held}, not {expected}")
        {
        }
    }

    /// <summary>Closes the file and deletes it with its log, so the next use makes it again; one sentence says why.</summary>
    private void Reset(string why)
    {
        Close();
        try
        {
            foreach (var file in new[] { FilePath, FilePath + "-wal", FilePath + "-shm" })
                File.Delete(file);
            _report($"could not be used ({why}); it is made again, and its texts are embedded again");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _off = true;
            _report($"could not be used ({why}) and could not be deleted ({ex.GetType().Name}); texts are embedded without it "
                + "until the corpus is loaded again");
        }
    }

    private void Close()
    {
        _connection?.Dispose();
        _connection = null;
    }

    /// <summary>The connection, opened on first use with the tables this version keeps; a file stamped otherwise is refused as damaged.</summary>
    private SqliteConnection Open()
    {
        if (_connection != null)
            return _connection;
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = FilePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            DefaultTimeout = CorpusStore.BusyTimeoutSeconds,
            Pooling = false
        };
        var connection = new SqliteConnection(csb.ConnectionString);
        try
        {
            connection.Open();
            Run(connection, null, $"PRAGMA busy_timeout={CorpusStore.BusyTimeoutSeconds * 1000}");
            Run(connection, null, "PRAGMA journal_mode=WAL");
            Run(connection, null, "PRAGMA synchronous=NORMAL");
            using var tx = connection.BeginTransaction(deferred: false);
            Run(connection, tx, "CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT)");
            // The name says which version and profile this file holds; a file that says otherwise is no cache to read.
            if (Stamp(connection, tx, "version") is { } version && version != Version)
                throw new NotThisCacheException("version", version, Version);
            if (Stamp(connection, tx, "profile") is { } profile && profile != _profile)
                throw new NotThisCacheException("profile", profile, _profile);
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

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    /// <summary>Sets a command's parameters for one run, replacing those of the last.</summary>
    private static void Bind(SqliteCommand command, params (string Name, object Value)[] args)
    {
        command.Parameters.Clear();
        foreach (var (name, value) in args)
            command.Parameters.AddWithValue(name, value);
    }
}
