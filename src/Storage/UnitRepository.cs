namespace DocLensMcp.Storage;

/// <summary>
/// Every query and write against the <c>units</c> table, which holds the pieces documents are cut into, and its FTS
/// index. A piece's full-text row carries the piece's own rowid and is found by it, because the full-text table does
/// not index the id column: a lookup by id reads every row, once for each of the thousands of pieces a branch switch
/// can remove. Each write to the full-text index is counted in <c>meta</c>, so the vocabulary read from it is kept
/// until the index changes.
/// </summary>
internal sealed class UnitRepository : Repository
{
    private readonly MetaRepository _meta;

    /// <summary>The vocabulary last read, with the version of the full text it was read at.</summary>
    private (TextVersion Version, Vocabulary Words)? _vocabulary;

    public UnitRepository(CorpusStore store, MetaRepository meta) : base(store)
    {
        _meta = meta;
    }

    public List<UnitRow> LiveInSource(string sourceId) =>
        Store.Query($"SELECT {RowReaders.UnitColumns} FROM units WHERE source_id = $s AND state != 'removed' ORDER BY ordinal",
            RowReaders.Unit, ("$s", sourceId));

    public List<UnitRow> RemovedInSource(string sourceId) =>
        Store.Query($"SELECT {RowReaders.UnitColumns} FROM units WHERE source_id = $s AND state = 'removed' ORDER BY ordinal",
            RowReaders.Unit, ("$s", sourceId));

    public List<string> LiveIdsInSource(string sourceId) =>
        Store.Query("SELECT id FROM units WHERE source_id = $s AND state != 'removed'", r => r.GetString(0), ("$s", sourceId));

    /// <summary>
    /// Every live section that has a heading, in document order: its source id, heading path, the lines of the
    /// file it occupies from its heading on (null when they cannot be traced), how many pieces it was cut into and its
    /// index among its document's sections.
    /// </summary>
    public List<(string Source, string Heading, LineRange? Lines, int Pieces, int SectionOrdinal)> LiveHeadings() =>
        Store.Query("""
            SELECT source_id, heading_path, min(section_first), min(section_last), count(*), section FROM units
            WHERE state != 'removed' AND heading_path != ''
            GROUP BY source_id, section, heading_path ORDER BY source_id, min(ordinal)
            """,
            r => (Source: r.GetString(0), Heading: r.GetString(1), Lines: RowReaders.Lines(r, 2), Pieces: r.GetInt32(4),
                SectionOrdinal: r.GetInt32(5)));

    /// <summary>
    /// Every live piece of a section with a heading that carries a list item's label, in document order: its source id,
    /// the index of its section, its position under its heading path and its label.
    /// </summary>
    public List<(string Source, int SectionOrdinal, int Position, string Label)> LiveLabels() =>
        Store.Query("""
            SELECT source_id, section, position, label FROM units
            WHERE state != 'removed' AND heading_path != '' AND label IS NOT NULL
            ORDER BY source_id, ordinal
            """,
            r => (Source: r.GetString(0), SectionOrdinal: r.GetInt32(1), Position: r.GetInt32(2), Label: r.GetString(3)));

    public int CountLive() => Store.Scalar<int>("SELECT count(*) FROM units WHERE state != 'removed'");

