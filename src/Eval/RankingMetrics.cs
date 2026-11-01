namespace DocLensMcp.Eval;

/// <summary>
/// Retrieval metrics over one ranked list of ids against the set of ids relevant to its query, with binary
/// relevance. They know nothing of where the ids come from, so a search answer's keys and any other
/// ranked run score alike. An id listed twice gains only where it first appears; every entry keeps its place.
/// </summary>
internal static class RankingMetrics
{
    /// <summary>The share of the relevant ids among the first <paramref name="cutoff"/> entries of <paramref name="ranked"/>.</summary>
    public static double Recall(IReadOnlyList<string> ranked, IReadOnlySet<string> relevant, int cutoff)
    {
        RequireRelevant(relevant);
        var found = ranked.Take(cutoff).Where(relevant.Contains).Distinct(StringComparer.Ordinal).Count();
        return (double)found / relevant.Count;
    }

    /// <summary>One over the 1-based place of the first relevant entry, or 0 when the list holds none.</summary>
    public static double ReciprocalRank(IReadOnlyList<string> ranked, IReadOnlySet<string> relevant)
    {
        RequireRelevant(relevant);
        for (var i = 0; i < ranked.Count; i++)
        {
            if (relevant.Contains(ranked[i]))
                return 1.0 / (i + 1);
        }
        return 0;
    }

    /// <summary>
    /// Normalized discounted cumulative gain at <paramref name="cutoff"/>: each relevant entry in the first
    /// <paramref name="cutoff"/> places gains 1 / log2(place + 1), and the sum is divided by the gain of the
    /// best list there could be, every relevant id first.
    /// </summary>
    public static double Ndcg(IReadOnlyList<string> ranked, IReadOnlySet<string> relevant, int cutoff)
    {
        RequireRelevant(relevant);
        var gained = new HashSet<string>(StringComparer.Ordinal);
        var dcg = 0.0;
        for (var i = 0; i < Math.Min(cutoff, ranked.Count); i++)
        {
            if (relevant.Contains(ranked[i]) && gained.Add(ranked[i]))
                dcg += Gain(i);
        }
        var ideal = 0.0;
        for (var i = 0; i < Math.Min(cutoff, relevant.Count); i++)
            ideal += Gain(i);
        return dcg / ideal;
    }

    /// <summary>
    /// The nearest-rank percentile of <paramref name="values"/>: the smallest value that at least
    /// <paramref name="share"/> of them are no greater than. Null for no values.
    /// </summary>
    public static double? Percentile(IReadOnlyList<double> values, double share)
    {
        if (values.Count == 0)
            return null;
        var sorted = values.Order().ToList();
        var rank = (int)Math.Ceiling(share * sorted.Count);
        return sorted[Math.Clamp(rank, 1, sorted.Count) - 1];
    }

    /// <summary>The gain of a relevant entry at 0-based place <paramref name="index"/>.</summary>
    private static double Gain(int index) => 1.0 / Math.Log2(index + 2);

    /// <summary>A query with nothing relevant to it has no recall, rank or gain to measure.</summary>
    private static void RequireRelevant(IReadOnlySet<string> relevant)
    {
        if (relevant.Count == 0)
            throw new ArgumentException("a query scored by these metrics needs at least one relevant id", nameof(relevant));
    }
}
