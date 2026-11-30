namespace DocLensMcp.Storage;

/// <summary>Every query and write against the <c>sources</c> table.</summary>
internal sealed class SourceRepository : Repository
{
    public SourceRepository(CorpusStore store) : base(store) { }

    public SourceRow? Find(string id) =>
        Store.QueryOne($"SELECT {RowReaders.SourceColumns} FROM sources WHERE id = $id", RowReaders.Source, ("$id", id));

    public SourceRow? FindLive(string id) =>
        Store.QueryOne($"SELECT {RowReaders.SourceColumns} FROM sources WHERE id = $id AND removed = 0", RowReaders.Source, ("$id", id));

    public List<SourceRow> AllLive() =>
        Store.Query($"SELECT {RowReaders.SourceColumns} FROM sources WHERE removed = 0 ORDER BY id", RowReaders.Source);

    public int CountLive() => Store.Scalar<int>("SELECT count(*) FROM sources WHERE removed = 0");

    /// <summary>How many live sources carry a warning of any kind.</summary>
    public int CountLiveWithWarnings() =>
        Store.Scalar<int>("SELECT count(*) FROM sources WHERE removed = 0 AND warnings IS NOT NULL");

    /// <summary>
    /// How many live sources of a type a format reads carry a warning from decoding or reading their text. A source no
    /// format reads is not counted; it has a reason of its own.
    /// </summary>
    public int CountLiveWithFormatWarnings(IReadOnlyList<string> supported)
    {
        var (clause, args) = InList("$t", supported);
        return Store.Scalar<int>($"SELECT count(*) FROM sources WHERE removed = 0 AND warnings IS NOT NULL AND content_type IN ({clause})", args);
    }

    /// <summary>True when the source row is still marked present (sync re-checks under its lock).</summary>
    public bool IsStillPresent(string id) => Store.Scalar<long>("SELECT removed FROM sources WHERE id = $s", ("$s", id)) == 0;

    public void TouchVerified(string id, string now) =>
        Store.Execute("UPDATE sources SET last_verified_at = $t WHERE id = $s", ("$t", now), ("$s", id));

    /// <summary>
    /// The source was read and its text had not changed. The signal moved, and so may the fields stated about the
    /// document (location, type, metadata, status), so those are written from this read; the content hash, title,
    /// warnings and units stay, so a touched source costs one read and no unit work.
    /// </summary>
    public void TouchSignal(string id, string signal, string signalTime, string? uri, string contentType, string metadata,
        string? status, string now) =>
        Store.Execute("""
            UPDATE sources SET version = $g, signal_time = $time, uri = $u, content_type = $c, metadata = $m, status = $st,
                last_verified_at = $t, failure = NULL, failed_signal = NULL WHERE id = $s
            """,
            ("$g", signal), ("$time", signalTime), ("$u", uri), ("$c", contentType), ("$m", metadata), ("$st", status),
            ("$t", now), ("$s", id));

    /// <summary>
    /// Every source's stored version signal, content hash, whether it is gone, whether its last read failed, and the signal
    /// an unparsable document failed at, in one query. The sync diff asks once and compares in memory, because a query per
    /// source is the cost the signal exists to remove.
    /// </summary>
    public Dictionary<string, (string Signal, string ContentHash, bool Removed, bool Failed, string? FailedSignal)> SignalsById()
    {
        var rows = Store.Query("SELECT id, version, content_hash, removed, failure IS NOT NULL, failed_signal FROM sources",
            r => (Id: r.GetString(0), Signal: r.GetString(1), Hash: r.GetString(2), Removed: r.GetInt64(3) != 0,
                Failed: r.GetInt64(4) != 0, FailedSignal: r.IsDBNull(5) ? null : r.GetString(5)));
        var map = new Dictionary<string, (string, string, bool, bool, string?)>(StringComparer.Ordinal);
        foreach (var row in rows)
            map[row.Id] = (row.Signal, row.Hash, row.Removed, row.Failed, row.FailedSignal);
        return map;
    }

