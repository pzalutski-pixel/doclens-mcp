using Microsoft.Data.Sqlite;

namespace DocLensMcp.Storage;

/// <summary>
/// The write statements one connection keeps prepared, by text, because a sync of a large corpus runs the same few
/// statements once for every piece. Only writes: each runs to its end before the next, so none is in use twice at once.
/// </summary>
internal sealed class PreparedWrites : IDisposable
{
    /// <summary>How many statements are kept; a statement past them is prepared for its one use.</summary>
    private const int MaxPrepared = 256;

    private readonly Dictionary<string, SqliteCommand> _kept = new(StringComparer.Ordinal);

    /// <summary>The command kept for a statement, made the first time; null once as many are kept as may be.</summary>
    public SqliteCommand? For(SqliteConnection connection, string sql)
    {
        if (_kept.TryGetValue(sql, out var cmd))
            return cmd;
        if (_kept.Count >= MaxPrepared)
            return null;
        cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        _kept[sql] = cmd;
        return cmd;
    }

    public void Dispose()
    {
        foreach (var cmd in _kept.Values)
            cmd.Dispose();
        _kept.Clear();
    }
}
