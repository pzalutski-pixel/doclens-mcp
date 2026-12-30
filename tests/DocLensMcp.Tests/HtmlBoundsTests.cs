using System.Diagnostics;
using System.Globalization;
using System.Text;
using FluentAssertions;

namespace DocLensMcp.Tests;

// AngleSharp reads three shapes of markup by nested calls and some in more than linear time, and
// nothing outside it can stop it inside a parse, so what it is given and what it may do are bounded.
// Text it would recurse through is not given to it, and a run of pre tags it would recurse through is
// stopped on its tokens. A parse that nests too deep, or copies too much text appending runs, is
// stopped and the document read as paragraphs; one that makes too many nodes is read to where it
// stopped; and any other slow markup is read for as long as its call lasts. Each case states the
// margin it is proved by.
public sealed class HtmlBoundsTests
{
    private static StructuredDocument Read(string html) => new HtmlFormat().Parse(html);

    private const string AsParagraphs = "it is read as paragraphs, with no headings and no code blocks";

    private static string Repeat(string unit, int count) => new StringBuilder(unit.Length * count).Insert(0, unit, count).ToString();

    private static (StructuredDocument Document, TimeSpan Took) Timed(string html)
    {
        var clock = Stopwatch.StartNew();
        var document = Read(html);
        return (document, clock.Elapsed);
    }

    /// <summary>
    /// A comment's ending reads each --! of a run by three calls nested in the
    /// ones before, and a stack overflow ends the process: past the bound the
    /// text is not parsed. Exclamation marks that are not a --! nest nothing.
    /// </summary>
    [Fact]
    public void ARunOfDashDashBangPastTheBound_IsNotParsed_AndSaysSo()
    {
        var document = Read("<h1>Top</h1><!--" + Repeat("--!", HtmlTree.MaxBangs + 1) + "--><h2>Next</h2>");

        document.Warnings.Should().Equal($"the document has a run of more than 128 --! in a row; {AsParagraphs}");
        document.Sections.Should().OnlyContain(s => s.HeadingPath.Length == 0);
        Read("<h1>Top</h1><!--" + Repeat("--!", HtmlTree.MaxBangs) + "--><h2>Next</h2>").Sections.Select(s => s.HeadingPath)
            .Should().Equal(new[] { "Top", "Top / Next" }, "the rule is over the bound, not at it, and a parse at the bound returns");
        Read("<h1>Top</h1><!--" + new string('!', 10_000) + Repeat("-!", 10_000) + "--><h2>Next</h2>").Warnings
            .Should().BeEmpty("a banner of exclamation marks in a comment is no --!");
    }

    /// <summary>A pre or listing start tag reads the next token by a nested call: a longer run of them is not parsed.</summary>
    [Theory]
    [InlineData("<pre>", "</pre>")]
    [InlineData("<LISTING class=\"x\">", "</listing>")]
    [InlineData("<pre title='a > b'>", "</pre>")]
    public void ARunOfPreOrListingTagsPastTheBound_IsNotParsed_AndSaysSo(string tag, string close)
    {
        Read("<h1>Top</h1>" + Repeat(tag, HtmlTree.MaxPreChain + 1) + "x").Warnings
            .Should().Equal($"the document opens more than 16 pre or listing elements in a row; {AsParagraphs}");
        Read("<h1>Top</h1>" + Repeat(tag, HtmlTree.MaxPreChain) + "x").Warnings.Should().BeEmpty();
        Read("<h1>Top</h1>" + Repeat(tag + "x" + close, 1000)).Warnings.Should().BeEmpty("an element that holds something breaks the run");
    }

    /// <summary>
    /// The tokenizer reads each <c>&lt;/&gt;</c> of a run by three calls nested in the ones before, so
    /// ten thousand of them, 30 KB, would overflow the stack and end the server. Past the bound the
    /// text is not parsed; anything between two of them ends the nesting.
    /// </summary>
    [Fact]
    public void ARunOfEmptyEndTagsPastTheBound_IsNotParsed_AndSaysSo()
    {
        var document = Read("<h1>Top</h1>" + Repeat("</>", 129) + "<h2>Next</h2>");

        document.Warnings.Should().Equal($"the document has a run of more than 128 </> in a row; {AsParagraphs}");
        document.Sections.Should().OnlyContain(s => s.HeadingPath.Length == 0);
        Read("<h1>Top</h1>" + Repeat("</>", 128) + "<h2>Next</h2>").Sections.Select(s => s.HeadingPath)
            .Should().Equal(new[] { "Top", "Top / Next" }, "the rule is over the bound, not at it");
        Read("<h1>Top</h1>" + Repeat("</>x", 10_000) + "<h2>Next</h2>").Warnings.Should().BeEmpty("text between two of them ends the nesting");
    }

