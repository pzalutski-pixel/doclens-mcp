using LLama;

namespace DocLensMcp.Providers;

/// <summary>
/// An embedding profile run by llama.cpp. Questions and documents go through separate lanes, each with its own
/// context over the one loaded model and its own turn, so a question never waits behind a batch of documents.
/// Each input is the role's prompt and the text, cut to the profile's token limit by the model's tokenizer.
/// </summary>
internal sealed class LlamaEmbedder : IEmbedder, IDisposable
{
    private readonly LlamaRuntime _runtime;
    private readonly ModelProfile _profile;
    private readonly Lane _queries;
    private readonly Lane _documents;

    public LlamaEmbedder(LlamaRuntime runtime, ModelProfile profile)
    {
        _runtime = runtime;
        _profile = profile;
        _queries = new Lane(profile.QueryPrompt);
        _documents = new Lane(profile.DocumentPrompt);
    }

    public string Name => _profile.Name;

    public string Identity => _profile.Identity;

    public async Task<float[]?> EmbedQueryAsync(string question, CancellationToken cancellationToken) =>
        (await EmbedAsync(_queries, new[] { question }, cancellationToken))[0];

    public Task<float[]?[]> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken) =>
        EmbedAsync(_documents, texts, cancellationToken);

    public async Task<IModelTokenCounter?> TokenCounterAsync(CancellationToken cancellationToken) =>
        await _runtime.LoadAsync(_profile, cancellationToken);

    public ModelReport Report() => _runtime.Report(_profile);

    public void Dispose()
    {
        _queries.Dispose();
        _documents.Dispose();
    }

    private async Task<float[]?[]> EmbedAsync(Lane lane, IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        var vectors = new float[]?[texts.Count];
        if (texts.Count == 0)
            return vectors;
        var model = await _runtime.LoadAsync(_profile, cancellationToken);
        await lane.Turn.WaitAsync(cancellationToken);
        try
        {
            lane.Embedder ??= model.Embedder();
            for (var i = 0; i < texts.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var input = TokenWindow.Fit(lane.Prompt + texts[i], _profile.TokenLimit, model.Count);
                var embeddings = await lane.Embedder.GetEmbeddings(input, cancellationToken);
                if (embeddings.Count != 1)
                    throw new ProviderException($"{Name} gave {embeddings.Count} vectors for one text; its pooling makes one");
                if (embeddings[0].Length != _profile.Dimensions)
                    throw new ProviderException($"{Name} gave {embeddings[0].Length} dimensions; its profile has {_profile.Dimensions}");
                vectors[i] = UnitVector.Of(embeddings[0]);
            }
            return vectors;
        }
        finally
        {
            lane.Turn.Release();
        }
    }

    /// <summary>One role's way to the model: its prompt, its turn, and its embedder, made on first use.</summary>
    private sealed class Lane : IDisposable
    {
        public Lane(string prompt)
        {
            Prompt = prompt;
        }

        public string Prompt { get; }

        public SemaphoreSlim Turn { get; } = new(1, 1);

        public LLamaEmbedder? Embedder { get; set; }

        public void Dispose()
        {
            Embedder?.Dispose();
            Turn.Dispose();
        }
    }
}
