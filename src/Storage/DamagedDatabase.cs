using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace DocLensMcp.Storage;

/// <summary>
/// A SQLite file doclens cannot use as it is, an index or a vector cache: its content is damaged, or it is stamped as
/// another's. Both are caches, so such a file is emptied where it lies and made again.
/// </summary>
internal static class DamagedDatabase
{
    /// <summary>
    /// SQLite's result codes for a file whose content is damaged: corrupt, not a database, and, as an extended code, a read
    /// that found the file or its log cut short.
    /// </summary>
    private const int Corrupt = 11, NotADatabase = 26, ShortRead = 522;

    /// <summary>SQLITE_DBCONFIG_RESET_DATABASE: while it is on, a VACUUM leaves the file an empty database, however damaged.</summary>
    private const int ResetDatabase = 1009;

    /// <summary>How long emptying a file waits for another connection: a write ends in moments, and a server that keeps the file does not.</summary>
    private const int PatienceSeconds = 5;

    /// <summary>Whether <paramref name="ex"/> says the file's content is damaged, rather than busy, full or not readable.</summary>
    public static bool Is(SqliteException ex) => ex.SqliteErrorCode is Corrupt or NotADatabase || ex.SqliteExtendedErrorCode == ShortRead;

    /// <summary>
    /// Empties the file <paramref name="connection"/> has open, as SQLite documents for a damaged one. It goes through SQLite's
    /// own locks and log, so another server with the file open finds an empty database rather than a file changed under it;
    /// where that server's reading cannot be told apart from the damage, this one waits, then fails as busy.
    /// </summary>
    public static void Empty(SqliteConnection connection)
    {
        var file = connection.Handle;
        // Reading the schema first, whatever comes of it, tells SQLite that the file is written through a log.
        raw.sqlite3_exec(file, "SELECT count(*) FROM sqlite_master");
        raw.sqlite3_db_config(file, ResetDatabase, 1, out _);
        raw.sqlite3_busy_timeout(file, PatienceSeconds * 1000);
        try
        {
            SqliteException.ThrowExceptionForRC(raw.sqlite3_exec(file, "VACUUM"), file);
        }
        finally
        {
            raw.sqlite3_busy_timeout(file, CorpusStore.BusyTimeoutSeconds * 1000);
            raw.sqlite3_db_config(file, ResetDatabase, 0, out _);
        }
    }
}

/// <summary>A file that is damaged or stamped as another's, and why it cannot be used.</summary>
internal sealed class UnusableFileException : Exception
{
    public UnusableFileException(string why, Exception? inner = null) : base(why, inner)
    {
    }
}

/// <summary>Damage found in an open index: which build of its file it was found in, and what SQLite said.</summary>
internal sealed record IndexDamage(string Generation, string Why);