    /// <summary>
    /// A run of pre or listing start tags is counted on the tokens the parser reads, not on the text:
    /// a <c>&lt;/&gt;</c> between two of them, or a table around them, makes no token, so a count over
    /// the text would let three hundred in a row overflow the stack.
    /// </summary>
    [Theory]
    [InlineData("<h1>Top</h1>", "<PRE></>")]
    [InlineData("<h1>Top</h1><table>", "<pre></>")]
    [InlineData("<h1>Top</h1><table>", "<listing></>")]
    public void ARunOfPreTagsThatOnlyMakeNoTokenBetweenThem_IsCountedAsARun(string head, string unit)
    {
        Read(head + Repeat(unit, 17) + "x").Warnings.Should().Equal($"the document opens more than 16 pre or listing elements in a row; {AsParagraphs}");
        Read(head + Repeat(unit, 16) + "x").Warnings.Should().BeEmpty();
    }

    /// <summary>
    /// Markup the parser reads in quadratic time: it finds its place in front of a table by walking the table's parent
    /// from its first child, walks a repeated body tag's attributes for each it adds, and walks the page for each base
    /// element's address. A thousand of each are read. As many as here take from 9 to 75 seconds, and the parse stops
    /// at the token it is on when its call ends, so the call's time bounds it.
    /// </summary>
    [Theory]
    [InlineData("<table>", "<br>", 200_000)]
    [InlineData("<table>", "x<!---->", 320_000)]
    [InlineData("", "<body a{0}>", 50_000)]
    [InlineData("", "<base>", 30_000)]
    public void MarkupReadInQuadraticTime_StopsWithItsCall_ProvenByAGenerousMarginNotASeam(string head, string unit, int count)
    {
        string Page(int units) => "<h1>Top</h1>" + head
            + string.Concat(Enumerable.Range(0, units).Select(i => unit.Replace("{0}", i.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)))
            + "<h2>Next</h2>";
        var text = Page(count);
        using var call = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var clock = Stopwatch.StartNew();
        var parse = () => new HtmlFormat().Parse(text, call.Token);

        parse.Should().Throw<OperationCanceledException>();
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(3), "the parse looks at the call's token at every token of the page");
        Read(Page(1_000)).Sections.Select(s => s.HeadingPath).Should().Contain("Top / Next");
    }

    /// <summary>
    /// A table of a page's whole content, with a <c>br</c> its writer left between every two rows: the parser puts each in
    /// front of the table, and the page is still read whole, its headings with it.
    /// </summary>
    [Fact]
    public void ALargeTableWithStrayMarkupBetweenItsRows_IsReadWhole()
    {
        var document = Read("<h1>Prices</h1><table>" + Repeat("<tr><td>name</td><td>value</td></tr><br>\n", 12_000) + "</table><h2>Notes</h2>");

        document.Warnings.Should().BeEmpty();
        document.Sections.Select(s => s.HeadingPath).Should().Equal("Prices", "Prices / Notes");
    }

    /// <summary>
    /// A page of code with an unescaped <c>&lt;</c> on every line, as a writer pastes it, breaks its text
    /// at each one; 470 KB of it is still read whole, not refused by the bound on copied text.
    /// </summary>
    [Fact]
    public void A470KbPreOfUnescapedCode_IsReadWhole()
    {
        const string Line = "    for (i = 0; i < n; i++) { total += a[i]; }\n";

        var document = Read("<h1>Code</h1><pre>" + Repeat(Line, 10_000) + "</pre><h2>After</h2>");

        document.Warnings.Should().BeEmpty();
        document.Sections.Select(s => s.HeadingPath).Should().Equal("Code", "Code / After");
        document.Code().Should().ContainSingle().Which.Split('\n').Should().HaveCount(10_002, "a fence stands on a line of its own at either end");
    }

    /// <summary>
    /// Elements nested past the bound — by tags, by templates, or by the
    /// formatting elements the parser reopens at every run of text — make
    /// every later tag cost a walk of them all; the parse is stopped on the
    /// element that passes it, and the document is read as paragraphs.
    /// </summary>
    [Theory]
    [InlineData("div")]
    [InlineData("span")]
    [InlineData("template")]
    [InlineData("svg")]
    [InlineData("bomb")]
    public void ANestingPastTheBound_IsStopped_AndTheDocumentIsReadAsParagraphs_ProvenByAGenerousMarginNotASeam(string kind)
    {
        var nest = kind == "bomb"
            ? string.Concat(Enumerable.Range(0, 300).Select(i => $"<div><b id={i}></div>")) + Repeat("<div>x</div>", 1000)
            : Repeat($"<{kind}>", 10_000) + "x";

        var (document, took) = Timed("<h1>Top</h1>" + nest + "<h2>Next</h2>");

        took.Should().BeLessThan(TimeSpan.FromSeconds(5));
        document.Warnings.Should().Equal($"the document nests its elements more than 256 deep; {AsParagraphs}");
        document.Sections.Should().OnlyContain(s => s.HeadingPath.Length == 0);
        document.Code().Should().BeEmpty();
    }

    /// <summary>
    /// Text broken by markup the parser drops, each kind of it in turn, is appended run by run, each append a copy of the
    /// whole run: a page of a megabyte of code pasted unescaped takes 17 seconds, and one of five
    /// megabytes more than a hundred. Past the bound the parse is stopped, within seconds, and the document is read as paragraphs.
    /// </summary>
    [Fact]
    public void TextBrokenByStrayMarkup_IsReadAsParagraphsInBoundedTime_ProvenByAGenerousMarginNotASeam()
    {
        const string Broken = "a < b x</i>x<td>x<!DOCTYPE html>";

        var (document, took) = Timed("<h1>Top</h1><p>" + Repeat(Broken, 100_000));

        took.Should().BeLessThan(TimeSpan.FromSeconds(20));
        document.Warnings.Should().Equal($"the document breaks its text with more stray markup than is parsed in bounded time; {AsParagraphs}");
        Read("<h1>Top</h1><p>" + Repeat(Broken, 1_000)).Warnings.Should().BeEmpty("a page of such text is read");
    }

    /// <summary>A document is read to its millionth node and no further, and says so: past it is no section and no block.</summary>
    [Fact]
    public void ADocumentPastTheNodeBound_IsReadToWhereTheParseStopped_AndSaysSo()
    {
        var block = "<h2>Late</h2><pre><code class=\"language-json\">{ \"late\": true }</code></pre>";
        var document = Read("<h1>Top</h1>" + Repeat("<p>x</p>", 600_000) + block);

        document.Warnings.Should().ContainSingle().Which.Should().MatchRegex(@"^the document makes more than 1000000 nodes; it is read to offset \d+ and no further$");
        document.Sections.Select(s => s.HeadingPath).Should().Equal("Top");
        document.Code().Should().BeEmpty("the block past the bound is not read");
    }

    /// <summary>What the parser reads in linear time is read whole, under the bound: a huge attribute, a huge comment, a huge run of text.</summary>
    [Theory]
    [InlineData("<p title=\"{0}\">x</p>")]
    [InlineData("<!--{0}--><p>x</p>")]
    [InlineData("<p>{0}</p>")]
    [InlineData("<p>{0}&amp;</p>")]
    public void OneHugeTokenOfAnyShape_IsReadInBoundedTime_ProvenByAGenerousMarginNotASeam(string shape)
    {
        var (document, took) = Timed("<h1>Top</h1>" + string.Format(CultureInfo.InvariantCulture, shape, new string('a', 8 * 1024 * 1024)) + "<h2>Next</h2>");

        took.Should().BeLessThan(TimeSpan.FromSeconds(20));
        document.Sections.Select(s => s.HeadingPath).Should().Equal("Top", "Top / Next");
        document.Warnings.Should().BeEmpty();
    }
}
