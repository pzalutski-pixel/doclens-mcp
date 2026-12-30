namespace DocLensMcp.Storage;

/// <summary>
/// What the embedding worker reads of the <c>units</c> table: which texts the pieces are embedded from, and those texts.
/// </summary>
internal sealed class EmbeddingRepository : Repository
{
    public EmbeddingRepository(CorpusStore store) : base(store) { }

    /// <summary>Every piece with text: its id and the key of the text it is embedded from.</summary>
    public List<(long Id, string Key)> TextKeys() =>
        Store.Query("SELECT id, embed_key FROM units WHERE embed_key != ''", r => (Id: r.GetInt64(0), Key: r.GetString(1)));

    /// <summary>The keys of the texts the pieces in <paramref name="scope"/> are embedded from.</summary>
    public HashSet<string> TextKeysIn(Scope scope) =>
        Store.Query($"SELECT embed_key FROM units WHERE embed_key != '' AND {In(scope, "source_id")}", r => r.GetString(0),
            ("$scope", scope.Path)).ToHashSet(StringComparer.Ordinal);

    /// <summary>How many pieces have text, each of which wants a vector.</summary>
    public int CountWithText() => Store.Scalar<int>("SELECT count(*) FROM units WHERE embed_key != ''");

    /// <summary>
    /// The text <paramref name="key"/> is embedded from, as one piece holding it has it: its document's title, its
    /// heading path, the header row of the table it goes on with, or null, its text, and what it is searched by in their
    /// place, or null; null when no piece holds it.
    /// </summary>
    public (string Title, string HeadingPath, string? TableHeader, string Text, string? Searched)? Input(string key) =>
        Store.Query("""
            SELECT s.title, u.heading_path, u.table_header, u.text, u.searched FROM units u JOIN sources s ON s.id = u.source_id
            WHERE u.embed_key = $k LIMIT 1
            """, r => (Title: r.GetString(0), HeadingPath: r.GetString(1), TableHeader: RowReaders.Text(r, 2), Text: r.GetString(3),
                Searched: RowReaders.Text(r, 4)),
            ("$k", key)) is [var one]
            ? one
            : null;
}
