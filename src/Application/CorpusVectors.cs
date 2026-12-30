using DocLensMcp.Ingestion;
using DocLensMcp.Storage;

namespace DocLensMcp.Application;

/// <summary>One batch the worker took: each text's key and what it is embedded from, and what held the others up.</summary>
internal sealed record EmbeddingBatch(IReadOnlyList<(string Key, string Text)> Texts, int FoundKept, int LeasedElsewhere);

/// <summary>
/// The vectors of one open corpus for the configured profile: the in-memory <see cref="VectorIndex"/> over every live
/// piece's text that has one, the texts still waiting for one, and the profile's <see cref="VectorCache"/> they are read
/// from and kept in. Pieces sharing a text share its vector. It catches up with the index whenever the full-text index has
/// taken a write since it last looked, from any process, or was built again, so a piece added, edited or removed is added, re-queued or
/// dropped; a text embedded before, by this process or another, is read from the cache rather than embedded again. It is
/// only used under the corpus turn. With embeddings off or the model unavailable it holds nothing, and says why.
/// </summary>
internal sealed class CorpusVectors : IDisposable
{
    /// <summary>How long a running server goes between prunes of the cache, which also marks the file used.</summary>
    public static readonly TimeSpan PruneEvery = TimeSpan.FromHours(24);

    private readonly VectorCache? _cache;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, HashSet<string>> _unitsOf = new(StringComparer.Ordinal);
    private readonly HashSet<string> _waiting = new(StringComparer.Ordinal);
    private Dictionary<string, string> _keyOf = new(StringComparer.Ordinal);
    private int? _dimensions;
    private TextVersion? _version;
    private long? _pruned;
    private VectorIndex? _index;

    /// <summary>Vectors made by the profile whose identity is <paramref name="profile"/>, of <paramref name="dimensions"/> when known.</summary>
    public CorpusVectors(VectorCache cache, string profile, int? dimensions, TimeProvider time)
    {
        _cache = cache;
        Profile = profile;
        _dimensions = dimensions;
        _time = time;
    }

    /// <summary>No vectors: embeddings are off (<paramref name="unavailable"/> null) or the model cannot run, and why.</summary>
    public CorpusVectors(string? unavailable, TimeProvider time)
    {
        Unavailable = unavailable;
        _time = time;
    }

    /// <summary>Whether vectors are made for this corpus at all.</summary>
    public bool Embeds => _cache != null;

    /// <summary>Why no vector is made although embeddings are on: the model is missing, does not match or did not load.</summary>
    public string? Unavailable { get; }

    /// <summary>The identity of the profile the vectors are made by, or null when none are made.</summary>
    public string? Profile { get; }

    /// <summary>The vectors of the live texts, keyed by text key, once the first is known; null before.</summary>
    public VectorIndex? Index => _index;

    /// <summary>The live pieces whose text has a vector.</summary>
    public int EmbeddedPieces => _index == null ? 0 : _unitsOf.Where(u => _index.Contains(u.Key)).Sum(u => u.Value.Count);

    /// <summary>The live pieces waiting for a vector: every one with text when none is made because the model is unavailable.</summary>
    public int WaitingPieces(ICorpusContext corpus) =>
        Unavailable != null ? corpus.Embeddings.CountLiveWithText() : _waiting.Sum(key => _unitsOf[key].Count);

    /// <summary>How many texts wait for a vector.</summary>
    public int WaitingTexts => _waiting.Count;

    /// <summary>The live pieces holding the text <paramref name="key"/>.</summary>
    public IReadOnlyCollection<string> UnitsOf(string key) => _unitsOf.TryGetValue(key, out var units) ? units : Array.Empty<string>();

