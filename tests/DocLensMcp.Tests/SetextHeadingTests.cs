using FluentAssertions;

namespace DocLensMcp.Tests;

// A setext heading opens a section, as CommonMark reads one: a paragraph underlined by "===" is a
// level-1 heading and by "---" a level-2 one. A "---" with no paragraph directly above it is a
// thematic break, and one under a list item, a block quote or indented code belongs to that block.
public sealed class SetextHeadingTests
{
    private static StructuredDocument Read(string text) => new MarkdownFormat().Parse(text);

    private static IEnumerable<string> Paths(StructuredDocument document) => document.Sections.Select(s => s.HeadingPath);

    [Fact]
    public void AnEqualsUnderline_IsALevelOneHeading_AndTheTitle()
    {
        var document = Read("Retry policy\n============\n\nRetries back off.\n");

        document.Title.Should().Be("Retry policy");
        document.Sections.Should().ContainSingle().Which.Should().Be(
            new Section("Retry policy", "Retries back off.", 27, 44) { HeadingStart = 0, Heading = "# Retry policy" });
    }

    [Fact]
    public void ADashUnderline_IsALevelTwoHeading_UnderTheLevelOneAbove()
    {
        var document = Read("# Scheduler\n\nIntro.\n\nWorkers\n-------\n\nWorkers pull jobs.\n\nQueues\n---\n\nFIFO.\n");

        Paths(document).Should().Equal("Scheduler", "Scheduler / Workers", "Scheduler / Queues");
        document.Sections.Select(s => s.Text).Should().Equal("Intro.", "Workers pull jobs.", "FIFO.");
    }

    [Fact]
    public void AParagraphOfSeveralLines_IsOneHeading()
    {
        Paths(Read("Retry\npolicy\n===\n\nBody.\n")).Should().Equal("Retry policy");
    }

    [Fact]
    public void ADashLineAfterABlankLine_IsAThematicBreak_NotAHeading()
    {
        var document = Read("# Notes\n\nFirst part.\n\n---\n\nSecond part.\n");

        Paths(document).Should().Equal("Notes");
        document.Sections.Single().Text.Should().Be("First part.\n\n---\n\nSecond part.");
    }

    [Fact]
    public void AnUnderlineBeneathAListItemABlockQuoteOrIndentedCode_IsNotAHeading()
    {
        Paths(Read("# Doc\n\n- an item\n---\n")).Should().Equal("Doc");
        Paths(Read("# Doc\n\n1. an item\n===\n")).Should().Equal("Doc");
        Paths(Read("# Doc\n\n> a quote\nlazily continued\n---\n")).Should().Equal("Doc");
        Paths(Read("# Doc\n\n    indented code\n---\n")).Should().Equal("Doc");
    }

    [Fact]
    public void AnUnderlineInsideFencedCode_IsText()
    {
        var document = Read("# Doc\n\n```\nnot a heading\n---\n```\n");

        Paths(document).Should().Equal("Doc");
        document.Code().Should().Equal("```\nnot a heading\n---\n```");
    }

    [Fact]
    public void AnUnderlineWithSpacesInsideIt_OrIndentedFourSpaces_IsNotAnUnderline()
    {
        Paths(Read("# Doc\n\nTitle\n- - -\n")).Should().Equal(new[] { "Doc" }, "a spaced run is a thematic break");
        Paths(Read("# Doc\n\nTitle\n    ---\n")).Should().Equal(new[] { "Doc" }, "four spaces in continues the paragraph");
        Read("Title\n   ===  \n").Title.Should().Be("Title", "an underline of = up to three spaces in is a level-1 heading");
        Paths(Read("# Doc\n\nTitle\n-\n")).Should().Equal(new[] { "Doc", "Doc / Title" }, "one character is a run");
    }

    // ---- setext only where CommonMark allows it ----------------------

    /// <summary>
    /// A table's last row, the text of an HTML block or comment, and a link reference definition, each
    /// followed by a <c>---</c> or <c>===</c>: none is a paragraph a setext underline can make a heading of.
    /// </summary>
    [Theory]
    [InlineData("a table with pipes", "# Top\n\n| a | b |\n|---|---|\n| 1 | 2 |\n---\n\nbody\n")]
    [InlineData("a table without outer pipes", "# Top\n\nName | Value\n--- | ---\nA | B\n---\n\nbody\n")]
    [InlineData("a table under an equals line", "# Top\n\n| a |\n| :-: |\n| 1 |\n===\n\nbody\n")]
    [InlineData("a table that interrupts a paragraph", "# Top\n\nIntro text\n| a | b |\n|---|---|\n---\n\nbody\n")]
    [InlineData("a table that interrupts a paragraph, under an equals line", "# Top\n\nIntro\ntext\n| a |\n| - |\n| 1 |\n===\n\nbody\n")]
    [InlineData("an HTML block", "# Top\n\n<div>\ninner text\n---\n</div>\n\nbody\n")]
    [InlineData("an HTML comment", "# Top\n\n<!--\nnote\n-->\n---\n\nbody\n")]
    [InlineData("an HTML comment with a blank line in it", "# Top\n\n<!--\n\nnote\n---\n-->\n\nbody\n")]
    [InlineData("a link reference definition", "# Top\n\n[ref]: https://example.com\n===\n\nbody\n")]
    public void AnUnderlineBeneathWhatIsNoParagraph_IsNotAHeading(string what, string text)
    {
        Paths(Read(text)).Should().Equal(new[] { "Top" }, $"the line under {what} is no heading");
    }

    /// <summary>
    /// An underline a list item or block quote holds under a paragraph of its own makes that paragraph a
    /// heading inside the container, as CommonMark reads it, at the level its underline gives: a
    /// <c>---</c> heading sits under the heading above it, and a <c>===</c> one at the top level.
    /// </summary>
    [Theory]
    [InlineData("a list item's second paragraph", "# Top\n\n- item\n\n  para in item\n  ---\n\nbody\n", "Top / para in item")]
    [InlineData("an ordered item's second paragraph", "# Top\n\n1. item\n\n   para in item\n   ===\n\nbody\n", "para in item")]
    [InlineData("a block quote's second paragraph", "# Top\n\n> quote\n>\n> para\n> ---\n\nbody\n", "Top / para")]
    public void AnUnderlineAContainerHolds_IsAHeadingInsideIt(string what, string text, string path)
    {
        Paths(Read(text)).Should().Equal(new[] { "Top", path }, $"the line under {what} is the container's heading");
    }

    /// <summary>What ends before the paragraph does not keep it from being a heading: CommonMark reads these as headings, and so does doclens.</summary>
    [Theory]
    [InlineData("an HTML block closed by a blank line", "<div>\nx\n</div>\n\nTitle\n---\n")]
    [InlineData("an HTML comment closed on its line", "<!-- note -->\nTitle\n---\n")]
    [InlineData("a list, once a line is not indented under it", "- item\n\nTitle\n---\n")]
    [InlineData("a link reference definition", "[ref]: /url\nTitle\n---\n")]
    [InlineData("a table closed by a blank line", "| a |\n| --- |\n\nTitle\n---\n")]
    [InlineData("a line with a pipe that is no table", "a | b\nTitle\n---\n")]
    public void AParagraphAfterWhatHasEnded_IsAHeading(string what, string text)
    {
        Paths(Read(text)).Last().Should().EndWith("Title", $"the paragraph after {what} is a heading");
    }
}
