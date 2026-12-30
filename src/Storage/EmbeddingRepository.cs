namespace DocLensMcp.Storage;

/// <summary>
/// What the embedding worker reads of the <c>units</c> table, and the <c>embedding_leases</c> it takes. A lease says one
/// doclens process is embedding a text for one model profile until its expiry, so two processes on one index never
/// embed the same text; a lease past its expiry is anyone's to take over. Every lease is taken and given back inside
/// the caller's immediate transaction, so reading who holds a text and taking it is one step for every process.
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

    /// <summary>The texts another holder is embedding for <paramref name="profile"/> under a lease not yet expired at <paramref name="now"/>.</summary>
    public HashSet<string> LeasedByOthers(string profile, string holder, string now) =>
        Store.Query("SELECT key FROM embedding_leases WHERE profile = $p AND holder != $h AND expires_at > $now",
            r => r.GetString(0), ("$p", profile), ("$h", holder), ("$now", now)).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Takes the lease on <paramref name="key"/> for <paramref name="holder"/> until <paramref name="until"/>, over any
    /// lease it had; the caller has read, in the same transaction, that no other holder's lease on it is live.
    /// </summary>
    public void Lease(string profile, string key, string holder, string until) =>
        Store.Execute("""
            INSERT INTO embedding_leases(profile, key, holder, expires_at) VALUES ($p, $k, $h, $until)
            ON CONFLICT(profile, key) DO UPDATE SET holder = excluded.holder, expires_at = excluded.expires_at
            """, ("$p", profile), ("$k", key), ("$h", holder), ("$until", until));

    /// <summary>Gives back the lease <paramref name="holder"/> has on <paramref name="key"/>, if it still has it.</summary>
    public void Release(string profile, string key, string holder) =>
        Store.Execute("DELETE FROM embedding_leases WHERE profile = $p AND key = $k AND holder = $h",
            ("$p", profile), ("$k", key), ("$h", holder));

    /// <summary>Deletes every lease expired at <paramref name="now"/>, whoever held it.</summary>
    public int DeleteExpiredLeases(string now) =>
        Store.Execute("DELETE FROM embedding_leases WHERE expires_at <= $now", ("$now", now));
}
