namespace DocLensMcp.Tests;

/// <summary>
/// A deterministic embedder for tests, with no model and no network: a text's vector is its words hashed with FNV-1a
/// (never <c>string.GetHashCode</c>, which differs per process) into a few dimensions, as a unit vector. It records every
/// text it is given and every batch, and a test can hold each batch at <see cref="Gate"/> until it lets it go, fail the
/// next batches, give a token counter, fail to load, or have its file not on disk yet.
/// </summary>
internal sealed class FakeEmbedder : IEmbedder
{
    public const int Dimensions = 8;

    /// <summary>What the report says while the model's file is not on disk, as the store says it of a file not downloaded.</summary>
    public const string NotDownloaded = "fake-embedder.gguf is not downloaded yet; `doclens models` or `npx -y doclens-mcp models` downloads it";

    private readonly object _gate = new();
    private readonly List<string> _texts = new();
    private readonly List<int> _batches = new();
    private readonly IModelTokenCounter? _counter;
    private readonly Exception? _loadFailure;
    private int _failNext;
    private int _cancellations;
    private int _loads;
    private volatile bool _onDisk = true;

    public FakeEmbedder(string identity = "f00df00df00d0001", IModelTokenCounter? counter = null, Exception? loadFailure = null)
    {
        Identity = identity;
        _counter = counter;
        _loadFailure = loadFailure;
    }

    public string Name => "fake-embedder";

    public string Identity { get; }

    /// <summary>When set, each batch waits here, or until its token is cancelled, before it is embedded.</summary>
    public SemaphoreSlim? Gate { get; init; }

    /// <summary>Whether the model's file is on disk whole; while it is not, the report says it is missing and nothing loads.</summary>
    public bool OnDisk
    {
        get => _onDisk;
        set => _onDisk = value;
    }

    /// <summary>How many times the model was asked for its token counter, which is when a real one is checked and loaded.</summary>
    public int Loads => Volatile.Read(ref _loads);

    /// <summary>How many batches waiting at the gate were cancelled.</summary>
    public int Cancellations => Volatile.Read(ref _cancellations);

    /// <summary>Every text embedded so far, in order.</summary>
    public IReadOnlyList<string> Texts
    {
        get
        {
            lock (_gate)
                return _texts.ToList();
        }
    }

    /// <summary>How many batches have begun, whether they were embedded, failed or are held at the gate.</summary>
    public int Batches
    {
        get
        {
            lock (_gate)
                return _batches.Count;
        }
    }

    /// <summary>The size of each batch begun, in order.</summary>
    public IReadOnlyList<int> BatchSizes
    {
        get
        {
            lock (_gate)
                return _batches.ToList();
        }
    }

    /// <summary>Makes the next <paramref name="batches"/> batches fail as a model's request does.</summary>
    public void FailNext(int batches) => Interlocked.Exchange(ref _failNext, batches);

    public Task<float[]?> EmbedQueryAsync(string question, CancellationToken cancellationToken) => Task.FromResult<float[]?>(Embed(question));

    public async Task<float[]?[]> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        lock (_gate)
            _batches.Add(texts.Count);
        if (Gate != null)
        {
            try
            {
                await Gate.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref _cancellations);
                throw;
            }
        }
        if (Interlocked.Decrement(ref _failNext) >= 0)
            throw new ProviderException("the fake model refused the batch");
        Interlocked.Exchange(ref _failNext, 0);
        lock (_gate)
            _texts.AddRange(texts);
        return texts.Select(t => (float[]?)Embed(t)).ToArray();
    }

    public Task<IModelTokenCounter?> TokenCounterAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _loads);
        if (!OnDisk)
            return Task.FromException<IModelTokenCounter?>(new ModelUnavailableException(NotDownloaded));
        return _loadFailure != null ? Task.FromException<IModelTokenCounter?>(_loadFailure) : Task.FromResult(_counter);
    }

    /// <summary>
    /// Where the model stands: missing while not on disk; a model that fails to load is present until it is first tried,
    /// as a file at its own size is until it is checked, and failed after; any other is loaded.
    /// </summary>
    public ModelReport Report() =>
        !OnDisk ? new ModelReport("local", Name, Identity, Dimensions, ModelStates.Missing, null, 0, null, NotDownloaded)
        : _loadFailure == null ? new ModelReport("local", Name, Identity, Dimensions, ModelStates.Loaded, null, null, null, null)
        : Loads == 0 ? new ModelReport("local", Name, Identity, Dimensions, ModelStates.Present, null, null, null, null)
        : new ModelReport("local", Name, Identity, Dimensions, ModelStates.Failed, null, null, null, _loadFailure.Message);

    /// <summary>The text's vector: the first component is always set, so no vector is zero, and each word adds one, up or down, to the component its hash picks.</summary>
    public static float[] Embed(string text)
    {
        var v = new float[Dimensions];
        v[0] = 1;
        foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var hash = 2166136261u;
            foreach (var c in word.ToLowerInvariant())
                hash = (hash ^ c) * 16777619u;
            v[hash % Dimensions] += (hash & 1) == 0 ? 1f : -1f;
        }
        var norm = (float)Math.Sqrt(v.Sum(x => x * x));
        return v.Select(x => x / norm).ToArray();
    }

    /// <summary>Tools over <paramref name="config"/> whose only model is <paramref name="embedder"/>.</summary>
    public static TestTools Tools(DocLensConfig config, FakeEmbedder embedder, TimeProvider? time = null, ILog? log = null) =>
        new(Composition.ForTests(config, time: time ?? TestCorpus.FixedTime, log: log, providers: Providers(embedder)));

    /// <summary>A provider set holding <paramref name="embedder"/> and no reranker.</summary>
    public static ProviderSet Providers(IEmbedder embedder) =>
        new(embedder, null, null, ProviderSet.Off("off", null, "DOCLENS_RERANK is off"), Array.Empty<IDisposable>());
}

/// <summary>
/// A model's own token count for tests: one token a word and the two special tokens a model adds, in a window of 64, so
/// pieces cut by it are cut otherwise than by the approximate count.
/// </summary>
internal sealed class WordTokenCounter : IModelTokenCounter
{
    public int TokenLimit => 64;

    public int Count(ReadOnlySpan<char> text) => text.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length + 2;
}
