using FluentAssertions;

namespace DocLensMcp.Tests;

// Each metric over a ranked list of ids, against values worked out by hand. An id listed twice gains once.
public sealed class RankingMetricsTests
{
    private static readonly HashSet<string> _relevant = new(StringComparer.Ordinal) { "a", "b", "c" };

    [Fact]
    public void Recall_IsTheShareOfRelevantIdsInTheFirstPlaces()
    {
        var ranked = new[] { "x", "a", "y", "b" };

        RankingMetrics.Recall(ranked, _relevant, ranked.Length).Should().BeApproximately(2.0 / 3, 1e-12);
        RankingMetrics.Recall(ranked, _relevant, 2).Should().BeApproximately(1.0 / 3, 1e-12);
        RankingMetrics.Recall(ranked, _relevant, 1).Should().Be(0);
        RankingMetrics.Recall(new[] { "a", "a", "a" }, _relevant, 3).Should().BeApproximately(1.0 / 3, 1e-12, "a repeat finds nothing new");
    }

    [Fact]
    public void ReciprocalRank_IsOneOverThePlaceOfTheFirstHit()
    {
        RankingMetrics.ReciprocalRank(new[] { "x", "y", "b", "a" }, _relevant).Should().BeApproximately(1.0 / 3, 1e-12);
        RankingMetrics.ReciprocalRank(new[] { "c" }, _relevant).Should().Be(1);
        RankingMetrics.ReciprocalRank(new[] { "x", "y" }, _relevant).Should().Be(0);
        RankingMetrics.ReciprocalRank(Array.Empty<string>(), _relevant).Should().Be(0);
    }

    [Fact]
    public void Ndcg_DividesTheGainByTheBestListsGain()
    {
        var relevant = new HashSet<string>(StringComparer.Ordinal) { "a", "b" };

        // Hits at places 2 and 4: (1/log2 3 + 1/log2 5) / (1 + 1/log2 3) = (0.63093 + 0.43068) / 1.63093.
        RankingMetrics.Ndcg(new[] { "x", "a", "y", "b" }, relevant, 10).Should().BeApproximately(0.650920, 1e-6);
        RankingMetrics.Ndcg(new[] { "b", "a", "x" }, relevant, 10).Should().Be(1);
        // One of two relevant ids, first: 1 / 1.63093.
        RankingMetrics.Ndcg(new[] { "a" }, relevant, 10).Should().BeApproximately(0.613147, 1e-6);
        RankingMetrics.Ndcg(new[] { "a", "a" }, relevant, 10).Should().BeApproximately(0.613147, 1e-6, "a repeat gains nothing");
        // At a cutoff of 1 the best list holds one relevant id, so a first hit is the whole gain there could be.
        RankingMetrics.Ndcg(new[] { "a", "b" }, relevant, 1).Should().Be(1);
        // A hit past the cutoff gains nothing.
        var late = Enumerable.Range(0, 10).Select(i => $"x{i}").Append("a").ToList();
        RankingMetrics.Ndcg(late, relevant, 10).Should().Be(0);
    }

    [Fact]
    public void Percentile_IsTheNearestRank()
    {
        var values = new[] { 5.0, 1.0, 3.0, 2.0, 4.0 };

        RankingMetrics.Percentile(values, 0.5).Should().Be(3.0);
        RankingMetrics.Percentile(values, 0.95).Should().Be(5.0);
        RankingMetrics.Percentile(values, 0.2).Should().Be(1.0);
        RankingMetrics.Percentile(new[] { 1.0, 2.0 }, 0.5).Should().Be(1.0, "half of two values is the first");
        RankingMetrics.Percentile(Array.Empty<double>(), 0.5).Should().BeNull();
    }

    [Fact]
    public void AQueryWithNothingRelevant_IsRefused()
    {
        var none = new HashSet<string>(StringComparer.Ordinal);

        var recall = () => RankingMetrics.Recall(new[] { "a" }, none, 1);
        recall.Should().Throw<ArgumentException>().WithParameterName("relevant");
        var ndcg = () => RankingMetrics.Ndcg(new[] { "a" }, none, 10);
        ndcg.Should().Throw<ArgumentException>().WithParameterName("relevant");
    }

    /// <summary>
    /// A kind's scores are means over its searches of the list an agent reads, passages and then pointers: recall over the
    /// passages, recall over the first 20 pieces, the reciprocal rank of the first hit and nDCG at 10.
    /// </summary>
    [Fact]
    public void AKindsScores_AreTheMeansOverItsSearches_OfThePassagesThenThePointers()
    {
        var relevant = new HashSet<string>(StringComparer.Ordinal) { "a", "b" };
        // q1: both are passages. q2: "a" is the second of 8 passages and "b" a pointer, 12th. q3: the answer's size left
        // 2 passages, so "a", 3rd, is a pointer, and "b" is 21st, past the first 20.
        var second = new[] { "x", "a" }.Concat(Filler(9)).Append("b").ToList();
        var third = new[] { "x", "y", "a" }.Concat(Filler(17)).Append("b").ToList();
        var queries = new[]
        {
            new QueryRun("q1", QueryKinds.Question, new[] { "a", "b" }, 2, relevant, TimeSpan.FromMilliseconds(4)),
            new QueryRun("q2", QueryKinds.Question, second, 8, relevant, TimeSpan.FromMilliseconds(2)),
            new QueryRun("q3", QueryKinds.Question, third, 2, relevant, TimeSpan.FromMilliseconds(6)),
        };

        var score = KindScore.Of(queries);

        score.Searches.Should().Be(3);
        score.RecallAtPassages.Should().BeApproximately((1 + 0.5 + 0) / 3, 1e-12);
        score.RecallAtPage.Should().BeApproximately((1 + 1 + 0.5) / 3, 1e-12);
        score.Mrr.Should().BeApproximately((1 + 1.0 / 2 + 1.0 / 3) / 3, 1e-12);
        // q2: 0.63093 / 1.63093 = 0.386853, the 12th place being past 10; q3: (1 / log2 4) / 1.63093 = 0.306574.
        score.NdcgAt10.Should().BeApproximately((1 + 0.386853 + 0.306574) / 3, 1e-6);
        score.LatencyP50Ms.Should().Be(4);
        score.LatencyP95Ms.Should().Be(6);
        score.Quality.Select(q => q.Name).Should().Equal("recall@8", "recall@20", "mrr", "ndcg@10");
    }

    private static IEnumerable<string> Filler(int count) => Enumerable.Range(0, count).Select(i => $"p{i}");
}
