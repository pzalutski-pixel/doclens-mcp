using FluentAssertions;

namespace DocLensMcp.Tests;

// DOCLENS_SEARCH_WEIGHTS, read through DocLensConfig.Read from a dictionary so no test touches the process environment:
// comma-separated list:weight entries; a list it does not name keeps its weight of 1, and a value doclens cannot use is
// every list at 1, with one warning that quotes it.
public sealed class SearchWeightsTests
{
    private static DocLensConfig Read(string? weights) =>
        DocLensConfig.Read(name => name == "DOCLENS_SEARCH_WEIGHTS" ? weights : null);

    [Fact]
    public void Unset_EveryListWeighsOne()
    {
        var config = Read(null);

        config.Search.Should().Be(new SearchWeights(1, 1, 1));
        config.Search.Text.Should().Be("keyword:1,fuzzy:1,vector:1");
        config.ConfigWarnings.Should().BeEmpty();
    }

    [Theory]
    [InlineData("vector:2", 1, 1, 2)]
    [InlineData(" Keyword : 0.5 , FUZZY:0 ", 0.5, 0, 1)]
    [InlineData("keyword:1,fuzzy:1,vector:0", 1, 1, 0)]
    [InlineData("keyword:0,fuzzy:0,vector:3.25", 0, 0, 3.25)]
    [InlineData("keyword:1000", 1000, 1, 1)]
    public void AValue_NamesListsAndWeights_WithoutCase_TheRestKeepingTheirs(string configured, double keyword, double fuzzy, double vector)
    {
        var config = Read(configured);

        config.Search.Should().Be(new SearchWeights(keyword, fuzzy, vector));
        config.ConfigWarnings.Should().BeEmpty();
    }

    [Theory]
    [InlineData("keyword", "has an entry 'keyword' that is not one of keyword:<weight>, fuzzy:<weight>, vector:<weight>")]
    [InlineData("semantic:1", "has an entry 'semantic:1' that is not one of keyword:<weight>, fuzzy:<weight>, vector:<weight>")]
    [InlineData("keyword:1,", "has an entry '' that is not one of keyword:<weight>, fuzzy:<weight>, vector:<weight>")]
    [InlineData("keyword:x", "gives keyword the weight 'x', which is not a number from 0 to 1000")]
    [InlineData("fuzzy:-1", "gives fuzzy the weight '-1', which is not a number from 0 to 1000")]
    [InlineData("vector:1e9", "gives vector the weight '1e9', which is not a number from 0 to 1000")]
    [InlineData("vector:NaN", "gives vector the weight 'NaN', which is not a number from 0 to 1000")]
    [InlineData("vector:1,Vector:2", "names Vector twice")]
    [InlineData("keyword:0,fuzzy:0,vector:0", "leaves every list at 0, so a search would find nothing")]
    public void AValueThatCannotBeUsed_IsEveryListAtOne_AndSaysWhy(string configured, string problem)
    {
        var config = Read(configured);

        config.Search.Should().Be(SearchWeights.Default);
        config.ConfigWarnings.Should().Equal($"DOCLENS_SEARCH_WEIGHTS='{configured}' {problem}; using keyword:1,fuzzy:1,vector:1");
    }
}
