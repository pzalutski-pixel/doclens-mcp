using FluentAssertions;

namespace DocLensMcp.Tests;

// Weighted reciprocal rank fusion, k = 60: what each list's ranks add to an item, and the order it leaves.
public sealed class RankFusionTests
{
    private static List<Fused<string>> Merge(int depth, params (double Weight, string[] Ranked)[] lists) =>
        RankFusion.Merge(lists.Select(l => new RankedList<string>(l.Weight, l.Ranked)).ToList(), item => item, depth);

    [Fact]
    public void WithAnEmptySecondList_TheRankingIsTheFirstLists()
    {
        var merged = Merge(100, (1.0, new[] { "b", "a", "c" }), (1.0, Array.Empty<string>()));

        merged.Select(m => m.Item).Should().Equal("b", "a", "c");
        merged.Select(m => m.Score).Should().Equal(1.0 / 61, 1.0 / 62, 1.0 / 63);
        Merge(100, (1.0, new[] { "b", "a", "c" })).Should().Equal(merged, "one list alone ranks the same");
    }

    [Fact]
    public void AnItemInBothLists_AddsItsShares_AndOutranksAnItemFirstInOne()
    {
        var merged = Merge(100, (1.0, new[] { "a", "b" }), (1.0, new[] { "c", "b" }));

        merged.Select(m => m.Item).Should().Equal("b", "a", "c");
        merged[0].Score.Should().Be((1.0 / 62) + (1.0 / 62));
        // "a" and "c" are both first in one list: equal scores keep the order of the lists they came first in.
        merged[1].Score.Should().Be(merged[2].Score);
    }

    [Fact]
    public void AListsWeight_MultipliesItsShares_AndTheRankingIsCutAtTheDepth()
    {
        var merged = Merge(2, (1.0, new[] { "a", "b", "c" }), (3.0, new[] { "c" }));

        merged.Select(m => m.Item).Should().Equal("c", "a");
        merged[0].Score.Should().Be((1.0 / 63) + (3.0 / 61));
    }

    /// <summary>
    /// Keyword [a, b, c], fuzzy [c, d] and vector [d, a, e] at weights 1, 1 and 2: d scores 1/62 + 2/61 = 0.048916, a
    /// 1/61 + 2/62 = 0.048652, c 1/63 + 1/61 = 0.032266, e 2/63 = 0.031746 and b 1/62 = 0.016129.
    /// </summary>
    [Fact]
    public void ThreeLists_AtTheirWeights_MergeAsWorkedOutByHand()
    {
        var merged = Merge(100, (1.0, new[] { "a", "b", "c" }), (1.0, new[] { "c", "d" }), (2.0, new[] { "d", "a", "e" }));

        merged.Select(m => m.Item).Should().Equal("d", "a", "c", "e", "b");
        merged.Select(m => Math.Round(m.Score, 6)).Should().Equal(0.048916, 0.048652, 0.032266, 0.031746, 0.016129);
    }

    /// <summary>
    /// The vector list at weight 0 adds nothing, its own items included: what is left is the keyword and fuzzy lists'
    /// merge, c (1/63 + 1/61) then a (1/61), and b and d at 1/62 each, b first, met at the second rank of the first list.
    /// </summary>
    [Fact]
    public void AListOfWeight0_IsNoPartOfTheMerge()
    {
        var keyword = (1.0, new[] { "a", "b", "c" });
        var fuzzy = (1.0, new[] { "c", "d" });

        var merged = Merge(100, keyword, fuzzy, (0.0, new[] { "d", "a", "e" }));

        merged.Select(m => m.Item).Should().Equal("c", "a", "b", "d");
        merged.Should().Equal(Merge(100, keyword, fuzzy), "a list of weight 0 is as if it were not there");
    }
}
