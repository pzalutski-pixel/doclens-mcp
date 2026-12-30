using System.Diagnostics;
using System.Text;
using FluentAssertions;

namespace DocLensMcp.Tests;

// AngleSharp reads three shapes of markup by nested calls and some in more than linear time, and
// nothing outside it can stop it inside a parse, so what it is given and what it may do are bounded.
// Text it would recurse through is not given to it, and a run of pre tags it would recurse through is
// stopped on its tokens. A parse that nests too deep, reads tags under too many open elements, puts
// too much in front of a table, merges too many attributes or copies too much text appending runs is
// stopped and the document read as paragraphs; one that makes too many nodes is read to where it
// stopped. Each case states the margin it is proved by.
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

    /// <summary>Markup of a shape the parser places in quadratic time, its unit repeated <paramref name="count"/> times.</summary>
    private static string Quadratic(string kind, int count) => kind switch
    {
        "table-p" => "<h1>T</h1><table>" + Repeat("<p>", count) + "x<h2>U</h2>",
        "table-br" => "<h1>T</h1><table>" + Repeat("<br>", count) + "<h2>U</h2>",
        "table-text-i" => "<h1>T</h1><table>" + Repeat("x<i></i>", count) + "<h2>U</h2>",
        "table-text-comment" => "<h1>T</h1><table>" + Repeat("x<!---->", count) + "<h2>U</h2>",
        "table-text-row" => "<h1>T</h1><table>" + Repeat("x<tr>", count) + "<h2>U</h2>",
        "base" => "<h1>T</h1>" + Repeat("<base>", count) + "<h2>U</h2>",
        "template-text-comment" => "<h1>T</h1><template>" + Repeat("x<!---->", count) + "</template><h2>U</h2>",
        "table-template-a" => "<h1>T</h1><table><template>" + Repeat("<a>", count) + "</template></table><h2>U</h2>",
        "adoption" => "<h1>T</h1><b><div>" + Repeat("x<!---->", count) + "</b><h2>U</h2>",
        _ => "<h1>T</h1>" + string.Concat(Enumerable.Range(0, count).Select(i => $"<{kind} a{i}>")) + "<h2>U</h2>"
    };

    private const string Fostered = $"the document puts more of its content in front of its tables than is parsed in bounded time; {AsParagraphs}";

    private const string Merged = $"the document repeats its html or body tag with more attributes than are parsed in bounded time; {AsParagraphs}";

    private const string Based = $"the document makes more base elements over more of the page than are parsed in bounded time; {AsParagraphs}";

    private const string Moved = $"the document moves more of its content from one element to another than is parsed in bounded time; {AsParagraphs}";

    /// <summary>
    /// The parser inserts what it puts in front of a table it is inside (text, a <c>p</c>, a <c>br</c>)
    /// by walking the table's parent from its first child, and adds each attribute of a repeated html or
    /// body tag by walking those already on the element. Each base element walks the page for the
    /// address it names, and a template's children are moved into its content one at a time from the
    /// first, as are the children above a misnested formatting element. Unbounded, such shapes take
    /// 8 to 51 seconds each, past a call's bound; each is refused within seconds with a warning, and a
    /// thousand of each are read.
    /// </summary>
    [Theory]
    [InlineData("table-p", 160_000, Fostered)]
    [InlineData("table-br", 200_000, Fostered)]
    [InlineData("table-text-i", 100_000, Fostered)]
    [InlineData("table-text-comment", 320_000, Fostered)]
    [InlineData("table-text-row", 160_000, Fostered)]
    [InlineData("body", 50_000, Merged)]
    [InlineData("html", 50_000, Merged)]
    [InlineData("base", 30_000, Based)]
    [InlineData("template-text-comment", 120_000, Moved)]
    [InlineData("table-template-a", 250_000, Moved)]
    [InlineData("adoption", 100_000, Moved)]
    public void AShapeTheParserPlacesInQuadraticTime_IsRefusedWithinSeconds_ProvenByAGenerousMarginNotASeam(string kind, int count, string warning)
    {
        var (document, took) = Timed(Quadratic(kind, count));

        took.Should().BeLessThan(TimeSpan.FromSeconds(5));
        document.Warnings.Should().Equal(warning);
        document.Sections.Should().OnlyContain(s => s.HeadingPath.Length == 0);
        Read(Quadratic(kind, 1_000)).Warnings.Should().BeEmpty("a page of such markup is read");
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
    /// Text broken by markup the parser drops is appended run by run, each
    /// append a copy of the whole run: 400,000 breaks would cost it minutes.
    /// Past the bound the parse is stopped, within seconds, and the document is
    /// read as paragraphs.
    /// </summary>
    [Theory]
    [InlineData("a < b ")]
    [InlineData("x</i>")]
    [InlineData("x<td>")]
    [InlineData("x<!DOCTYPE html>")]
    public void TextBrokenByStrayMarkup_IsReadAsParagraphsInBoundedTime_ProvenByAGenerousMarginNotASeam(string unit)
    {
        var (document, took) = Timed("<h1>Top</h1><p>" + Repeat(unit, 400_000));

        took.Should().BeLessThan(TimeSpan.FromSeconds(20));
        document.Warnings.Should().Equal($"the document breaks its text with more stray markup than is parsed in bounded time; {AsParagraphs}");
        Read("<h1>Top</h1><p>" + Repeat(unit, 1_000)).Warnings.Should().BeEmpty("a page of such text is read");
    }

    /// <summary>
    /// Every tag makes the parser look through the elements open above it, so
    /// the tags read, each times the elements open above it, are counted: a
    /// million under two hundred and fifty pass the bound, and the document is
    /// read as paragraphs. The count is the proof, not the clock.
    /// </summary>
    [Fact]
    public void TagsReadUnderManyOpenElements_PastTheBound_AreReadAsParagraphs()
    {
        var document = Read("<h1>Top</h1>" + Repeat("<span>", 250) + Repeat("</i>", 1_000_000));

        document.Warnings.Should().Equal($"the document reads more tags under more open elements than are parsed in bounded time; {AsParagraphs}");
        Read("<h1>Top</h1>" + Repeat("<span>", 250) + Repeat("</i>", 100_000)).Warnings.Should().BeEmpty("a hundred thousand are read");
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

    /// <summary>
    /// The call's token is looked at inside the parse, which nothing else can
    /// stop: a call that runs out a twentieth of a second into a parse of
    /// seconds stops there, in a small part of the time the whole parse takes
    /// on the same machine.
    /// </summary>
    [Fact]
    public void AParseUnderACallThatRunsOutInsideIt_Stops_ProvenByAGenerousMarginNotASeam()
    {
        var text = "<h1>Top</h1>" + Repeat("<p>x</p>", 1_000_000);
        var whole = Stopwatch.StartNew();
        new HtmlFormat().Parse(text).Warnings.Should().ContainSingle("the parse runs to the node bound");
        whole.Stop();

        using var call = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        var clock = Stopwatch.StartNew();
        var parse = () => new HtmlFormat().Parse(text, call.Token);

        parse.Should().Throw<OperationCanceledException>();
        clock.Elapsed.Should().BeLessThan(whole.Elapsed / 4, "the parse stops within a few thousand tokens of the call's end");
    }

    /// <summary>What the parser reads in linear time is read whole, under the bound: a huge attribute, a huge comment, a huge run of text.</summary>
    [Theory]
    [InlineData("<p title=\"{0}\">x</p>")]
    [InlineData("<!--{0}--><p>x</p>")]
    [InlineData("<p>{0}</p>")]
    [InlineData("<p>{0}&amp;</p>")]
    public void OneHugeTokenOfAnyShape_IsReadInBoundedTime_ProvenByAGenerousMarginNotASeam(string shape)
    {
        var (document, took) = Timed("<h1>Top</h1>" + string.Format(System.Globalization.CultureInfo.InvariantCulture, shape, new string('a', 8 * 1024 * 1024)) + "<h2>Next</h2>");

        took.Should().BeLessThan(TimeSpan.FromSeconds(20));
        document.Sections.Select(s => s.HeadingPath).Should().Equal("Top", "Top / Next");
        document.Warnings.Should().BeEmpty();
    }
}
