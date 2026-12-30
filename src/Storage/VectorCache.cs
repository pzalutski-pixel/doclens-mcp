using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using static DocLensMcp.Storage.VectorCacheStore;

namespace DocLensMcp.Storage;

/// <summary>
/// What <see cref="VectorCache.Claim"/> found and leased: the vectors kept already, the texts now this holder's to embed, and
/// how many are another's.
/// </summary>
internal sealed record Claimed(IReadOnlyDictionary<string, float[]> Found, IReadOnlyList<string> Leased, int Elsewhere);

/// <summary>
/// The vectors one model profile made for one corpus, kept apart from every index: one file (<see cref="VectorCacheStore"/>)
/// beside the corpus's indexes in its folder of the data directory, holding each vector as float32 bytes under the profile's
/// identity and the hash of the text it was made from. Whatever index asks, one built again or that of a server that lists
/// other files, finds its vectors here, and only a text no vector was kept for is embedded. The leases are here for the same
/// reason: a lease says one server is embedding a text until its expiry, past which the text is anyone's, so no two servers
/// of the corpus embed one text. Every vector records when it was last used, for <see cref="Prune"/>, and the file when it
/// was last pruned. A cache that cannot be read or written holds nothing for that use, and never fails a load or a call.
/// </summary>
internal sealed class VectorCache : IDisposable
{
    private readonly string _profile;
    private readonly VectorCacheStore _file;

    /// <summary>The cache at <paramref name="filePath"/> of the profile whose identity is <paramref name="profile"/>.</summary>
    public VectorCache(string filePath, string profile, Action<string> report)
    {
        _profile = profile;
        _file = new VectorCacheStore(filePath, profile, report);
    }

    /// <summary>
    /// The vectors kept for these text keys, by key; each one found is marked used at <paramref name="now"/> by the
    /// statement that reads it.
    /// </summary>
    public Dictionary<string, float[]> Use(IReadOnlyCollection<string> keys, string now) =>
        _file.Use("could not be read", new Dictionary<string, float[]>(StringComparer.Ordinal), connection =>
        {
            var found = new Dictionary<string, float[]>(StringComparer.Ordinal);
            using var tx = connection.BeginTransaction(deferred: false);
            using var touch = Command(connection, tx, Touch);
            foreach (var key in keys)
            {
                if (Vector(touch, key, now) is { } vector)
                    found[key] = vector;
            }
            tx.Commit();
            return found;
        });

    /// <summary>Marks a text's vector used and reads it, in one statement.</summary>
    private const string Touch = "UPDATE vectors SET used_at = $now WHERE profile = $p AND key = $k RETURNING vector";

    private float[]? Vector(SqliteCommand touch, string key, string now)
    {
        Bind(touch, ("$now", now), ("$p", _profile), ("$k", key));
        return touch.ExecuteScalar() is byte[] { Length: > 0 } blob && blob.Length % sizeof(float) == 0
            ? MemoryMarshal.Cast<byte, float>(blob).ToArray()
            : null;
    }

    /// <summary>Keeps each vector under its text's key, used at <paramref name="now"/>.</summary>
    public void Keep(IReadOnlyCollection<(string Key, float[] Vector)> vectors, string now) =>
        _file.Use("could not keep these vectors; they are made again when the index is", 0, connection =>
        {
            using var tx = connection.BeginTransaction(deferred: false);
            using var write = Command(connection, tx,
                "INSERT OR REPLACE INTO vectors(profile, key, vector, used_at) VALUES ($p, $k, $v, $now)");
            foreach (var (key, vector) in vectors)
            {
                Bind(write, ("$p", _profile), ("$k", key), ("$v", MemoryMarshal.AsBytes(vector.AsSpan()).ToArray()), ("$now", now));
                write.ExecuteNonQuery();
            }
            tx.Commit();
            return 0;
        });

