namespace DocLensMcp.Storage;

/// <summary>
/// Every query and write against the <c>units</c> table, which holds the pieces documents are cut into, and its FTS
/// index. A piece's id is its row's number in both tables, so its full-text row is found without a search. Each write to
/// the full-text index is counted in <c>meta</c>, so the vocabulary read from it is kept until the index changes.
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

    public List<UnitRow> InSource(string sourceId) =>
        Store.Query($"SELECT {RowReaders.UnitColumns} FROM units WHERE source_id = $s ORDER BY ordinal", RowReaders.Unit, ("$s", sourceId));

    /// <summary>
    /// The sections in <paramref name="scope"/> that have a heading, in document order: each one's source id, heading path,
    /// the lines of the file it occupies from its heading on (null when they cannot be traced), how many pieces it was cut
    /// into and its index among its document's sections.
    /// </summary>
    public List<(string Source, string Heading, LineRange? Lines, int Pieces, int SectionOrdinal)> Headings(Scope scope) =>
        Store.Query($"""
            SELECT source_id, heading_path, min(section_first), min(section_last), count(*), section FROM units
            WHERE heading_path != '' AND {In(scope, "source_id")}
            GROUP BY source_id, section, heading_path ORDER BY source_id, min(ordinal)
            """,
            r => (Source: r.GetString(0), Heading: r.GetString(1), Lines: RowReaders.Lines(r, 2), Pieces: r.GetInt32(4),
                SectionOrdinal: r.GetInt32(5)), ("$scope", scope.Path));

    /// <summary>
    /// The pieces of <paramref name="sourceId"/> that lie under a heading and carry a list item's label, in document order:
    /// each one's index of its section, its position under its heading path and its label.
    /// </summary>
    public List<(int SectionOrdinal, int Position, string Label)> Labels(string sourceId) =>
        Store.Query("""
            SELECT section, position, label FROM units
            WHERE source_id = $s AND heading_path != '' AND label IS NOT NULL
            ORDER BY ordinal
            """,
            r => (SectionOrdinal: r.GetInt32(0), Position: r.GetInt32(1), Label: r.GetString(2)), ("$s", sourceId));

    /// <summary>How many pieces the documents in <paramref name="scope"/> are cut into.</summary>
    public int Count(Scope scope) =>
        Store.Scalar<int>($"SELECT count(*) FROM units WHERE {In(scope, "source_id")}", ("$scope", scope.Path));

    /// <summary>
    /// How many pieces each source in <paramref name="scope"/> holds, in one query; one that holds none has no count. A sync
    /// that skips a thousand unchanged sources still reports how many pieces it left alone, and asking per source would put
    /// the per-source cost straight back.
    /// </summary>
    public Dictionary<string, int> CountsBySource(Scope scope)
    {
        var rows = Store.Query(
            $"SELECT source_id, count(*) FROM units WHERE {In(scope, "source_id")} GROUP BY source_id",
            r => (Id: r.GetString(0), Count: r.GetInt32(1)), ("$scope", scope.Path));
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in rows)
            map[row.Id] = row.Count;
        return map;
    }

    public void Insert(string sourceId, string headingPath, string bodyHash, string text, UnitPlace place, string embedKey)
    {
        Store.Execute($"""
            INSERT INTO units(source_id, heading_path, body_hash, text, embed_key, {PlaceColumns})
            VALUES ($s, $path, $body, $text, $key, {PlaceValues})
            """,
            Place(place, ("$s", sourceId), ("$path", headingPath), ("$body", bodyHash), ("$text", text), ("$key", embedKey)));
        InsertFts(Store.LastInsertId);
    }

    /// <summary>A piece whose text is as stored, at the place the document now puts it, embedded from what it now is.</summary>
    public void UpdatePosition(long id, UnitPlace place, string embedKey) =>
        Store.Execute($"UPDATE units SET embed_key = $key, {PlaceSet} WHERE id = $id", Place(place, ("$key", embedKey), ("$id", id)));

    public void ChangeBody(long id, string bodyHash, string text, UnitPlace place, string embedKey)
    {
        Store.Execute($"UPDATE units SET body_hash = $body, text = $text, embed_key = $key, {PlaceSet} WHERE id = $id",
            Place(place, ("$body", bodyHash), ("$text", text), ("$key", embedKey), ("$id", id)));
        DeleteFts(id);
        InsertFts(id);
    }

    /// <summary>The full-text rows of a source's pieces written again, with the title the source has now.</summary>
    public void Retitle(string sourceId)
    {
        foreach (var id in Store.Query("SELECT id FROM units WHERE source_id = $s", r => r.GetInt64(0), ("$s", sourceId)))
        {
            DeleteFts(id);
            InsertFts(id);
        }
    }

    /// <summary>Deletes a piece its document no longer has, its full-text row first.</summary>
    public void Delete(long id)
    {
        DeleteFts(id);
        Store.Execute("DELETE FROM units WHERE id = $id", ("$id", id));
    }

    /// <summary>Deletes every piece of a source, and returns how many there were.</summary>
    public int DeleteInSource(string sourceId)
    {
        Store.Execute("DELETE FROM units_fts WHERE rowid IN (SELECT id FROM units WHERE source_id = $s)", ("$s", sourceId));
        _meta.CountTextWrite();
        return Store.Execute("DELETE FROM units WHERE source_id = $s", ("$s", sourceId));
    }

    /// <summary>
    /// The pieces in <paramref name="scope"/> that match an FTS5 query, best first by BM25 over the columns, each match
    /// weighted by <paramref name="weights"/>, and then in document order, at most <paramref name="limit"/> of them.
    /// BM25 saturates each word's weighted count, so a word in both the title and the heading, as a Markdown document's
    /// first heading usually repeats its title, adds less than the two would apart.
    /// </summary>
    public List<UnitHit> KeywordSearch(string ftsQuery, Scope scope, int limit, (double Text, double Title, double Heading) weights) =>
        Store.Query(
            $"""
            SELECT {RowReaders.HitColumns} FROM units_fts f JOIN units u ON u.id = f.rowid
            WHERE units_fts MATCH $q AND {In(scope, "u.source_id")}
            ORDER BY bm25(units_fts, $wtext, $wtitle, $wheading), u.source_id, u.ordinal LIMIT $k
            """,
            RowReaders.Hit,
            ("$q", ftsQuery), ("$scope", scope.Path), ("$k", limit), ("$wtext", weights.Text), ("$wtitle", weights.Title),
            ("$wheading", weights.Heading));

    /// <summary>
    /// The pieces <paramref name="ids"/> names that <paramref name="scope"/> still holds, in document order: by
    /// document, then by place in it.
    /// </summary>
    public List<UnitHit> Hits(IReadOnlyList<long> ids, Scope scope)
    {
        if (ids.Count == 0)
            return new List<UnitHit>();
        var names = ids.Select((_, i) => $"$i{i}").ToList();
        return Store.Query(
            $"""
            SELECT {RowReaders.HitColumns} FROM units u
            WHERE u.id IN ({string.Join(", ", names)}) AND {In(scope, "u.source_id")}
            ORDER BY u.source_id, u.ordinal
            """,
            RowReaders.Hit,
            ids.Select((id, i) => (names[i], (object?)id)).Append(("$scope", scope.Path)).ToArray());
    }

    /// <summary>
    /// The text of each of the pieces <paramref name="ids"/> names, by id, in one query; one another server has deleted
    /// since its id was read has none.
    /// </summary>
    public Dictionary<long, string> Texts(IReadOnlyList<long> ids)
    {
        if (ids.Count == 0)
            return new Dictionary<long, string>();
        var names = ids.Select((_, i) => $"$i{i}").ToList();
        return Store.Query($"SELECT id, text FROM units WHERE id IN ({string.Join(", ", names)})",
                r => (Id: r.GetInt64(0), Text: r.GetString(1)), ids.Select((id, i) => (names[i], (object?)id)).ToArray())
            .ToDictionary(row => row.Id, row => row.Text);
    }

    /// <summary>Whether any piece matches an FTS5 query.</summary>
    public bool AnyMatch(string ftsQuery) =>
        Store.Scalar<long>("SELECT EXISTS (SELECT 1 FROM units_fts WHERE units_fts MATCH $q)", ("$q", ftsQuery)) == 1;

    /// <summary>The first match of an FTS5 term as the first piece holding it writes it, in lower case; null when no piece matches.</summary>
    public string? WrittenForm(string term)
    {
        // Two code points Unicode sets apart for a program's own use, never for text.
        const char Open = '\uFDD0', Close = '\uFDD1';
        var marked = Store.Scalar<string>("""
            SELECT highlight(units_fts, 0, $open, $close) || char(10) || highlight(units_fts, 1, $open, $close) || char(10)
                || highlight(units_fts, 2, $open, $close)
            FROM units_fts WHERE units_fts MATCH $q LIMIT 1
            """, ("$q", term), ("$open", Open.ToString()), ("$close", Close.ToString()));
        if (marked == null)
            return null;
        var start = marked.IndexOf(Open) + 1;
        return marked[start..marked.IndexOf(Close, start)].ToLowerInvariant();
    }

    /// <summary>
    /// The full-text index's stems made of the letters a to z, each with how many pieces hold it. Reading them reads
    /// the whole index, so they are read once and again only after the index has taken a write, from any process, or the
    /// file was built again.
    /// </summary>
    public Vocabulary Vocabulary()
    {
        var version = _meta.TextVersion;
        if (_vocabulary is { } kept && kept.Version == version)
            return kept.Words;
        var words = new Vocabulary(Store.Query("SELECT term, doc FROM units_vocab", r => (Stem: r.GetString(0), Pieces: r.GetInt32(1)))
            .Where(w => Domain.Vocabulary.IsLetters(w.Stem)));
        _vocabulary = (version, words);
        return words;
    }

    /// <summary>The columns a piece's place is written to, the parameters that write them, and the assignments that rewrite them.</summary>
    private const string PlaceColumns =
        "ordinal, section, position, joint, char_start, char_end, first_line, last_line, line_map, heading, section_first, section_last, "
        + "label, table_header, searched";

    private const string PlaceValues =
        "$ord, $sec, $pos, $joint, $cs, $ce, $fl, $ll, $map, $heading, $sf, $sl, $label, $theader, $searched";

    private const string PlaceSet = "ordinal = $ord, section = $sec, position = $pos, joint = $joint, char_start = $cs, char_end = $ce, "
        + "first_line = $fl, last_line = $ll, line_map = $map, heading = $heading, section_first = $sf, section_last = $sl, "
        + "label = $label, table_header = $theader, searched = $searched";

    /// <summary><paramref name="args"/> with the parameters of <paramref name="place"/> after them.</summary>
    private static (string Name, object? Value)[] Place(UnitPlace place, params (string Name, object? Value)[] args) =>
        args.Concat(new (string, object?)[]
        {
            ("$ord", place.Ordinal), ("$sec", place.SectionOrdinal), ("$pos", place.Position), ("$joint", place.Joint),
            ("$cs", place.CharStart), ("$ce", place.CharEnd), ("$fl", place.Lines?.First), ("$ll", place.Lines?.Last),
            ("$map", place.LineMap), ("$heading", place.Heading),
            ("$sf", place.SectionLines?.First), ("$sl", place.SectionLines?.Last), ("$label", place.Label), ("$theader", place.TableHeader),
            ("$searched", place.Searched)
        }).ToArray();

    /// <summary>
    /// A piece's full-text row: its text, its document's title and its heading path, as their rows hold them now. A piece
    /// that goes on with a table is found by the table's header as the piece that starts the table is, so its header is
    /// indexed with its text. The empty piece that keeps a section without text addressable holds no title or heading
    /// either, so it is no search result: the pieces under that heading carry both. A piece with something else to be
    /// searched by holds that and no title.
    /// </summary>
    private void InsertFts(long id)
    {
        Store.Execute("""
            INSERT INTO units_fts(rowid, text, title, heading_path)
            SELECT u.id, ifnull(u.searched, concat_ws(char(10), u.table_header, u.text)),
                iif(u.text = '' OR u.searched IS NOT NULL, '', s.title), iif(u.text = '', '', u.heading_path)
            FROM units u JOIN sources s ON s.id = u.source_id WHERE u.id = $id
            """, ("$id", id));
        _meta.CountTextWrite();
    }

    private void DeleteFts(long id)
    {
        Store.Execute("DELETE FROM units_fts WHERE rowid = $id", ("$id", id));
        _meta.CountTextWrite();
    }
}
