using DocLensMcp.Providers;

namespace DocLensMcp.Application.Queries;

/// <summary>The pieces one ranked list found, best first, and why it found fewer than it could, or null.</summary>
internal sealed record ListOutcome(IReadOnlyList<UnitHit> Hits, string? Problem);

/// <summary>
/// The vector list of a search: the question embedded behind the model's query prompt, on the embedder's lane for
/// questions, so it never waits behind a batch of documents, and compared by exact cosine with the vector of every live
/// piece's text. The nearest texts come first, each text's pieces in document order, up to <see cref="Depth"/> pieces.
/// A piece whose text has no vector yet is not in it. With the model unavailable or no vector made yet the list is
/// empty, and the answer's reasons already say why. With no embedder, because embeddings are off or the endpoint
/// configured for them cannot be used, and with a question the model cannot embed, it is empty with the problem for
/// the answer to state. It only reads.
/// </summary>
internal sealed class VectorList
{
    /// <summary>How many pieces the vector list ranks.</summary>
    public const int Depth = 50;

    /// <summary>How every problem the list states begins.</summary>
    public const string ProblemPrefix = "no piece was found by meaning: ";

    private readonly ICorpusContextProvider _corpus;
    private readonly ProviderSet _providers;

    public VectorList(ICorpusContextProvider corpus, ProviderSet providers)
    {
        _corpus = corpus;
        _providers = providers;
    }

    /// <summary>The pieces nearest <paramref name="question"/>, nearest first, each with its cosine as its score.</summary>
    public async Task<ListOutcome> RankAsync(string question, CancellationToken cancellationToken)
    {
        var none = Array.Empty<UnitHit>();
        if (_providers.Embedder is not { } embedder)
            return new ListOutcome(none, $"{ProblemPrefix}{_providers.EmbeddingReport().Problem}");
        if (_corpus.Current is not { Vectors: { Embeds: true, Index: { Count: > 0 } index } vectors } corpus)
            return new ListOutcome(none, null);
        float[]? asked;
        try
        {
            asked = await embedder.EmbedQueryAsync(question, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return new ListOutcome(none,
                $"{ProblemPrefix}the question could not be embedded ({ex.GetType().Name}: {LogText.Clip(ex.Message)})");
        }
        if (asked == null || asked.Length != index.Dimensions)
            return new ListOutcome(none, $"{ProblemPrefix}{embedder.Name} gave no usable vector for the question");

        var nearest = index.Search(asked, Depth);
        var ids = nearest.SelectMany(n => vectors.UnitsOf(n.Id)).ToList();
        var rows = corpus.Units.LiveHits(ids);
        // The rows come in document order, which orders the pieces sharing one text.
        var place = rows.Select((row, i) => (row.Id, i)).ToDictionary(p => p.Id, p => p.i, StringComparer.Ordinal);
        var hits = new List<UnitHit>();
        foreach (var (key, score) in nearest)
        {
            var pieces = vectors.UnitsOf(key).Where(place.ContainsKey).OrderBy(id => place[id]);
            hits.AddRange(pieces.Select(id => rows[place[id]] with { Score = score }));
            if (hits.Count >= Depth)
                break;
        }
        return new ListOutcome(hits.Take(Depth).ToList(), null);
    }
}
