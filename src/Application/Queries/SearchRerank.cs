using DocLensMcp.Ingestion;
using DocLensMcp.Providers;
using static System.FormattableString;

namespace DocLensMcp.Application.Queries;

/// <summary>A merged ranking after the rerank step, and why the step left it in the merged order, or null.</summary>
internal sealed record RerankOutcome(List<Fused<UnitHit>> Ranked, string? Problem);

/// <summary>
/// The rerank step of a search, run when DOCLENS_RERANK names a reranker: the cross-encoder reads the question with each of
/// the first <see cref="Candidates"/> merged pieces, its heading path, the header row of the table it goes on with and its
/// text, each pair cut to the model's token limit, and those pieces are put in the order of its scores, the higher first,
/// ties in the merged order; the pieces after them keep their places. It runs within <see cref="TimeBox"/> on the one
/// clock; when that runs out or the model fails, the merged order stands and the problem says so. It only reads.
/// </summary>
internal sealed class SearchRerank
{
    /// <summary>The most merged pieces the reranker reads.</summary>
    public const int Candidates = 30;

    /// <summary>How every problem the step states begins.</summary>
    public const string ProblemPrefix = "reranking ";

    /// <summary>How long the reranker has to score the candidates of one search.</summary>
    public static readonly TimeSpan TimeBox = TimeSpan.FromSeconds(1.5);

    private readonly ICorpusContextProvider _corpus;
    private readonly ProviderSet _providers;
    private readonly TimeProvider _time;

    public SearchRerank(ICorpusContextProvider corpus, ProviderSet providers, TimeProvider time)
    {
        _corpus = corpus;
        _providers = providers;
        _time = time;
    }

    /// <summary>
    /// <paramref name="merged"/> with its first <see cref="Candidates"/> pieces in the reranker's order for
    /// <paramref name="question"/>; as it is when no reranker is on or it holds fewer than two pieces.
    /// </summary>
    public async Task<RerankOutcome> OrderAsync(string question, List<Fused<UnitHit>> merged, CancellationToken cancellationToken)
    {
        if (_providers.Reranker is not { } reranker || merged.Count < 2)
            return new RerankOutcome(merged, null);
        var head = merged.Take(Candidates).ToList();
        var texts = _corpus.Require().Units.Texts(head.Select(h => h.Item.Id).ToList());
        var passages = head.Select(h => EmbeddedText.Of("", h.Item.HeadingPath, h.Item.TableHeader, texts.GetValueOrDefault(h.Item.Id, ""))).ToList();
        float[] scores;
        using (var box = new CancellationTokenSource(TimeBox, _time))
        using (var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, box.Token))
        {
            try
            {
                // The wait ends with the time box even when the model does not stop at once.
                scores = await reranker.ScoreAsync(question, passages, bounded.Token).WaitAsync(bounded.Token);
            }
            catch (OperationCanceledException) when (box.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                return Kept(Invariant($"ran out of its {TimeBox.TotalSeconds} seconds"));
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                return Kept($"failed ({ex.GetType().Name}: {LogText.Clip(ex.Message)})");
            }
        }
        if (scores.Length != head.Count)
            return Kept(Invariant($"failed ({reranker.Name} gave {scores.Length} scores for {head.Count} pieces)"));
        var reordered = head.Select((fused, rank) => (Fused: fused, Score: scores[rank], Rank: rank))
            .OrderByDescending(s => s.Score).ThenBy(s => s.Rank).Select(s => s.Fused);
        return new RerankOutcome(reordered.Concat(merged.Skip(head.Count)).ToList(), null);

        RerankOutcome Kept(string why) =>
            new(merged, $"{ProblemPrefix}{why}, so the pieces are in the order the merged lists gave them");
    }
}
