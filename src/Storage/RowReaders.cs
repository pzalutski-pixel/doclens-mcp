using Microsoft.Data.Sqlite;

namespace DocLensMcp.Storage;

/// <summary>
/// The column list and reader for each row record, side by side because the reader's indexes mean something only
/// against that list. They live here, not on the records, because Microsoft.Data.Sqlite is a storage concern and
/// Domain depends on nothing.
/// </summary>
internal static class RowReaders
{
    public const string SourceColumns =
        "id, connector, uri, title, version, content_hash, status, warnings, last_verified_at, removed, content_type, metadata, failure, signal_time";

    public static SourceRow Source(SqliteDataReader r) => new(
        r.GetString(0), r.GetString(1), Text(r, 2), r.GetString(3), r.GetString(4),
        r.GetString(5), Text(r, 6), Text(r, 7), r.GetString(8), r.GetInt64(9) != 0,
        r.GetString(10), r.GetString(11), Text(r, 12), r.GetString(13));

    public const string UnitColumns =
        "id, source_id, heading_path, ordinal, body_hash, path_hash, text, state, char_start, char_end, section, position, joint, "
        + "first_line, last_line, section_first, section_last, embed_key, label, table_header";

    public static UnitRow Unit(SqliteDataReader r) => new(
        r.GetString(0), r.GetString(1), r.GetString(2), (int)r.GetInt64(3), r.GetString(4), r.GetString(5),
        r.GetString(6), Enums.ParseUnitState(r.GetString(7)), (int)r.GetInt64(8), (int)r.GetInt64(9),
        (int)r.GetInt64(10), (int)r.GetInt64(11), r.GetString(12), Lines(r, 13), Lines(r, 15), r.GetString(17), Text(r, 18), Text(r, 19));

    /// <summary>The line range two nullable columns from <paramref name="first"/> on hold, or null when they hold none.</summary>
    public static LineRange? Lines(SqliteDataReader r, int first) =>
        r.IsDBNull(first) || r.IsDBNull(first + 1) ? null : new LineRange((int)r.GetInt64(first), (int)r.GetInt64(first + 1));

    /// <summary>Reads a nullable text column.</summary>
    public static string? Text(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
}
