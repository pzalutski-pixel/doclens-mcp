using DocLensMcp.Providers;

namespace DocLensMcp.Application.Queries;

/// <summary>
/// The models a search runs with, as the eval sees them before it measures a configuration: the report of each, read
/// from what is already known without loading or downloading anything, and the reranker loaded by scoring one pair,
/// outside any search and its time box.
/// </summary>
internal sealed class SearchModels
{
    private readonly ProviderSet _providers;

    public SearchModels(ProviderSet providers)
    {
        _providers = providers;
    }

    /// <summary>Where the embedding model stands, or why there is none.</summary>
    public ModelReport Embedding() => _providers.EmbeddingReport();

    /// <summary>Where the reranker stands, or why there is none.</summary>
    public ModelReport Reranker() => _providers.RerankerReport();

    /// <summary>Loads the reranker, when one is on, by scoring one pair; a model that cannot run throws as a search would see it.</summary>
    public async Task LoadRerankerAsync(CancellationToken cancellationToken)
    {
        if (_providers.Reranker is { } reranker)
            await reranker.ScoreAsync("doclens", new[] { "doclens" }, cancellationToken);
    }
}