    /// <summary>
    /// How many live pieces each source holds, in one query. A sync that skips a
    /// thousand unchanged sources still reports how many pieces it left alone,
    /// and asking per source would put the per-source cost straight back.
    /// </summary>
    public Dictionary<string, int> LiveCountsBySource()
    {
        var rows = Store.Query(
            "SELECT source_id, count(*) FROM units WHERE state != 'removed' GROUP BY source_id",
            r => (Id: r.GetString(0), Count: r.GetInt32(1)));
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in rows)
            map[row.Id] = row.Count;
        return map;
    }

    public void Insert(string id, string sourceId, string headingPath, string bodyHash, string pathHash, string text, UnitPlace place,
        string embedKey)
    {
        Store.Execute($"""
            INSERT INTO units(id, source_id, heading_path, body_hash, path_hash, text, state, embed_key, {PlaceColumns})
            VALUES ($id, $s, $path, $body, $phash, $text, 'ok', $key, {PlaceValues})
            """,
            Place(place, ("$id", id), ("$s", sourceId), ("$path", headingPath), ("$body", bodyHash), ("$phash", pathHash), ("$text", text),
                ("$key", embedKey)));
        InsertFts(id);
    }

    /// <summary>A piece whose text is as stored, at the place the document now puts it, embedded from what it now is.</summary>
    public void UpdatePosition(string id, UnitPlace place, string embedKey) =>
        Store.Execute($"UPDATE units SET embed_key = $key, {PlaceSet} WHERE id = $id", Place(place, ("$key", embedKey), ("$id", id)));

    public void ChangeBody(string id, string bodyHash, string text, UnitPlace place, string embedKey)
    {
        Store.Execute($"UPDATE units SET body_hash = $body, text = $text, embed_key = $key, {PlaceSet} WHERE id = $id",
            Place(place, ("$body", bodyHash), ("$text", text), ("$key", embedKey), ("$id", id)));
        DeleteFts(id);
        InsertFts(id);
    }

    /// <summary>A piece the document had, lost and has again: the same unit, with its text and place as they are now.</summary>
    public void Revive(string id, string headingPath, string pathHash, string bodyHash, string text, UnitPlace place, string embedKey)
    {
        Store.Execute($"""
            UPDATE units SET heading_path = $path, path_hash = $phash, body_hash = $body, text = $text, state = 'ok',
                embed_key = $key, {PlaceSet}
            WHERE id = $id
            """, Place(place, ("$path", headingPath), ("$phash", pathHash), ("$body", bodyHash), ("$text", text), ("$key", embedKey),
            ("$id", id)));
        InsertFts(id);
    }

    /// <summary>The full-text rows of a source's live pieces written again, with the title the source has now.</summary>
    public void Retitle(string sourceId)
    {
        foreach (var id in LiveIdsInSource(sourceId))
        {
            DeleteFts(id);
            InsertFts(id);
        }
    }

    public void MarkRemoved(string id)
    {
        Store.Execute("UPDATE units SET state = 'removed' WHERE id = $id", ("$id", id));
        DeleteFts(id);
    }

    /// <summary>
    /// The live pieces that match an FTS5 query, best first by BM25 over the columns, each match weighted by
    /// <paramref name="weights"/> (the unindexed id by 0), and then in document order, at most <paramref name="limit"/> of
    /// them, each with its document's signal time. BM25 saturates each word's weighted count, so a word in both the title
    /// and the heading, as a Markdown document's first heading usually repeats its title, adds less than the two would apart.
    /// </summary>
    public List<UnitHit> KeywordSearch(string ftsQuery, int limit, (double Text, double Title, double Heading) weights) =>
        Store.Query(
            """
            SELECT u.id, u.source_id, u.heading_path, u.position, u.first_line, u.last_line, s.signal_time,
                bm25(units_fts, 0.0, $wtext, $wtitle, $wheading) AS score, u.label, u.table_header
            FROM units_fts f JOIN units u ON u.id = f.id JOIN sources s ON s.id = u.source_id
            WHERE units_fts MATCH $q AND u.state != 'removed'
            ORDER BY score, u.source_id, u.ordinal LIMIT $k
            """,
            r => new UnitHit(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt32(3), RowReaders.Lines(r, 4), r.GetString(6),
                r.GetDouble(7), RowReaders.Text(r, 8), RowReaders.Text(r, 9)),
            ("$q", ftsQuery), ("$k", limit), ("$wtext", weights.Text), ("$wtitle", weights.Title), ("$wheading", weights.Heading));

    /// <summary>
    /// The pieces <paramref name="ids"/> names that are live, as a search finds them, each with its document's signal time
    /// and a score of 0, in document order: by document, then by place in it.
    /// </summary>
    public List<UnitHit> LiveHits(IReadOnlyList<string> ids)
    {
        if (ids.Count == 0)
            return new List<UnitHit>();
        var names = ids.Select((_, i) => $"$i{i}").ToList();
        return Store.Query(
            $"""
            SELECT u.id, u.source_id, u.heading_path, u.position, u.first_line, u.last_line, s.signal_time, u.label, u.table_header
            FROM units u JOIN sources s ON s.id = u.source_id
            WHERE u.id IN ({string.Join(", ", names)}) AND u.state != 'removed'
            ORDER BY u.source_id, u.ordinal
            """,
            r => new UnitHit(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt32(3), RowReaders.Lines(r, 4), r.GetString(6), 0,
                RowReaders.Text(r, 7), RowReaders.Text(r, 8)),
            ids.Select((id, i) => (names[i], (object?)id)).ToArray());
    }

    /// <summary>The text of each of the pieces <paramref name="ids"/> names, by id, in one query.</summary>
    public Dictionary<string, string> Texts(IReadOnlyList<string> ids)
    {
        if (ids.Count == 0)
            return new Dictionary<string, string>(StringComparer.Ordinal);
        var names = ids.Select((_, i) => $"$i{i}").ToList();
        return Store.Query($"SELECT id, text FROM units WHERE id IN ({string.Join(", ", names)})",
                r => (Id: r.GetString(0), Text: r.GetString(1)), ids.Select((id, i) => (names[i], (object?)id)).ToArray())
            .ToDictionary(row => row.Id, row => row.Text, StringComparer.Ordinal);
    }

    /// <summary>Whether any live piece matches an FTS5 query.</summary>
    public bool AnyMatch(string ftsQuery) =>
        Store.Scalar<long>("SELECT EXISTS (SELECT 1 FROM units_fts WHERE units_fts MATCH $q)", ("$q", ftsQuery)) == 1;

    /// <summary>
    /// The full-text index's stems made of the letters a to z, each with how many live pieces hold it. Reading them reads
    /// the whole index, so they are read once and again only after the index has taken a write, from any process, or the
    /// file was built again.
    /// </summary>
    public Vocabulary Vocabulary()
    {
        var version = _meta.TextVersion;
        if (_vocabulary is { } kept && kept.Version == version)
            return kept.Words;
        var words = new Vocabulary(Store.Query("SELECT term, doc FROM units_vocab", r => (r.GetString(0), r.GetInt32(1))));
        _vocabulary = (version, words);
        return words;
    }

    /// <summary>The columns a piece's place is written to, the parameters that write them, and the assignments that rewrite them.</summary>
    private const string PlaceColumns =
        "ordinal, section, position, joint, char_start, char_end, first_line, last_line, section_first, section_last, label, table_header";

    private const string PlaceValues = "$ord, $sec, $pos, $joint, $cs, $ce, $fl, $ll, $sf, $sl, $label, $theader";

    private const string PlaceSet = "ordinal = $ord, section = $sec, position = $pos, joint = $joint, char_start = $cs, char_end = $ce, "
        + "first_line = $fl, last_line = $ll, section_first = $sf, section_last = $sl, label = $label, "
        + "table_header = $theader";

    /// <summary><paramref name="args"/> with the parameters of <paramref name="place"/> after them.</summary>
    private static (string Name, object? Value)[] Place(UnitPlace place, params (string Name, object? Value)[] args) =>
        args.Concat(new (string, object?)[]
        {
            ("$ord", place.Ordinal), ("$sec", place.SectionOrdinal), ("$pos", place.Position), ("$joint", place.Joint),
            ("$cs", place.CharStart), ("$ce", place.CharEnd), ("$fl", place.Lines?.First), ("$ll", place.Lines?.Last),
            ("$sf", place.SectionLines?.First), ("$sl", place.SectionLines?.Last), ("$label", place.Label), ("$theader", place.TableHeader)
        }).ToArray();

    /// <summary>
    /// A piece's full-text row: its text, its document's title and its heading path, as their rows hold them now. A piece
    /// that goes on with a table is found by the table's header as the piece that starts the table is, so its header is
    /// indexed with its text. The empty piece that keeps a section without text addressable holds no title or heading either, so it is no search
    /// result: the pieces under that heading carry both.
    /// </summary>
    private void InsertFts(string id)
    {
        Store.Execute("""
            INSERT INTO units_fts(rowid, id, text, title, heading_path)
            SELECT u.rowid, u.id, concat_ws(char(10), u.table_header, u.text), iif(u.text = '', '', s.title), iif(u.text = '', '', u.heading_path)
            FROM units u JOIN sources s ON s.id = u.source_id WHERE u.id = $id
            """, ("$id", id));
        _meta.CountTextWrite();
    }

    private void DeleteFts(string id)
    {
        Store.Execute("DELETE FROM units_fts WHERE rowid = (SELECT rowid FROM units WHERE id = $id)", ("$id", id));
        _meta.CountTextWrite();
    }
}
