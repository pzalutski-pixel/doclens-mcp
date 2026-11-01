namespace DocLensMcp.Providers;

/// <summary>
/// The model providers the configuration names and, for each that is off, the report that says why. A provider is
/// on only when configured; one that is off is a reason in an answer, never an exception. The set owns what it was
/// given to close: the providers, the loaded models, the model store, the HTTP client.
/// </summary>
internal sealed class ProviderSet : IDisposable
{
    private readonly ModelReport? _embedderOff;
    private readonly ModelReport? _rerankerOff;
    private readonly IReadOnlyList<IDisposable> _owned;

    /// <summary>
    /// Each provider, or the report of why it is off, and never both; <paramref name="owned"/> is closed with the
    /// set, in order.
    /// </summary>
    public ProviderSet(IEmbedder? embedder, ModelReport? embedderOff, IReranker? reranker, ModelReport? rerankerOff,
        IReadOnlyList<IDisposable> owned)
    {
        if ((embedder == null) == (embedderOff == null) || (reranker == null) == (rerankerOff == null))
            throw new ArgumentException("each provider is either given or reported off, not both and not neither");
        Embedder = embedder;
        Reranker = reranker;
        _embedderOff = embedderOff;
        _rerankerOff = rerankerOff;
        _owned = owned;
    }

    public IEmbedder? Embedder { get; }

    public IReranker? Reranker { get; }

    // The constructor holds that a provider which is null has its off report.
    public ModelReport EmbeddingReport() => Embedder?.Report() ?? _embedderOff!;

    public ModelReport RerankerReport() => Reranker?.Report() ?? _rerankerOff!;

    /// <summary>What health_check says of a model that is off: its mode, the model it would be, and why.</summary>
    public static ModelReport Off(string mode, string? model, string problem) =>
        new(mode, model, null, null, ModelStates.Off, null, null, null, problem);

    public void Dispose()
    {
        foreach (var owned in _owned)
            owned.Dispose();
    }

    /// <summary>
    /// The embedder DOCLENS_EMBEDDINGS names, or the report of why there is none: a local profile run by
    /// <paramref name="runtime"/>, or an OpenAI-compatible endpoint asked through <paramref name="http"/> within
    /// DOCLENS_TIMEOUT_SECONDS on <paramref name="time"/>. An endpoint doclens refuses, such as plain http off this
    /// machine, leaves the embedder off with the reason it gave.
    /// </summary>
    public static (IEmbedder? Embedder, ModelReport? Off) Embedding(DocLensConfig config, LlamaRuntime runtime, HttpClient http,
        TimeProvider time, ILog log) =>
        config.Embeddings switch
        {
            EmbeddingsMode.Local => (new LlamaEmbedder(runtime, config.EmbedProfile), null),
            EmbeddingsMode.Endpoint => Endpoint(config, http, time, log),
            _ => (null, Off("off", null, "DOCLENS_EMBEDDINGS is off"))
        };

    /// <summary>The reranker DOCLENS_RERANK names, run by <paramref name="runtime"/>, or the report of why there is none.</summary>
    public static (IReranker? Reranker, ModelReport? Off) Reranking(DocLensConfig config, LlamaRuntime runtime) =>
        config.Rerank == RerankMode.Local
            ? (new LlamaReranker(runtime, config.RerankProfile), null)
            : (null, Off("off", null, "DOCLENS_RERANK is off"));

    private static (IEmbedder? Embedder, ModelReport? Off) Endpoint(DocLensConfig config, HttpClient http, TimeProvider time, ILog log)
    {
        if (string.IsNullOrEmpty(config.EmbedEndpoint) || string.IsNullOrEmpty(config.EmbedModel))
            return Refused("DOCLENS_EMBEDDINGS=endpoint requires DOCLENS_EMBED_ENDPOINT and DOCLENS_EMBED_MODEL");
        try
        {
            var bound = new RequestBound(TimeSpan.FromSeconds(config.TimeoutSeconds), "DOCLENS_TIMEOUT_SECONDS", time);
            return (new OpenAiCompatibleEmbedder(config.EmbedEndpoint, config.EmbedModel, config.EmbedApiKey, bound, http, log), null);
        }
        catch (ArgumentException ex)
        {
            return Refused(ex.Message);
        }

        // A configured endpoint that cannot run is said once at start, as a setting that did not parse is.
        (IEmbedder?, ModelReport?) Refused(string problem)
        {
            log.Warn("embeddings: " + problem);
            return (null, Off("endpoint", config.EmbedModel, problem));
        }
    }
}
