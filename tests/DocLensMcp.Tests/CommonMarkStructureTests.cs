using System.Diagnostics;
using FluentAssertions;

namespace DocLensMcp.Tests;

// Markdown is read as CommonMark reads it, by Markdig. Each case is one a line-by-line reader gets
// wrong: a section and its fence inside an HTML comment, a fence indented four spaces in a
// list item, a fence inside an HTML block, a closing fence with an info string, a heading in a
// block quote or a list item. What the parser is given is bounded: its lines, the work its
// rescans cost, and its depth.
public sealed class CommonMarkStructureTests
{
    private static StructuredDocument Read(string text) => new MarkdownFormat().Parse(text);

    private const string Json = "{ \"id\": \"n21\", \"kind\": \"note\", \"text\": \"Kept.\" }";

    private static IEnumerable<string> Paths(StructuredDocument document) => document.Sections.Select(s => s.HeadingPath);

    /// <summary>A section commented out is no section, and its fence is no block.</summary>
    [Fact]
    public void ASectionInsideAnHtmlComment_IsNoSection_AndItsBlockIsNoBlock()
    {
        var document = Read($"# Live\n\nkept\n\n<!--\n## Old section\n\n```json\n{Json}\n```\n-->\n\nafter\n");

        Paths(document).Should().Equal("Live");
        document.Sections.Single().Text.Should().Be($"kept\n\n<!--\n## Old section\n\n```json\n{Json}\n```\n-->\n\nafter");
        document.CodeBlocks.Should().BeEmpty("a fence inside a comment is the comment's text");
    }

    /// <summary>A fence indented four spaces in a list item is the item's fence, and its content is kept.</summary>
    [Theory]
    [InlineData("1. Do this:\n\n    ```json\n    " + Json + "\n    ```\n")]
    [InlineData("- Do this:\n\n    ```json\n    " + Json + "\n    ```\n")]
    [InlineData("- Do this:\n  ```json\n  " + Json + "\n  ```\n")]
    public void AFenceInAListItem_IsAFence_AndItsContentIsKept(string item)
    {
        var document = Read("# Steps\n\n" + item);

        var block = document.CodeBlocks.Should().ContainSingle().Subject;
        block.Language.Should().Be("json");
        block.Content.Should().Be(Json, "the content is the item's, its indentation taken off as CommonMark takes it");
        block.HeadingPath.Should().Be("Steps");
        block.Closed.Should().BeTrue();
    }

    /// <summary>A fence in a block quote is the quote's: its content is its lines with the quote's markers taken off.</summary>
    [Fact]
    public void AFenceInABlockQuote_IsABlock_WithItsContentAsCommonMarkGivesIt()
    {
        var document = Read($"# Top\n\n> ```json\n> {Json}\n> ```\n");

        var block = document.CodeBlocks.Should().ContainSingle().Subject;
        block.Content.Should().Be(Json);
        document.NormalizedText[block.CharStart..block.CharEnd].Should().Be("> " + Json, "the offsets are the lines the content was read from");
    }

    /// <summary>A fence inside an HTML block is the block's text: it opens nothing, and the section after the block is a section.</summary>
    [Fact]
    public void AFenceInsideAnHtmlBlock_IsHtml_AndSwallowsNoSection()
    {
        var document = Read("# Top\n\n<div>\n```\n</div>\n\n## Next\n\ntext\n");

        Paths(document).Should().Equal("Top", "Top / Next");
        document.Sections.Select(s => s.Text).Should().Equal("<div>\n```\n</div>", "text");
        document.CodeBlocks.Should().BeEmpty();
        Read($"<div>\n```json\n{Json}\n```\n</div>\n").CodeBlocks.Should().BeEmpty("a fence inside a div is the div's text");
    }

    /// <summary>A closing fence takes no info string: a fence line with one inside a block is the block's content.</summary>
    [Fact]
    public void AClosingFenceWithAnInfoString_ClosesNothing()
    {
        var document = Read("# Top\n\n```text\nline\n```js\n# Inside\n```\n\n# After\n\nbody\n");

        Paths(document).Should().Equal("Top", "After");
        document.CodeBlocks.Should().ContainSingle().Which.Content.Should().Be("line\n```js\n# Inside");
    }

    /// <summary>A block's language is the first word of its info string, so a fence may carry more words.</summary>
    [Theory]
    [InlineData("```json extra words", "json")]
    [InlineData("``` json", "json")]
    [InlineData("~~~~ json ~~~", "json")]
    public void ABlocksLanguage_IsTheFirstWordOfItsInfoString(string opening, string language)
    {
        var fence = opening.StartsWith('~') ? "~~~~" : "```";
        Read($"# Top\n\n{opening}\n{Json}\n{fence}\n").CodeBlocks.Should().ContainSingle().Which.Language.Should().Be(language);
    }

    /// <summary>A heading in a block quote or a list item, or indented up to three spaces, is a heading, as CommonMark reads one.</summary>
    [Fact]
    public void AHeadingInAContainerOrIndentedUpToThreeSpaces_OpensASection()
    {
        var document = Read("# Top\n\n> ## Quoted\n>\n> inside\n\n # Indented\n\n- ## In an item\n\n  item body\n");

        Paths(document).Should().Equal("Top", "Top / Quoted", "Indented", "Indented / In an item");
        document.Sections.Select(s => s.Text).Should().Equal("", ">\n> inside", "", "  item body");
        foreach (var section in document.Sections)
            document.NormalizedText[section.CharStart..section.CharEnd].Should().Be(section.Text);
    }

