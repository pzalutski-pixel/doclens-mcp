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
        "id, connector, uri, title, version, content_hash, status, warnings, last_verified_at, content_type, metadata, failure, "
        + "signal_time, date, lines";

    public static SourceRow Source(SqliteDataReader r) => new(
        r.GetString(0), r.GetString(1), Text(r, 2), r.GetString(3), r.GetString(4),
        r.GetString(5), Text(r, 6), Text(r, 7), r.GetString(8),
        r.GetString(9), r.GetString(10), Text(r, 11), r.GetString(12), Text(r, 13),
        r.IsDBNull(14) ? null : r.GetInt32(14));

    public const string UnitColumns =
        "id, source_id, heading_path, ordinal, body_hash, text, char_start, char_end, section, position, joint, "
        + "first_line, last_line, line_map, heading, section_first, section_last, embed_key, label, table_header, searched";

    public static UnitRow Unit(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetString(1), r.GetString(2), (int)r.GetInt64(3), r.GetString(4), r.GetString(5),
        (int)r.GetInt64(6), (int)r.GetInt64(7), (int)r.GetInt64(8), (int)r.GetInt64(9), r.GetString(10), Lines(r, 11), Text(r, 13),
        r.GetString(14), Lines(r, 15), r.GetString(17), Text(r, 18), Text(r, 19), Text(r, 20));

    public const string HitColumns = "u.id, u.source_id, u.heading_path, u.position, u.first_line, u.last_line, u.label, u.table_header";

    public static UnitHit Hit(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt32(3), Lines(r, 4), Text(r, 6), Text(r, 7));

    /// <summary>The line range two nullable columns from <paramref name="first"/> on hold, or null when they hold none.</summary>
    public static LineRange? Lines(SqliteDataReader r, int first) =>
        r.IsDBNull(first) || r.IsDBNull(first + 1) ? null : new LineRange((int)r.GetInt64(first), (int)r.GetInt64(first + 1));

    /// <summary>Reads a nullable text column.</summary>
    public static string? Text(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
}
