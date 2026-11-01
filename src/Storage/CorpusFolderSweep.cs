using System.Globalization;
using Microsoft.Data.Sqlite;

namespace DocLensMcp.Storage;

/// <summary>A file the sweep deleted, and what it was.</summary>
internal sealed record SweptFile(string Path, string What);

/// <summary>
/// What a server deletes from the folder of the corpus it opens, so indexes per build and cut and vector caches per profile
/// cannot pile up, and never a file it cannot prove is that corpus's and unused. No file outside the folder is listed, read
/// or deleted, so a server never touches another corpus's files. A name proves nothing: a file named as an index or a
/// vector cache is proved doclens's by reads that write nothing (its SQLite header, then a read-only immutable open finding its tables and
/// <c>meta</c> stamp) before its lock is taken.
///
/// An index of another build, or of this build with its pieces cut another way, goes, with its log, shared memory and lock,
/// once no write has touched it for <see cref="Unused"/> and the sweep can take its <see cref="IndexLock"/> alone; the index
/// of this build and cut always stays. A
/// vector cache of another format, or of a model profile other than the one configured, goes once unwritten for
/// <see cref="Unused"/>; the configured profile's cache always stays. The caller logs what was deleted.
/// </summary>
internal static class CorpusFolderSweep
{
    /// <summary>How long an index of another build or cut, or a cache of another format or profile, may sit unused before it goes.</summary>
    public static readonly TimeSpan Unused = TimeSpan.FromDays(14);

    /// <summary>The files SQLite keeps beside a database, which go with it.</summary>
    private static readonly string[] _companions = { "-wal", "-shm", "-journal" };

    /// <summary>The first sixteen bytes of every SQLite database.</summary>
    private static readonly byte[] _header = "SQLite format 3\0"u8.ToArray();

    /// <summary>
    /// Sweeps <paramref name="folder"/>, one corpus's folder, as opened by <paramref name="build"/> cutting pieces as
    /// <paramref name="cut"/> says, with the model profile whose identity is <paramref name="profile"/>, or none.
    /// </summary>
    public static IReadOnlyList<SweptFile> Sweep(string folder, string build, string cut, string? profile, DateTimeOffset now)
    {
        if (!Directory.Exists(folder))
            return Array.Empty<SweptFile>();
        var before = (now - Unused).UtcDateTime;
        var mine = DataDirectory.IndexFileName(build, cut);
        var thisBuild = DataDirectory.BuildIndexPrefix(build) + DataDirectory.CutSegment;
        var inUse = profile == null ? null : DataDirectory.VectorCacheFileName(profile);
        var files = new DirectoryInfo(folder).EnumerateFiles("*.db").Where(f => f.Extension == ".db" && LastWritten(f) < before).ToList();
        var swept = new List<SweptFile>();
        foreach (var file in files.Where(f => f.Name != inUse))
        {
            if (DataDirectory.VectorCacheFormat(file.Name) is not { } thisFormat || !HoldsAVectorCache(file.FullName) || !TryDelete(file.FullName))
                continue;
            swept.Add(new SweptFile(file.FullName, thisFormat
                ? "a vector cache of a model profile this corpus is not opened with"
                : "a vector cache of another format, which no build of this format reads"));
        }
        var indexes = files.Where(f => f.Name != mine
                                       && f.Name.StartsWith(DataDirectory.IndexStem + DataDirectory.BuildSegment, StringComparison.Ordinal));
        foreach (var file in indexes.Where(f => HoldsADocLensIndex(f.FullName)))
        {
            using var alone = IndexLock.TakeAlone(file.FullName);
            if (alone == null)
                continue;
            file.Refresh();
            if (LastWritten(file) < before && TryDelete(file.FullName))
            {
                swept.Add(new SweptFile(file.FullName, file.Name.StartsWith(thisBuild, StringComparison.Ordinal)
                    ? "an index of this build of doclens whose pieces are cut another way"
                    : "an index of another build of doclens"));
                alone.ReleaseAndDelete();
            }
        }
        return swept;
    }

    /// <summary>When the file or a companion of it was last written: a database in WAL mode is written through its log.</summary>
    private static DateTime LastWritten(FileInfo file) =>
        _companions.Select(c => new FileInfo(file.FullName + c)).Where(c => c.Exists).Select(c => c.LastWriteTimeUtc)
            .Append(file.LastWriteTimeUtc).Max();

    /// <summary>A SQLite file holding a doclens index: its tables and the schema version its <c>meta</c> table is stamped with.</summary>
    private static bool HoldsADocLensIndex(string path) => Read(path, (tables, meta) =>
        new[] { "meta", "sources", "units" }.All(tables.Contains) && meta.Contains("schema_version"));

    /// <summary>A SQLite file holding a vector cache: its vectors, and the version and profile its <c>meta</c> table is stamped with.</summary>
    private static bool HoldsAVectorCache(string path) => Read(path, (tables, meta) =>
        tables.Contains("meta") && tables.Contains("vectors") && meta.Contains("version") && meta.Contains("profile"));

    /// <summary>
    /// What a file holds, read without writing it: its SQLite header first, then its tables and <c>meta</c> keys through
    /// a read-only immutable open, which takes no lock and creates no log or shared-memory file. A file that is no
    /// database, or cannot be read so, holds nothing.
    /// </summary>
    private static bool Read(string path, Func<HashSet<string>, HashSet<string>, bool> holds)
    {
        if (!HasTheHeader(path))
            return false;
        try
        {
            var csb = new SqliteConnectionStringBuilder { DataSource = Immutable(path), Mode = SqliteOpenMode.ReadOnly, Pooling = false };
            using var connection = new SqliteConnection(csb.ConnectionString);
            connection.Open();
            var tables = Strings(connection, "SELECT name FROM sqlite_master WHERE type = 'table'");
            var meta = tables.Contains("meta") ? Strings(connection, "SELECT CAST(key AS TEXT) FROM meta") : new HashSet<string>();
            return holds(tables, meta);
        }
        catch (SqliteException)
        {
            return false;
        }
    }

    /// <summary>Whether the file begins as every SQLite database does, read through a handle that shares everything and writes nothing.</summary>
    private static bool HasTheHeader(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var first = new byte[_header.Length];
            return stream.ReadAtLeast(first, first.Length, throwOnEndOfStream: false) == first.Length && first.AsSpan().SequenceEqual(_header);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// The file as a SQLite URI opened immutable: its full path with forward
    /// slashes, the three characters a URI path cannot hold as they are
    /// escaped, after the empty authority, and <c>immutable=1</c>.
    /// </summary>
    private static string Immutable(string path)
    {
        var full = Path.GetFullPath(path);
        if (Path.DirectorySeparatorChar != '/')
            full = full.Replace(Path.DirectorySeparatorChar, '/');
        full = full.Replace("%", "%25", StringComparison.Ordinal).Replace("?", "%3F", StringComparison.Ordinal)
            .Replace("#", "%23", StringComparison.Ordinal);
        return "file:" + (full.StartsWith('/') ? "//" : "///") + full + "?immutable=1";
    }

    private static HashSet<string> Strings(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var found = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            if (!reader.IsDBNull(0))
                found.Add(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!);
        }
        return found;
    }

    /// <summary>Deletes the file and its companions; one another process holds open stays until the next start.</summary>
    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            foreach (var companion in _companions)
                File.Delete(path + companion);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
