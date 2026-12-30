using FluentAssertions;

namespace DocLensMcp.Tests;

// Weighted reciprocal rank fusion, k = 60: the order the lists' ranks leave, and which lists ranked each item.
public sealed class RankFusionTests
{
    private static List<Fused<string>> Merge(int depth, params (string Name, double Weight, string[] Ranked)[] lists) =>
        RankFusion.Merge(lists.Select(l => new RankedList<string>(l.Name, l.Weight, l.Ranked)).ToList(), item => item, depth);

    private static IEnumerable<string> Items(IEnumerable<Fused<string>> merged) => merged.Select(m => m.Item);

    [Fact]
    public void WithAnEmptySecondList_TheRankingIsTheFirstLists()
    {
        Items(Merge(100, ("x", 1.0, new[] { "b", "a", "c" }), ("y", 1.0, Array.Empty<string>()))).Should().Equal("b", "a", "c");
        Items(Merge(100, ("x", 1.0, new[] { "b", "a", "c" }))).Should().Equal(new[] { "b", "a", "c" }, "one list alone ranks the same");
    }

    /// <summary>"b" is second in both lists, 2/62, over the first of one, 1/61; "a" and "c" score alike and keep the order of their lists.</summary>
    [Fact]
    public void AnItemInBothLists_OutranksAnItemFirstInOne()
    {
        Items(Merge(100, ("x", 1.0, new[] { "a", "b" }), ("y", 1.0, new[] { "c", "b" }))).Should().Equal("b", "a", "c");
    }

    /// <summary>
    /// The constant sets how far down two lists may hold an item and still outrank the first of one: at 60, two shares of
    /// 1/(60 + rank) pass 1/61 up to rank 61, and at 63 no longer do.
    /// </summary>
    [Theory]
    [InlineData(61, true)]
    [InlineData(63, false)]
    public void AnItemLowInTwoLists_OutranksTheFirstOfOne_AsFarDownAsTheConstantLetsIt(int rank, bool outranks)
    {
        string[] Low(string filler) => Enumerable.Range(1, rank - 1).Select(n => $"{filler}{n}").Append("low").ToArray();
        var merged = Items(Merge(500, ("x", 1.0, new[] { "first" }), ("y", 1.0, Low("y")), ("z", 1.0, Low("z")))).ToList();

        (merged.IndexOf("low") < merged.IndexOf("first")).Should().Be(outranks);
    }

    [Fact]
    public void AListsWeight_MultipliesItsShares_AndTheRankingIsCutAtTheDepth()
    {
        // "c" scores 1/63 + 3/61, "a" 1/61.
        Items(Merge(2, ("x", 1.0, new[] { "a", "b", "c" }), ("y", 3.0, new[] { "c" }))).Should().Equal("c", "a");
    }

    /// <summary>
    /// x [a, b, c], y [c, d] and z [d, a, e] at weights 1, 1 and 2: d scores 1/62 + 2/61 = 0.048916, a 1/61 + 2/62 =
    /// 0.048652, c 1/63 + 1/61 = 0.032266, e 2/63 = 0.031746 and b 1/62 = 0.016129. Each says which lists ranked it.
    /// </summary>
    [Fact]
    public void ThreeLists_AtTheirWeights_MergeAsWorkedOutByHand_EachItemWithTheListsThatRankedIt()
    {
        var merged = Merge(100, ("x", 1.0, new[] { "a", "b", "c" }), ("y", 1.0, new[] { "c", "d" }), ("z", 2.0, new[] { "d", "a", "e" }));

        merged.Select(m => $"{m.Item}: {string.Join(' ', m.Found)}").Should().Equal("d: y z", "a: x z", "c: x y", "e: z", "b: x");
    }

    /// <summary>
    /// The third list at weight 0 adds nothing, its own items included: what is left is the first two lists' merge, c
    /// (1/63 + 1/61) then a (1/61), and b and d at 1/62 each, b first, met at the second rank of the first list.
    /// </summary>
    [Fact]
    public void AListOfWeight0_IsNoPartOfTheMerge()
    {
        var merged = Merge(100, ("x", 1.0, new[] { "a", "b", "c" }), ("y", 1.0, new[] { "c", "d" }), ("z", 0.0, new[] { "d", "a", "e" }));

        merged.Select(m => $"{m.Item}: {string.Join(' ', m.Found)}").Should().Equal("c: x y", "a: x", "b: x", "d: y");
    }
}