    /// <summary>
    /// Catches up with the index when its full-text index has taken a write since the last look, or its file was built
    /// again: drops the texts no live piece holds any more, and takes each new text's vector from the cache, or queues the
    /// text. Prunes the cache when due.
    /// </summary>
    public void Refresh(ICorpusContext corpus)
    {
        if (_cache == null)
            return;
        var version = corpus.Meta.TextVersion;
        if (version != _version)
        {
            var keyOf = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (id, key) in corpus.Embeddings.LiveKeys())
                keyOf[id] = key;
            foreach (var (id, key) in _keyOf)
            {
                if (!keyOf.TryGetValue(id, out var now) || now != key)
                    Detach(id, key);
            }
            var fresh = new List<string>();
            foreach (var (id, key) in keyOf)
            {
                if ((!_keyOf.TryGetValue(id, out var was) || was != key) && Attach(id, key))
                    fresh.Add(key);
            }
            _keyOf = keyOf;
            _version = version;
            foreach (var key in fresh.Except(Take(fresh)))
                _waiting.Add(key);
        }
        // The first look read every vector the index holds, which marked each one used.
        if (_pruned is not { } last)
            Prune(Array.Empty<string>());
        else if (_time.GetElapsedTime(last) >= PruneEvery)
            Prune(_unitsOf.Keys.Where(k => _index?.Contains(k) == true).ToList());
    }

    /// <summary>
    /// Takes up to <paramref name="size"/> waiting texts for <paramref name="holder"/> to embed, leasing each until
    /// <paramref name="until"/> in one immediate transaction of <paramref name="corpus"/>, and passing over those in
    /// <paramref name="skipped"/> and those another holder's live lease covers. A text another process has embedded meanwhile
    /// is read from the cache instead. A text whose key is in <paramref name="most"/> goes into a batch of at most that many.
    /// </summary>
    public EmbeddingBatch Choose(ICorpusContext corpus, int size, IReadOnlySet<string> skipped,
        IReadOnlyDictionary<string, int> most, string holder, DateTimeOffset until)
    {
        var now = Timestamps.Format(_time.GetUtcNow());
        using var tx = corpus.BeginImmediate();
        corpus.Embeddings.DeleteExpiredLeases(now);
        var elsewhere = corpus.Embeddings.LeasedByOthers(Profile!, holder, now);
        var candidates = _waiting.Where(k => !skipped.Contains(k) && !elsewhere.Contains(k)).Take(size).ToList();
        var found = Take(candidates);
        var texts = new List<(string Key, string Text)>();
        var limit = size;
        foreach (var key in candidates.Where(k => !found.Contains(k)))
        {
            limit = Math.Min(limit, most.GetValueOrDefault(key, size));
            if (texts.Count >= limit)
                break;
            if (corpus.Embeddings.Input(key) is not { } input)
                continue;
            corpus.Embeddings.Lease(Profile!, key, holder, Timestamps.Format(until));
            texts.Add((key, EmbeddedText.Of(input.Title, input.HeadingPath, input.TableHeader, input.Text)));
        }
        tx.Commit();
        return new EmbeddingBatch(texts, found.Count, _waiting.Count(elsewhere.Contains));
    }

    /// <summary>
    /// Keeps what the model made for <paramref name="batch"/> in the cache and the index, and gives its leases back. A
    /// text the model gave nothing usable for waits no longer; one no live piece holds any more is kept in the cache alone.
    /// </summary>
    public void Store(ICorpusContext corpus, EmbeddingBatch batch, IReadOnlyList<float[]?> made,
        string holder)
    {
        var kept = new List<(string Key, float[] Vector)>();
        for (var i = 0; i < batch.Texts.Count; i++)
        {
            var key = batch.Texts[i].Key;
            _waiting.Remove(key);
            if (made[i] is { } vector && (_dimensions ??= vector.Length) == vector.Length)
            {
                kept.Add((key, vector));
                if (_unitsOf.ContainsKey(key))
                    Hold(key, vector);
            }
        }
        _cache!.Keep(kept, Timestamps.Format(_time.GetUtcNow()));
        Release(corpus, batch, holder);
    }

    /// <summary>Gives back the leases on <paramref name="batch"/>, whose texts stay waiting.</summary>
    public void Release(ICorpusContext corpus, EmbeddingBatch batch, string holder)
    {
        using var tx = corpus.BeginImmediate();
        foreach (var (key, _) in batch.Texts)
            corpus.Embeddings.Release(Profile!, key, holder);
        tx.Commit();
    }

    public void Dispose() => _cache?.Dispose();

    /// <summary>The vectors the cache keeps for <paramref name="keys"/>, each held in the index; returns the keys found.</summary>
    private HashSet<string> Take(IReadOnlyCollection<string> keys)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        if (keys.Count == 0)
            return found;
        foreach (var (key, vector) in _cache!.Use(keys, Timestamps.Format(_time.GetUtcNow())))
        {
            if ((_dimensions ??= vector.Length) != vector.Length)
                continue;
            Hold(key, vector);
            _waiting.Remove(key);
            found.Add(key);
        }
        return found;
    }

    private void Hold(string key, float[] vector)
    {
        _index ??= new VectorIndex(vector.Length);
        _index.Upsert(key, vector);
    }

    /// <summary>Adds a live piece to its text; returns whether no other live piece held the text.</summary>
    private bool Attach(string id, string key)
    {
        if (_unitsOf.TryGetValue(key, out var units))
        {
            units.Add(id);
            return false;
        }
        _unitsOf[key] = new HashSet<string>(StringComparer.Ordinal) { id };
        return true;
    }

    /// <summary>Takes a piece from its text, and the text and its vector out of the index once no live piece holds it.</summary>
    private void Detach(string id, string key)
    {
        if (!_unitsOf.TryGetValue(key, out var units) || !units.Remove(id) || units.Count > 0)
            return;
        _unitsOf.Remove(key);
        _waiting.Remove(key);
        _index?.Remove(key);
    }

    /// <summary>Marks <paramref name="used"/> used, and deletes from the cache every vector no index has used for 14 days.</summary>
    private void Prune(IReadOnlyCollection<string> used)
    {
        _pruned = _time.GetTimestamp();
        var at = _time.GetUtcNow();
        _cache!.Prune(used, Timestamps.Format(at), Timestamps.Format(at - CorpusFolderSweep.Unused));
    }
}