    /// <summary>
    /// A heading in a list item or a block quote opens a section but does not title the document,
    /// so a list item reading <c># sign after the file name</c> is no title. The title is the
    /// first level-1 heading at the top level.
    /// </summary>
    [Theory]
    [InlineData("Steps:\n\n  - # sign after the file name\n\ntext\n", null)]
    [InlineData("> # Quoted\n\ntext\n", null)]
    [InlineData("- # In an item\n\n# Real\n\ntext\n", "Real")]
    [InlineData("> - # Deeper\n\nSetext title\n============\n\ntext\n", "Setext title")]
    public void AHeadingInAListItemOrABlockQuote_IsNoTitle(string text, string? title)
    {
        Read(text).Title.Should().Be(title);
    }

    /// <summary>An indented code block holding a fence's text or a heading's is code: neither opens anything.</summary>
    [Fact]
    public void AnIndentedCodeBlock_HoldsNoFenceAndNoHeading()
    {
        var document = Read($"# Top\n\n    ```json\n    {Json}\n    ```\n    # Not a heading\n");

        Paths(document).Should().Equal("Top");
        document.CodeBlocks.Should().BeEmpty();
    }

    /// <summary>A document nested past the parser's bound is read as paragraphs, and says so; the process is never at risk.</summary>
    [Fact]
    public void ADocumentNestedPastTheParsersBound_IsReadAsParagraphs_AndSaysSo()
    {
        var document = Read("# Top\n\n" + string.Concat(Enumerable.Repeat("- ", 10_000)) + "x\n\n## Next\n\nbody\n");

        document.Warnings.Should().Equal("the document nests its blocks more than 128 deep; it is read as paragraphs, with no headings and no code blocks");
        Paths(document).Should().OnlyContain(path => path.Length == 0);
        document.CodeBlocks.Should().BeEmpty();
        Read(string.Concat(Enumerable.Repeat(">", 10_000)) + " x\n").Warnings.Should().ContainSingle().Which.Should().Contain("more than 128 deep");
    }

    /// <summary>
    /// A list or a quote nested one level deeper on every line: the parser passes over every open
    /// block on each line and counts the depth only once every line is read, so unbounded, 2,000
    /// such lines cost some twenty seconds and 4,000 minutes. The parse stops on the line that
    /// nests past the bound, and the document is read as paragraphs.
    /// </summary>
    [Theory]
    [InlineData("list")]
    [InlineData("quote")]
    public void ANestingThatDeepensLineByLine_IsStoppedAtTheBound_ProvenByAGenerousMarginNotASeam(string kind)
    {
        var lines = Enumerable.Range(0, 2_000).Select(i => kind == "list" ? new string(' ', 2 * i) + "- x" : new string('>', i) + " x");
        var text = "# Top\n\n" + string.Join("\n", lines) + "\n";

        var clock = Stopwatch.StartNew();
        var document = Read(text);
        clock.Stop();

        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
        document.Warnings.Should().Equal("the document nests its blocks more than 128 deep; it is read as paragraphs, with no headings and no code blocks");
    }

    /// <summary>
    /// A run of setext headings, or of link definitions, each of which makes the parser rescan the
    /// blocks beside it: two hundred thousand cost it minutes, past any call's bound, and a parse
    /// cannot be stopped midway. Such a text is not parsed but read as paragraphs in a fraction of
    /// a second, and says so. The time bound is a generous margin, not a measure of the machine.
    /// </summary>
    [Theory]
    [InlineData("x\n-\n")]
    [InlineData("[r]: /u\n")]
    public void ARunTheParserWouldRescan_IsReadAsParagraphsInBoundedTime_ProvenByAGenerousMarginNotASeam(string unit)
    {
        var text = "# Top\n\n" + string.Concat(Enumerable.Repeat(unit, 200_000));

        var clock = Stopwatch.StartNew();
        var document = Read(text);
        clock.Stop();

        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
        document.Warnings.Should().ContainSingle().Which.Should().StartWith("the document has ")
            .And.EndWith("more than are parsed in bounded time; it is read as paragraphs, with no headings and no code blocks");
        Paths(document).Should().OnlyContain(path => path.Length == 0);
    }

    /// <summary>A document is read to its 500,000th line and no further, and says so: past it is no section and no block.</summary>
    [Fact]
    public void ADocumentPastTheLineBound_IsReadToIt_AndSaysSo()
    {
        var text = "# A\n" + string.Concat(Enumerable.Repeat("a\n", 600_000)) + "```json\n" + Json + "\n```\n";

        var document = Read(text);

        document.Warnings.Should().Equal("the document holds more than 500000 lines; it is read to line 500000 and no further");
        var section = document.Sections.Should().ContainSingle().Subject;
        section.HeadingPath.Should().Be("A");
        section.CharEnd.Should().Be(4 + (499_999 * 2) - 1, "the section ends with line 500,000");
        document.CodeBlocks.Should().BeEmpty("the block past the bound is not read");
    }

    /// <summary>
    /// What the inline grammar makes slow — emphasis, brackets and backticks
    /// nested or left open by the hundred thousand — is never parsed, since
    /// doclens reads no inline structure. Each is read in well under the bound.
    /// </summary>
    [Theory]
    [InlineData("*_", 500_000)]
    [InlineData("[", 100_000)]
    [InlineData("![", 100_000)]
    [InlineData("`a", 500_000)]
    [InlineData("<a href='", 200_000)]
    [InlineData("&#x1F600;", 500_000)]
    public void InlineTextOfAnyShape_IsReadInBoundedTime_ProvenByAGenerousMarginNotASeam(string unit, int count)
    {
        var text = "# Top\n\n" + string.Concat(Enumerable.Repeat(unit, count)) + "\n";

        var clock = Stopwatch.StartNew();
        var document = Read(text);
        clock.Stop();

        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
        Paths(document).Should().Equal("Top");
        document.Warnings.Should().BeEmpty();
    }
}
