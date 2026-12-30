namespace DocLensMcp.Storage;

/// <summary>Every query and write against the <c>sources</c> table.</summary>
internal sealed class SourceRepository : Repository
{
    public SourceRepository(CorpusStore store) : base(store) { }

    public SourceRow? Find(string id) =>
        Store.QueryOne($"SELECT {RowReaders.SourceColumns} FROM sources WHERE id = $id", RowReaders.Source, ("$id", id));

    /// <summary>The sources <paramref name="ids"/> names, by id, in one query; one the index does not hold has none.</summary>
    public Dictionary<string, SourceRow> ById(IReadOnlyList<string> ids)
    {
        var (clause, args) = InList("$i", ids);
        return Store.Query($"SELECT {RowReaders.SourceColumns} FROM sources WHERE id IN ({clause})", RowReaders.Source, args)
            .ToDictionary(row => row.Id, StringComparer.Ordinal);
    }

    /// <summary>The sources <paramref name="scope"/> holds, by id.</summary>
    public List<SourceRow> All(Scope scope) =>
        Store.Query($"SELECT {RowReaders.SourceColumns} FROM sources WHERE {In(scope, "id")} ORDER BY id", RowReaders.Source,
            ("$scope", scope.Path));

    /// <summary>The id of every source, in order.</summary>
    public List<string> Ids() => Store.Query("SELECT id FROM sources ORDER BY id", r => r.GetString(0));

    /// <summary>Whether <paramref name="scope"/> holds any source.</summary>
    public bool AnyIn(Scope scope) =>
        Store.Scalar<long>($"SELECT EXISTS (SELECT 1 FROM sources WHERE {In(scope, "id")})", ("$scope", scope.Path)) == 1;

    /// <summary>How many sources <paramref name="scope"/> holds.</summary>
    public int Count(Scope scope) =>
        Store.Scalar<int>($"SELECT count(*) FROM sources WHERE {In(scope, "id")}", ("$scope", scope.Path));

    /// <summary>How many sources in <paramref name="scope"/> carry a warning of any kind.</summary>
    public int CountWithWarnings(Scope scope) =>
        Store.Scalar<int>($"SELECT count(*) FROM sources WHERE warnings IS NOT NULL AND {In(scope, "id")}", ("$scope", scope.Path));

    /// <summary>
    /// The sources of a type a format reads that carry a warning from decoding or reading their text, by id. A source no
    /// format reads is not one; it has a reason of its own.
    /// </summary>
    public List<string> IdsWithFormatWarnings(IReadOnlyList<string> supported)
    {
        var (clause, args) = InList("$t", supported);
        return Store.Query($"SELECT id FROM sources WHERE warnings IS NOT NULL AND content_type IN ({clause}) ORDER BY id",
            r => r.GetString(0), args);
    }

    public void TouchVerified(string id, string now) =>
        Store.Execute("UPDATE sources SET last_verified_at = $t WHERE id = $s", ("$t", now), ("$s", id));

    /// <summary>
    /// The source was read and its text had not changed. The signal moved, and so may the fields stated about the
    /// document (location, type, metadata, status, date), so those are written from this read; the content hash, title,
    /// warnings and units stay, so a touched source costs one read and no unit work.
    /// </summary>
    public void TouchSignal(string id, string signal, string signalTime, string? uri, string contentType, string metadata,
        string? status, string? date, string now) =>
        Store.Execute("""
            UPDATE sources SET version = $g, signal_time = $time, uri = $u, content_type = $c, metadata = $m, status = $st,
                date = $d, last_verified_at = $t, failure = NULL, failed_signal = NULL WHERE id = $s
            """,
            ("$g", signal), ("$time", signalTime), ("$u", uri), ("$c", contentType), ("$m", metadata), ("$st", status),
            ("$d", date), ("$t", now), ("$s", id));

    /// <summary>
    /// Every source's stored version signal, content hash, whether its last read failed, and the signal
    /// an unparsable document failed at, in one query. The sync diff asks once and compares in memory, because a query per
    /// source is the cost the signal exists to remove.
    /// </summary>
    public Dictionary<string, (string Signal, string ContentHash, bool Failed, string? FailedSignal)> SignalsById()
    {
        var rows = Store.Query("SELECT id, version, content_hash, failure IS NOT NULL, failed_signal FROM sources",
            r => (Id: r.GetString(0), Signal: r.GetString(1), Hash: r.GetString(2),
                Failed: r.GetInt64(3) != 0, FailedSignal: r.IsDBNull(4) ? null : r.GetString(4)));
        var map = new Dictionary<string, (string, string, bool, string?)>(StringComparer.Ordinal);
        foreach (var row in rows)
            map[row.Id] = (row.Signal, row.Hash, row.Failed, row.FailedSignal);
        return map;
    }

