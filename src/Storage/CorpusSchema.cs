namespace DocLensMcp.Storage;

/// <summary>
/// The corpus index schema at the current <see cref="Version"/>. An index is a cache of the sources, so it is never
/// migrated: a file stamped with any other version, or missing a table <see cref="Statements"/> declares, is discarded
/// and rebuilt. A schema change is an edit of the statements and a bumped <see cref="Version"/>, nothing else.
/// </summary>
internal static class CorpusSchema
{
    /// <summary>The version this build writes; every index stamped otherwise is rebuilt, whichever build stamped it.</summary>
    public const int Version = 30;

    /// <summary>
    /// Every table the schema text declares, in order, read from the schema itself, so the list an opened index is checked
    /// against cannot drift from the statements.
    /// </summary>
    public static List<string> DeclaredTables() => SplitStatements(Statements)
        .Select(DeclaredTable)
        .Where(name => name != null)
        .Select(name => name!)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    /// <summary>
    /// The whole schema: the sources a corpus lists, each with when its file was last saved, how many lines it has and the
    /// status and date it states about itself, why one could not be read and the signal a document failed to parse at; the
    /// pieces (units) each document is cut into, each with its key's heading path and position, the section it was cut from,
    /// the whitespace before it in that section, the lines of the file it and its section occupy, which of them each line of
    /// its text came from (null when each is the one after the last), its section's own heading (empty when it has none), the
    /// hash of the text it is embedded from (empty for a piece with no text), the label of the numbered list item it is a piece
    /// of (null when it is none) and the header row of the table it goes on with (null when it goes on with none), under a
    /// number no other piece is ever given, so one read by an earlier statement never names another piece; the full-text index
    /// over each piece's text, its table header with it, its document's title and its heading path, each a column of its own,
    /// every word folded to lower case without its diacritics and stemmed by Porter's rules; that index's vocabulary, each stem
    /// with the number of pieces holding it; and the embedding leases, each a text one doclens process is embedding for one
    /// model profile, and until when.
    /// </summary>
    public const string Statements = """
        CREATE TABLE meta (key TEXT PRIMARY KEY, value TEXT);
        CREATE TABLE sources (
            id               TEXT PRIMARY KEY,
            connector        TEXT NOT NULL,
            uri              TEXT,
            title            TEXT NOT NULL DEFAULT '',
            version          TEXT NOT NULL,
            signal_time      TEXT NOT NULL DEFAULT '',
            content_hash     TEXT NOT NULL,
            status           TEXT,
            date             TEXT,
            lines            INTEGER,
            warnings         TEXT,
            last_verified_at TEXT NOT NULL,
            content_type     TEXT NOT NULL DEFAULT 'text/markdown',
            metadata         TEXT NOT NULL DEFAULT '{}',
            failure          TEXT,
            failed_signal    TEXT
        );
        CREATE TABLE units (
            id            INTEGER PRIMARY KEY AUTOINCREMENT,
            source_id     TEXT NOT NULL REFERENCES sources(id),
            heading_path  TEXT NOT NULL DEFAULT '',
            position      INTEGER NOT NULL,
            section       INTEGER NOT NULL,
            ordinal       INTEGER NOT NULL,
            body_hash     TEXT NOT NULL,
            text          TEXT NOT NULL,
            joint         TEXT NOT NULL DEFAULT '',
            char_start    INTEGER NOT NULL DEFAULT 0,
            char_end      INTEGER NOT NULL DEFAULT 0,
            first_line    INTEGER,
            last_line     INTEGER,
            line_map      TEXT,
            heading       TEXT NOT NULL DEFAULT '',
            section_first INTEGER,
            section_last  INTEGER,
            embed_key     TEXT NOT NULL DEFAULT '',
            label         TEXT,
            table_header  TEXT
        );
        CREATE INDEX ix_units_source ON units(source_id);
        CREATE INDEX ix_units_embed_key ON units(embed_key);
        CREATE VIRTUAL TABLE units_fts USING fts5(text, title, heading_path,
            tokenize = 'porter unicode61 remove_diacritics 2');
        CREATE VIRTUAL TABLE units_vocab USING fts5vocab(units_fts, row);
        CREATE TABLE embedding_leases (
            profile    TEXT NOT NULL,
            key        TEXT NOT NULL,
            holder     TEXT NOT NULL,
            expires_at TEXT NOT NULL,
            PRIMARY KEY (profile, key)
        ) WITHOUT ROWID;
        """;

    /// <summary>
    /// The table a table declaration names, or null for a statement that names
    /// none: an index, a trigger, a view. The optional VIRTUAL and
    /// IF NOT EXISTS words are stepped over, and a name written against its own
    /// opening bracket, or quoted, still reads as the name.
    /// </summary>
    public static string? DeclaredTable(string statement)
    {
        var words = statement.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var i = 0;
        if (!Word(words, i++, "CREATE"))
            return null;
        if (Word(words, i, "VIRTUAL"))
            i++;
        if (!Word(words, i++, "TABLE"))
            return null;
        if (Word(words, i, "IF") && Word(words, i + 1, "NOT") && Word(words, i + 2, "EXISTS"))
            i += 3;
        if (i >= words.Length)
            return null;
        var name = words[i];
        var bracket = name.IndexOf('(', StringComparison.Ordinal);
        if (bracket >= 0)
            name = name[..bracket];
        name = name.Trim('"', '`', '[', ']');
        return name.Length == 0 ? null : name;
    }

    private static bool Word(string[] words, int index, string expected) =>
        index < words.Length && words[index].Equals(expected, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The schema script split into the statements it is written as. A
    /// semicolon inside a SQL string literal ('a;b', with '' for an escaped
    /// quote) belongs to the literal, not to the script, so it never ends a
    /// statement: a naive split on ';' would apply half a table declaration.
    /// </summary>
    internal static IEnumerable<string> SplitStatements(string ddl)
    {
        var start = 0;
        var inLiteral = false;
        for (var i = 0; i < ddl.Length; i++)
        {
            if (ddl[i] == '\'')
                inLiteral = !inLiteral;
            else if (ddl[i] == ';' && !inLiteral)
            {
                var statement = ddl[start..i].Trim();
                if (statement.Length > 0)
                    yield return statement;
                start = i + 1;
            }
        }
        var tail = ddl[start..].Trim();
        if (tail.Length > 0)
            yield return tail;
    }
}