    /// <summary>
    /// Records a listed source that could not be read. One the index holds keeps its version, hash and units and only
    /// gains the failure; one never read, or removed, is stored with no version or hash, which nothing matches.
    /// <paramref name="failedSignal"/> is the signal an unparsable document was listed with, so the sync rereads it only once
    /// the signal moves; an unreadable source has none and is read again on every sync.
    /// </summary>
    public void MarkFailed(string id, string connector, string? uri, string title, string contentType, string failure,
        string? failedSignal, string now) =>
        Store.Execute("""
            INSERT INTO sources(id, connector, uri, title, version, content_hash, content_type, metadata,
                status, warnings, last_verified_at, removed, failure, failed_signal)
            VALUES ($id, $connector, $uri, $title, '', '', $type, '{}', NULL, NULL, $t, 0, $f, $fs)
            ON CONFLICT(id) DO UPDATE SET failure = excluded.failure, failed_signal = excluded.failed_signal, removed = 0,
                version = CASE WHEN sources.removed = 1 THEN '' ELSE sources.version END,
                content_hash = CASE WHEN sources.removed = 1 THEN '' ELSE sources.content_hash END
            """,
            ("$id", id), ("$connector", connector), ("$uri", uri), ("$title", title), ("$type", contentType),
            ("$t", now), ("$f", failure), ("$fs", failedSignal));

    /// <summary>What the last attempt to read this source stored about why it failed, or null when it did not fail.</summary>
    public string? FailureOf(string id) => Store.Scalar<string>("SELECT failure FROM sources WHERE id = $s", ("$s", id));

    /// <summary>The live sources the last attempt could not read — fetch, not parse — by id.</summary>
    public List<string> LiveFailedIds() =>
        Store.Query("SELECT id FROM sources WHERE removed = 0 AND failure IS NOT NULL AND failed_signal IS NULL ORDER BY id", r => r.GetString(0));

    /// <summary>The live documents that could not be parsed, by id: a parse failure is the one that stores the signal it failed at.</summary>
    public List<string> LiveParseFailedIds() =>
        Store.Query("SELECT id FROM sources WHERE removed = 0 AND failure IS NOT NULL AND failed_signal IS NOT NULL ORDER BY id", r => r.GetString(0));

    /// <summary>How many live sources were read as a content type this build has no format for.</summary>
    public int CountLiveWithContentTypeNotIn(IReadOnlyList<string> supported)
    {
        var (clause, args) = InList("$t", supported);
        return Store.Scalar<int>($"SELECT count(*) FROM sources WHERE removed = 0 AND content_type NOT IN ({clause})", args);
    }

    public void MarkRemoved(string id, string now) =>
        Store.Execute("UPDATE sources SET removed = 1, last_verified_at = $t WHERE id = $s", ("$t", now), ("$s", id));

    /// <summary>
    /// Writes a source as it was just read: <paramref name="version"/> is the
    /// connector's own version signal, <paramref name="signalTime"/> the time
    /// the source gives the version, <paramref name="contentHash"/> the hash of
    /// the bytes, and <paramref name="metadata"/> a JSON object of the fields
    /// stated about the document ("{}" for a file that states none).
    /// <paramref name="warnings"/> is what decoding and reading the text had to say.
    /// </summary>
    public void Upsert(string id, string connector, string? uri, string title, string version, string signalTime, string contentHash,
        string contentType, string metadata, string? status, string? warnings, string now) =>
        Store.Execute("""
            INSERT INTO sources(id, connector, uri, title, version, signal_time, content_hash, content_type, metadata,
                status, warnings, last_verified_at, removed, failure)
            VALUES ($id, $connector, $uri, $title, $version, $time, $hash, $type, $meta, $status, $warnings, $t, 0, NULL)
            ON CONFLICT(id) DO UPDATE SET connector = excluded.connector, uri = excluded.uri, title = excluded.title,
                version = excluded.version, signal_time = excluded.signal_time, content_hash = excluded.content_hash,
                content_type = excluded.content_type, metadata = excluded.metadata, status = excluded.status,
                warnings = excluded.warnings, last_verified_at = excluded.last_verified_at, removed = 0, failure = NULL,
                failed_signal = NULL
            """,
            ("$id", id), ("$connector", connector), ("$uri", uri), ("$title", title), ("$version", version), ("$time", signalTime),
            ("$hash", contentHash), ("$type", contentType), ("$meta", metadata), ("$status", status),
            ("$warnings", warnings), ("$t", now));
}
