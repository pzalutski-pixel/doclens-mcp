namespace DocLensMcp.Application.Queries;

/// <summary>One ranked list a search merges, best first: the name what it ranks is found by, and the weight its ranks carry in the merge.</summary>
internal sealed record RankedList<T>(string Name, double Weight, IReadOnlyList<T> Ranked);

/// <summary>One item of a merged ranking and the names of the lists that ranked it, in the lists' order.</summary>
internal sealed record Fused<T>(T Item, IReadOnlyList<string> Found);

/// <summary>
/// Weighted reciprocal rank fusion. In each list that holds an item, the item scores the list's weight over
/// <see cref="K"/> plus its rank there, counted from 1, and its scores add up. Items of equal score keep the order of their
/// best rank, and then of the list they came first in. An item is kept as the first list holding it gave it. One list alone
/// keeps its order, since its scores fall with every rank. A list of weight 0 or less adds nothing, its items included.
/// </summary>
internal static class RankFusion
{
    /// <summary>The constant that damps the lead of the very first ranks.</summary>
    public const int K = 60;

    /// <summary>The first <paramref name="depth"/> items of the merged ranking of <paramref name="lists"/>, an item known by its <paramref name="id"/>.</summary>
    public static List<Fused<T>> Merge<T, TId>(IReadOnlyList<RankedList<T>> lists, Func<T, TId> id, int depth)
        where TId : notnull
    {
        var merged = new Dictionary<TId, (T Item, double Score, int Order)>();
        var weighted = lists.Where(l => l.Weight > 0).ToList();
        var longest = weighted.Count == 0 ? 0 : weighted.Max(l => l.Ranked.Count);
        // Rank by rank across the lists, so the order items are first met in is their best rank, then their list.
        for (var rank = 0; rank < longest; rank++)
        {
            foreach (var list in weighted)
            {
                if (rank >= list.Ranked.Count)
                    continue;
                var item = list.Ranked[rank];
                var share = list.Weight / (K + rank + 1);
                var key = id(item);
                merged[key] = merged.TryGetValue(key, out var met) ? met with { Score = met.Score + share } : (item, share, merged.Count);
            }
        }
        var held = weighted.Select(l => (l.Name, Ids: l.Ranked.Select(id).ToHashSet())).ToList();
        return merged.OrderByDescending(m => m.Value.Score).ThenBy(m => m.Value.Order).Take(depth)
            .Select(m => new Fused<T>(m.Value.Item, held.Where(l => l.Ids.Contains(m.Key)).Select(l => l.Name).ToList())).ToList();
    }
}
