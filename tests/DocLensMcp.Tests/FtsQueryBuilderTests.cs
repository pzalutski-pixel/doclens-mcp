using FluentAssertions;

namespace DocLensMcp.Tests;

// The words a search looks for and the FTS5 terms they become. The builder is a pure function, so its cases need no
// corpus fixture. It finds words with a scan, so the "NOT AND \"x\"" case never returns "x"", a word run past the
// closing quote.
public sealed class FtsQueryBuilderTests
{
    [Theory]
    [InlineData("Re-ordered job!", new[] { "re", "ordered", "job" })]
    [InlineData("NOT AND \"x\"", new[] { "x" })]
    [InlineData("NOT AND", new[] { "not", "and" })]
    [InlineData("job Job JOB", new[] { "job" })]
    [InlineData("the job of the day", new[] { "job", "day" })]
    [InlineData("the", new[] { "the" })]
    [InlineData("", new string[0])]
    [InlineData("   ", new string[0])]
    public void Words_AreLowerCasedOnce_WithoutFunctionWordsUnlessNothingElseRemains(string query, string[] expected)
    {
        FtsQueryBuilder.Words(query).Should().Equal(expected);
    }

    [Fact]
    public void Terms_AreQuoted_AndOredIntoOneQuery()
    {
        FtsQueryBuilder.AnyOf(new[] { FtsQueryBuilder.Term("job"), FtsQueryBuilder.Term("config", prefix: true) })
            .Should().Be("\"job\" OR \"config\"*");
    }

    [Theory]
    [InlineData("the", true)]
    [InlineData("doe", true)]
    [InlineData("job", false)]
    public void FunctionWords_AreKnownByTheirStems(string stem, bool expected)
    {
        // "does" is held as "doe", so a correction to "doe" would be a correction to a function word.
        FtsQueryBuilder.IsFunctionWord(stem).Should().Be(expected);
    }
}
