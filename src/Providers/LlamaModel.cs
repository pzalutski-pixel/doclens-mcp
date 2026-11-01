using System.Text;
using LLama;
using LLama.Common;
using LLama.Native;

namespace DocLensMcp.Providers;

/// <summary>
/// One model file loaded into llama.cpp: its weights, held once for every context made over them, the parameters
/// each context is made with, and the tokenizer the file carries. A context reads at most the profile's token
/// limit at once, as one batch, on the CPU with the configured number of threads.
/// </summary>
internal sealed class LlamaModel : IModelTokenCounter, IDisposable
{
    private readonly LLamaWeights _weights;
    private readonly ModelParams _parameters;

    private LlamaModel(ModelProfile profile, LLamaWeights weights, ModelParams parameters)
    {
        Profile = profile;
        _weights = weights;
        _parameters = parameters;
    }

    public ModelProfile Profile { get; }

    public int TokenLimit => Profile.TokenLimit;

    /// <summary>Loads the file at <paramref name="path"/>, which the caller has checked against the profile's SHA-256.</summary>
    public static async Task<LlamaModel> LoadAsync(ModelProfile profile, string path, int threads, CancellationToken cancellationToken)
    {
        var window = (uint)profile.TokenLimit;
        var parameters = new ModelParams(path)
        {
            ContextSize = window,
            // An encoder reads its whole input in one batch, so both batch sizes are the window.
            BatchSize = window,
            UBatchSize = window,
            Embeddings = true,
            PoolingType = PoolingOf(profile.Pooling),
            Threads = threads,
            BatchThreads = threads,
            GpuLayerCount = 0
        };
        var weights = await LLamaWeights.LoadFromFileAsync(parameters, cancellationToken);
        return new LlamaModel(profile, weights, parameters);
    }

    /// <summary>
    /// The tokens the embedder feeds the model for <paramref name="text"/>: the file's tokenizer, with the special
    /// tokens it adds around an input and special-token text read as those tokens, as <see cref="LLamaEmbedder"/> reads it.
    /// </summary>
    public int Count(ReadOnlySpan<char> text) => Count(text.ToString());

    public int Count(string text) => _weights.Tokenize(text, true, true, Encoding.UTF8).Length;

    /// <summary>The tokens <see cref="LLamaReranker"/> feeds the model for one side of a pair: special-token text read as text.</summary>
    public int CountPlain(string text) => _weights.Tokenize(text, true, false, Encoding.UTF8).Length;

    /// <summary>An embedder over these weights; each makes its own context for every input, so two never share one.</summary>
    public LLamaEmbedder Embedder() => new(_weights, _parameters);

    /// <summary>A reranker over these weights, with a context of its own.</summary>
    public LLamaReranker Reranker() => new(_weights, _parameters);

    public void Dispose() => _weights.Dispose();

    private static LLamaPoolingType PoolingOf(ModelPooling pooling) => pooling switch
    {
        ModelPooling.Mean => LLamaPoolingType.Mean,
        ModelPooling.Cls => LLamaPoolingType.CLS,
        ModelPooling.Last => LLamaPoolingType.Last,
        _ => LLamaPoolingType.Rank
    };
}
