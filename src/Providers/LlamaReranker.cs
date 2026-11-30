using LLama;

namespace DocLensMcp.Providers;

/// <summary>
/// A reranking profile run by llama.cpp: each passage is read with the question as one input, and the model's rank
/// output is its score, unnormalized, so a higher score is a better answer. The pair is cut to the profile's token
/// limit by the model's tokenizer: the question keeps at most half the window, and each passage what is left.
/// </summary>
internal sealed class LlamaReranker : IReranker, IDisposable
{
    private readonly LlamaRuntime _runtime;
    private readonly ModelProfile _profile;
    private readonly SemaphoreSlim _turn = new(1, 1);
    private LLamaReranker? _reranker;

    public LlamaReranker(LlamaRuntime runtime, ModelProfile profile)
    {
        _runtime = runtime;
        _profile = profile;
    }

    public string Name => _profile.Name;

    public async Task<float[]> ScoreAsync(string question, IReadOnlyList<string> passages, CancellationToken cancellationToken)
    {
        var scores = new float[passages.Count];
        if (passages.Count == 0)
            return scores;
        // A caller that stops waiting, as a search's time box does, leaves the load going, so the next one finds the model loaded.
        var model = await _runtime.LoadAsync(_profile, CancellationToken.None).WaitAsync(cancellationToken);
        await _turn.WaitAsync(cancellationToken);
        try
        {
            _reranker ??= model.Reranker();
            var (asked, room) = TokenWindow.Question(question, _profile.TokenLimit, model.CountPlain);
            for (var i = 0; i < passages.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var passage = TokenWindow.Fit(passages[i], room, model.CountPlain);
                var (score, _) = await _reranker.GetRelevanceScoreWithTokenCount(asked, passage, false, cancellationToken);
                scores[i] = score;
            }
            return scores;
        }
        finally
        {
            _turn.Release();
        }
    }

    public ModelReport Report() => _runtime.Report(_profile);

    public void Dispose()
    {
        _reranker?.Dispose();
        _turn.Dispose();
    }
}