    /// <summary>
    /// Records a listed source that could not be read. One the index holds keeps its version, hash and units and only
    /// gains the failure; one it does not hold is stored with no version or hash, which nothing matches.
    /// <paramref name="failedSignal"/> is the signal an unparsable document was listed with, so the sync rereads it only once
    /// the signal moves; an unreadable source has none and is read again on every sync.
    /// </summary>
    public void MarkFailed(string id, string connector, string? uri, string title, string contentType, string failure,
        string? failedSignal, string now) =>
        Store.Execute("""
            INSERT INTO sources(id, connector, uri, title, version, content_hash, content_type, metadata,
                status, warnings, last_verified_at, failure, failed_signal)
            VALUES ($id, $connector, $uri, $title, '', '', $type, '{}', NULL, NULL, $t, $f, $fs)
            ON CONFLICT(id) DO UPDATE SET failure = excluded.failure, failed_signal = excluded.failed_signal
            """,
            ("$id", id), ("$connector", connector), ("$uri", uri), ("$title", title), ("$type", contentType),
            ("$t", now), ("$f", failure), ("$fs", failedSignal));

    /// <summary>What the last attempt to read this source stored about why it failed, or null when it did not fail.</summary>
    public string? FailureOf(string id) => Store.Scalar<string>("SELECT failure FROM sources WHERE id = $s", ("$s", id));

    /// <summary>The sources the last attempt could not read — fetch, not parse — by id.</summary>
    public List<string> ReadFailedIds() =>
        Store.Query("SELECT id FROM sources WHERE failure IS NOT NULL AND failed_signal IS NULL ORDER BY id", r => r.GetString(0));

    /// <summary>The documents that could not be parsed, by id: a parse failure is the one that stores the signal it failed at.</summary>
    public List<string> ParseFailedIds() =>
        Store.Query("SELECT id FROM sources WHERE failure IS NOT NULL AND failed_signal IS NOT NULL ORDER BY id", r => r.GetString(0));

    /// <summary>The sources of a content type this build has no format for, by id.</summary>
    public List<string> IdsWithContentTypeNotIn(IReadOnlyList<string> supported)
    {
        var (clause, args) = InList("$t", supported);
        return Store.Query($"SELECT id FROM sources WHERE content_type NOT IN ({clause}) ORDER BY id", r => r.GetString(0), args);
    }

    /// <summary>Deletes a source that is gone; its pieces are deleted before it.</summary>
    public void Delete(string id) => Store.Execute("DELETE FROM sources WHERE id = $s", ("$s", id));

    /// <summary>
    /// Writes a source as it was just read: <paramref name="version"/> is the
    /// connector's own version signal, <paramref name="signalTime"/> the time
    /// the source gives the version, <paramref name="contentHash"/> the hash of
    /// the bytes, <paramref name="status"/> and <paramref name="date"/> what the
    /// document states about itself, <paramref name="metadata"/> a JSON object of
    /// its other fields ("{}" for a file that states none), and <paramref name="lines"/>
    /// how many lines the file has, or null when its text could not be read.
    /// <paramref name="warnings"/> is what decoding and reading the text had to say.
    /// </summary>
    public void Upsert(string id, string connector, string? uri, string title, string version, string signalTime, string contentHash,
        string contentType, string metadata, string? status, string? date, int? lines, string? warnings, string now) =>
        Store.Execute("""
            INSERT INTO sources(id, connector, uri, title, version, signal_time, content_hash, content_type, metadata,
                status, date, lines, warnings, last_verified_at, failure)
            VALUES ($id, $connector, $uri, $title, $version, $time, $hash, $type, $meta, $status, $date, $lines, $warnings, $t, NULL)
            ON CONFLICT(id) DO UPDATE SET connector = excluded.connector, uri = excluded.uri, title = excluded.title,
                version = excluded.version, signal_time = excluded.signal_time, content_hash = excluded.content_hash,
                content_type = excluded.content_type, metadata = excluded.metadata, status = excluded.status,
                date = excluded.date, lines = excluded.lines, warnings = excluded.warnings,
                last_verified_at = excluded.last_verified_at, failure = NULL, failed_signal = NULL
            """,
            ("$id", id), ("$connector", connector), ("$uri", uri), ("$title", title), ("$version", version), ("$time", signalTime),
            ("$hash", contentHash), ("$type", contentType), ("$meta", metadata), ("$status", status),
            ("$date", date), ("$lines", lines), ("$warnings", warnings), ("$t", now));
}
