using DocLensMcp.Ingestion;
using DocLensMcp.Providers;

namespace DocLensMcp.Application;

/// <summary>A model's own token count, as the cut counts the pieces it sizes.</summary>
internal sealed class ModelTokenCounter : ITokenCounter
{
    private readonly IModelTokenCounter _model;

    public ModelTokenCounter(IModelTokenCounter model)
    {
        _model = model;
    }

    public int Count(ReadOnlySpan<char> text) => _model.Count(text);
}

/// <summary>
/// What a load cuts and embeds with: the sizing of its pieces, the embedder that makes their vectors, or why none is
/// made. With embeddings off there is no embedder and no reason to state; with a model whose file is missing, fails its
/// SHA-256 or does not load, there is no embedder and the reason is the model's own. A plan made while the model's file
/// was not on disk whole names the model it waits for (<paramref name="Awaited"/>), so a later call can tell it has arrived.
/// </summary>
internal sealed record EmbeddingPlan(PieceSizing Sizing, IEmbedder? Embedder, string? Unavailable, IEmbedder? Awaited = null)
{
    /// <summary>
    /// Whether the model this plan waits for is on disk now at its own size, so a plan made again would check and load it;
    /// a file still being copied into place is not yet. It reads the model's report, which reads the file's size and never
    /// hashes or loads it, so every call can ask.
    /// </summary>
    public bool ModelArrived => Awaited?.Report().State is ModelStates.Present or ModelStates.Verified or ModelStates.Loaded;

    /// <summary>A file not on disk whole, which cannot load: missing, left part way, or still arriving.</summary>
    private static bool IsAbsent(ModelReport report) => report.State is ModelStates.Missing or ModelStates.Partial or ModelStates.Downloading;

    /// <summary>
    /// The plan for a load under <paramref name="cancellationToken"/>: a local model is loaded here, since its tokenizer
    /// sizes the pieces, within the room its document prompt from <paramref name="config"/> and each piece's title and
    /// heading path leave in its window; an endpoint, which has no tokenizer doclens can read, leaves the approximate sizing.
    /// </summary>
    public static async Task<EmbeddingPlan> ForLoadAsync(ProviderSet providers, DocLensConfig config, CancellationToken cancellationToken)
    {
        if (providers.Embedder is not { } embedder)
            return new EmbeddingPlan(PieceSizing.Approximate, null, null);
        // A file not on disk whole cannot load: its report says why, read without loading or hashing anything.
        if (embedder.Report() is var report && IsAbsent(report))
            return new EmbeddingPlan(PieceSizing.Approximate, null, report.Problem ?? $"{embedder.Name} is still being downloaded", embedder);
        IModelTokenCounter? counter;
        try
        {
            counter = await embedder.TokenCounterAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is ModelUnavailableException or ProviderException)
        {
            return new EmbeddingPlan(PieceSizing.Approximate, null, embedder.Report().Problem ?? ex.Message);
        }
        if (counter == null)
            return new EmbeddingPlan(PieceSizing.Approximate, embedder, null);
        var tag = embedder.Identity.Length > 12 ? embedder.Identity[..12] : embedder.Identity;
        var sizing = new PieceSizing(new ModelTokenCounter(counter), PieceCutter.DefaultMaxTokens, counter.TokenLimit,
            config.EmbedProfile.DocumentPrompt, $"the tokens of {embedder.Name} ({tag})");
        return new EmbeddingPlan(sizing, embedder, null);
    }
}