    /// <summary>
    /// Marks used at <paramref name="now"/> every vector an open index still holds (<paramref name="used"/>), deletes every
    /// vector no index has used since <paramref name="unusedSince"/>, and records when the file was pruned. Returns how many
    /// vectors were deleted.
    /// </summary>
    public int Prune(IReadOnlyCollection<string> used, string now, string unusedSince) =>
        _file.Use("could not be pruned; it is kept as it is", 0, connection =>
        {
            using var tx = connection.BeginTransaction(deferred: false);
            using (var touch = Command(connection, tx, "UPDATE vectors SET used_at = $now WHERE profile = $p AND key = $k"))
            {
                foreach (var key in used)
                {
                    Bind(touch, ("$now", now), ("$p", _profile), ("$k", key));
                    touch.ExecuteNonQuery();
                }
            }
            using var delete = Command(connection, tx, "DELETE FROM vectors WHERE used_at < $since");
            Bind(delete, ("$since", unusedSince));
            var deleted = delete.ExecuteNonQuery();
            using var pruned = Command(connection, tx, "INSERT OR REPLACE INTO meta(key, value) VALUES ('pruned_at', $now)");
            Bind(pruned, ("$now", now));
            pruned.ExecuteNonQuery();
            tx.Commit();
            return deleted;
        });

    /// <summary>
    /// Leases to <paramref name="holder"/>, until <paramref name="until"/>, the next batch of the texts it still
    /// <paramref name="wanted"/>, each with the most texts a batch it is in may hold. A text whose vector another server has
    /// kept meanwhile is found instead, and one another server's lease covers is passed over; it is all one immediate
    /// transaction, so reading who has a text and taking it is one step for every server. A cache that cannot be used shares
    /// nothing, so the batch is then this server's to embed whoever else does.
    /// </summary>
    public Claimed Claim(IReadOnlyCollection<(string Key, int Most)> wanted, string holder, string now, string until) =>
        _file.Use("could not lease texts; they are embedded all the same", Unshared(wanted), connection =>
        {
            var found = new Dictionary<string, float[]>(StringComparer.Ordinal);
            var elsewhere = 0;
            using var tx = connection.BeginTransaction(deferred: false);
            using (var expired = Command(connection, tx, "DELETE FROM leases WHERE expires_at <= $now"))
            {
                Bind(expired, ("$now", now));
                expired.ExecuteNonQuery();
            }
            using var held = Command(connection, tx, "SELECT 1 FROM leases WHERE key = $k AND holder != $h");
            using var touch = Command(connection, tx, Touch);
            var batch = Batch(wanted, key =>
            {
                Bind(held, ("$k", key), ("$h", holder));
                if (held.ExecuteScalar() != null)
                {
                    elsewhere++;
                    return false;
                }
                if (Vector(touch, key, now) is not { } vector)
                    return true;
                found[key] = vector;
                return false;
            });
            using var lease = Command(connection, tx, "INSERT OR REPLACE INTO leases(key, holder, expires_at) VALUES ($k, $h, $until)");
            foreach (var key in batch)
            {
                Bind(lease, ("$k", key), ("$h", holder), ("$until", until));
                lease.ExecuteNonQuery();
            }
            tx.Commit();
            return new Claimed(found, batch, elsewhere);
        });

    /// <summary>The next batch of a server that shares nothing.</summary>
    private static Claimed Unshared(IReadOnlyCollection<(string Key, int Most)> wanted) =>
        new(new Dictionary<string, float[]>(), Batch(wanted, _ => true), 0);

    /// <summary>
    /// The first texts of <paramref name="wanted"/> that are <paramref name="free"/>, as many as each of them allows a batch
    /// to hold.
    /// </summary>
    private static List<string> Batch(IReadOnlyCollection<(string Key, int Most)> wanted, Func<string, bool> free)
    {
        var batch = new List<string>();
        var limit = int.MaxValue;
        foreach (var (key, most) in wanted)
        {
            if (batch.Count >= limit)
                break;
            if (!free(key))
                continue;
            limit = Math.Min(limit, most);
            if (batch.Count < limit)
                batch.Add(key);
        }
        return batch;
    }

    /// <summary>Gives back the leases <paramref name="holder"/> has on <paramref name="keys"/>.</summary>
    public void Release(IReadOnlyCollection<string> keys, string holder) =>
        _file.Use("could not give leases back; they lapse on their own", 0, connection =>
        {
            using var tx = connection.BeginTransaction(deferred: false);
            using var release = Command(connection, tx, "DELETE FROM leases WHERE key = $k AND holder = $h");
            foreach (var key in keys)
            {
                Bind(release, ("$k", key), ("$h", holder));
                release.ExecuteNonQuery();
            }
            tx.Commit();
            return 0;
        });

    /// <summary>Closes the file; the cache answers nothing from here on.</summary>
    public void Dispose() => _file.Dispose();
}
