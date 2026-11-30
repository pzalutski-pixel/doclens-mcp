namespace DocLensMcp.Tests;

/// <summary>
/// An embedder whose cosines a test works out by hand, with no model and no network: a text's vector counts each of
/// <see cref="Topics"/> among its words, with one more component always 1, so no vector is zero, as a unit vector. A
/// question about "apple" is (1, 0, 0, 1)/√2, so a piece of "apple apple apple" is nearer it than one of "apple river".
/// It counts the questions it is asked, can fail them, and holds each batch of documents at <see cref="Gate"/> when set.
/// </summary>
internal sealed class TopicEmbedder : IEmbedder
{
    public static readonly string[] Topics = { "apple", "river", "stone" };

    private int _questions;

    public string Name => "topic-embedder";

    public string Identity => "70p1c70p1c000001";

    /// <summary>When set, each batch of documents waits here, or until its token is cancelled.</summary>
    public SemaphoreSlim? Gate { get; init; }

    /// <summary>When set, every question fails as a model's request does.</summary>
    public bool FailQuestions { get; init; }

    /// <summary>How many questions it has been asked.</summary>
    public int Questions => Volatile.Read(ref _questions);

    public Task<float[]?> EmbedQueryAsync(string question, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _questions);
        return FailQuestions
            ? Task.FromException<float[]?>(new ProviderException("the fake model refused the question"))
            : Task.FromResult<float[]?>(Embed(question));
    }

    public async Task<float[]?[]> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        if (Gate != null)
            await Gate.WaitAsync(cancellationToken);
        return texts.Select(t => (float[]?)Embed(t)).ToArray();
    }

    public Task<IModelTokenCounter?> TokenCounterAsync(CancellationToken cancellationToken) => Task.FromResult<IModelTokenCounter?>(null);

    public ModelReport Report() => new("local", Name, Identity, Topics.Length + 1, ModelStates.Loaded, null, null, null, null);

    /// <summary>The unit vector of the counts of each topic word in <paramref name="text"/>, and a last component of 1.</summary>
    public static float[] Embed(string text)
    {
        var words = text.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var v = Topics.Select(topic => (float)words.Count(w => w.Trim('.', ',') == topic)).Append(1f).ToArray();
        var norm = (float)Math.Sqrt(v.Sum(x => x * x));
        return v.Select(x => x / norm).ToArray();
    }

    /// <summary>A provider set holding <paramref name="embedder"/>, and <paramref name="reranker"/> or none.</summary>
    public static ProviderSet Providers(IEmbedder? embedder, IReranker? reranker = null) =>
        new(embedder, embedder == null ? ProviderSet.Off("off", null, "DOCLENS_EMBEDDINGS is off") : null,
            reranker, reranker == null ? ProviderSet.Off("off", null, "DOCLENS_RERANK is off") : null, Array.Empty<IDisposable>());
}

/// <summary>
/// A cross-encoder for tests: it scores each passage by <see cref="Score"/>, records the passages of every scoring, and
/// can fail, or wait at <see cref="Gate"/> until its token is cancelled, saying so at <see cref="Started"/>.
/// </summary>
internal sealed class FakeReranker : IReranker
{
    private readonly object _gate = new();
    private readonly List<IReadOnlyList<string>> _calls = new();

    public string Name => "fake-reranker";

    /// <summary>How each passage scores, given its place among the passages and its text.</summary>
    public Func<int, string, float> Score { get; init; } = (place, _) => place;

    /// <summary>When set, every scoring waits here, or until its token is cancelled.</summary>
    public SemaphoreSlim? Gate { get; init; }

    /// <summary>When set, every scoring fails as a model's does.</summary>
    public bool Fail { get; init; }

    /// <summary>Completes when a scoring has begun.</summary>
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The passages of every scoring, in order.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Calls
    {
        get
        {
            lock (_gate)
                return _calls.ToList();
        }
    }

    public async Task<float[]> ScoreAsync(string question, IReadOnlyList<string> passages, CancellationToken cancellationToken)
    {
        lock (_gate)
            _calls.Add(passages.ToList());
        Started.TrySetResult();
        if (Gate != null)
            await Gate.WaitAsync(cancellationToken);
        if (Fail)
            throw new ProviderException("the fake reranker refused the pairs");
        return passages.Select((p, i) => Score(i, p)).ToArray();
    }

    public ModelReport Report() => new("local", Name, null, 1, ModelStates.Loaded, null, null, null, null);
}
