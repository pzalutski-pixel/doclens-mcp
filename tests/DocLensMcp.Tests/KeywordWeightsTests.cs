using FluentAssertions;

namespace DocLensMcp.Tests;

// DOCLENS_KEYWORD_WEIGHTS, read through DocLensConfig.Read from a dictionary so no test touches the process environment:
// comma-separated column:weight entries; a column it does not name keeps its default weight, and a value doclens cannot
// use is the default weights, with one warning that quotes it.
public sealed class KeywordWeightsTests
{
    private static DocLensConfig Read(string? weights) =>
        DocLensConfig.Read(name => name == "DOCLENS_KEYWORD_WEIGHTS" ? weights : null);

    [Fact]
    public void Unset_IsTheDefault()
    {
        var config = Read(null);

        config.Keyword.Should().Be(KeywordWeights.Default);
        config.Keyword.Written.Should().Be("text:1,title:1,heading:0.5");
        config.ConfigWarnings.Should().BeEmpty();
    }

    [Theory]
    [InlineData("heading:2", 1, 1, 2)]
    [InlineData(" Text : 0.5 , TITLE:0 ", 0.5, 0, 0.5)]
    [InlineData("text:1,title:1,heading:1", 1, 1, 1)]
    [InlineData("text:0,title:0,heading:2.5", 0, 0, 2.5)]
    [InlineData("title:1000", 1, 1000, 0.5)]
    public void AValue_NamesColumnsAndWeights_WithoutCase_TheRestKeepingTheirs(string configured, double text, double title, double heading)
    {
        var config = Read(configured);

        config.Keyword.Should().Be(new KeywordWeights(text, title, heading));
        config.ConfigWarnings.Should().BeEmpty();
    }

    [Theory]
    [InlineData("text", "has an entry 'text' that is not one of text:<weight>, title:<weight>, heading:<weight>")]
    [InlineData("body:1", "has an entry 'body:1' that is not one of text:<weight>, title:<weight>, heading:<weight>")]
    [InlineData("text:1,", "has an entry '' that is not one of text:<weight>, title:<weight>, heading:<weight>")]
    [InlineData("text:x", "gives text the weight 'x', which is not a number from 0 to 1000")]
    [InlineData("title:-1", "gives title the weight '-1', which is not a number from 0 to 1000")]
    [InlineData("heading:1e9", "gives heading the weight '1e9', which is not a number from 0 to 1000")]
    [InlineData("heading:NaN", "gives heading the weight 'NaN', which is not a number from 0 to 1000")]
    [InlineData("title:1,Title:2", "names Title twice")]
    [InlineData("text:0,title:0,heading:0", "leaves every column at 0, so a keyword search would find nothing")]
    public void AValueThatCannotBeUsed_IsTheDefault_AndSaysWhy(string configured, string problem)
    {
        var config = Read(configured);

        config.Keyword.Should().Be(KeywordWeights.Default);
        config.ConfigWarnings.Should().Equal($"DOCLENS_KEYWORD_WEIGHTS='{configured}' {problem}; using text:1,title:1,heading:0.5");
    }
}
