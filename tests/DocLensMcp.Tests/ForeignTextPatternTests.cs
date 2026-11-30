using System.Diagnostics;
using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// No pattern over text doclens did not write can backtrack. A heading pattern such as
// `^(#{1,6})[ \t]+(.+?)[ \t]*#*[ \t]*$` runs `# a` + 10,000 spaces + `b` into its two-second bound,
// and twenty such files keep a startup load past its thirty seconds. Markdown is read by a CommonMark
// parser, held here to the same bound; the structural half of the rule is
// ArchitectureRuleTests.EveryRegexOverForeignText_IsNonBacktracking.
public sealed class ForeignTextPatternTests : IDisposable
{
    private readonly TestCorpus _handbook = TestCorpus.CopyExample("handbook");

    public void Dispose() => _handbook.Dispose();

    private static string Pathological(int spaces) => "# a" + new string(' ', spaces) + "b";

    private static StructuredDocument Read(string line) => new MarkdownFormat().Parse(line + "\n\nbody\n");

    /// <summary>
    /// A hundred thousand spaces in a heading take a linear read well under a millisecond on any
    /// machine, while a backtracking heading pattern gives up after two seconds and fails the document.
    /// The bound is a fifth of those two seconds: loose enough for a slow machine, too tight for such a pattern.
    /// </summary>
    [Fact]
    public void AHeadingWithAHundredThousandSpaces_IsReadInLinearTime_ProvenByAGenerousMarginNotASeam()
    {
        var text = Pathological(100_000) + "\n\nThe body.\n\n## Next ##\n\nMore.\n";

        var clock = Stopwatch.StartNew();
        var doc = new MarkdownFormat().Parse(text);
        clock.Stop();

        clock.Elapsed.Should().BeLessThan(TimeSpan.FromMilliseconds(400),
            "reading a line is one pass over it, whatever it holds");
        // A heading that long is no address: its line is text, and the document says so.
        doc.Title.Should().BeNull();
        doc.Sections.Select(s => s.HeadingPath).Should().Equal("", "Next");
        doc.Sections.Select(s => s.Text).Should().Equal(Pathological(100_000) + "\n\nThe body.", "More.");
        doc.Warnings.Should().Equal("the heading on line 1 is 100002 characters long; a heading may be at most 200, so it is read as text");
    }

    /// <summary>
    /// Every line is read as CommonMark reads it: the level, the text, which lines are no heading, and
    /// the fences. In particular a closing run of <c>#</c> closes only after a blank, a heading may be
    /// indented up to three spaces, and <c>#</c> followed only by a closing run is a heading with no text.
    /// </summary>
    [Theory]
    [InlineData("# Title", 1, "Title")]
    [InlineData("## Two", 2, "Two")]
    [InlineData("###### Six", 6, "Six")]
    [InlineData("#", 1, "")]
    [InlineData("# \t", 1, "")]
    [InlineData("# Title #", 1, "Title")]
    [InlineData("# Title ##  ", 1, "Title")]
    [InlineData("# Title#", 1, "Title#")]
    [InlineData("# Title # #", 1, "Title #")]
    [InlineData("# #", 1, "")]
    [InlineData("# ##", 1, "")]
    [InlineData("#  ##  ", 1, "")]
    [InlineData("# a # b", 1, "a # b")]
    [InlineData("#\tTabbed\t#\t", 1, "Tabbed")]
    [InlineData("# Trailing   ", 1, "Trailing")]
    [InlineData(" # Indented", 1, "Indented")]
    [InlineData("# é ü", 1, "é ü")]
    [InlineData("# ##x", 1, "##x")]
    [InlineData("# x##", 1, "x##")]
    [InlineData("#### x ####### ", 4, "x")]
    public void AnAtxHeading_IsReadAsCommonMarkReadsIt(string line, int level, string text)
    {
        var doc = Read(line);

        doc.Sections.Select(s => (s.HeadingPath, s.Text)).Should().Equal(new[] { (text, "body") }, $"'{line}' is a heading");
        doc.Title.Should().Be(level == 1 && text.Length > 0 ? text : null, $"'{line}' is level {level}, and a heading with no text names nothing");
    }

    /// <summary>A heading keeps the blanks inside it: the text between its markers is the heading's.</summary>
    [Fact]
    public void AHeadingWithBlanksInside_KeepsThem()
    {
        Read("## a" + new string(' ', 40) + "b").Sections.Single().HeadingPath.Should().Be("a" + new string(' ', 40) + "b");
    }

    /// <summary>A fence's language is the first word of its info string, and a fence the document never closes runs to its end.</summary>
    [Theory]
    [InlineData("```", "")]
    [InlineData("```json", "json")]
    [InlineData("``` yaml ", "yaml")]
    [InlineData("~~~", "")]
    [InlineData("~~~~ info with spaces", "info")]
    [InlineData("````\tx", "x")]
    [InlineData("~~~`", "`")]
    [InlineData("~~~~~~~~", "")]
    public void AFence_IsReadAsCommonMarkReadsIt(string line, string language)
    {
        Read(line).CodeBlocks.Select(b => (b.Language, b.Content, b.Closed)).Should().Equal(new[] { (language, "\nbody", false) },
            $"'{line}' opens a fence the document never closes");
    }

    /// <summary>Seven <c>#</c>, a <c>#</c> with no blank after it, two backticks or tildes, and a backtick fence whose info string holds a backtick are text, as are plain text and an empty line.</summary>
    [Theory]
    [InlineData("####### Seven")]
    [InlineData("#NoSpace")]
    [InlineData("``")]
    [InlineData("~~")]
    [InlineData("`~~")]
    [InlineData("``` ```")]
    [InlineData("plain text")]
    [InlineData("")]
    public void ALineThatIsNeither_IsText(string line)
    {
        var doc = Read(line);

        doc.Sections.Should().OnlyContain(s => s.HeadingPath.Length == 0, $"'{line}' is no heading");
        doc.CodeBlocks.Should().BeEmpty($"'{line}' is no fence");
    }

    /// <summary>
    /// A load of files each holding a heading of ten thousand spaces reads every one and answers with
    /// nothing failed, where a backtracking heading pattern would spend two seconds on each and fail it.
    /// </summary>
    [Fact]
    public async Task FilesWithPathologicalHeadings_AllLoad_AndNoneFails()
    {
        for (var i = 0; i < 5; i++)
            _handbook.WriteSource($"slow/s{i}.md", Pathological(10_000) + $"\n\nBody {i}.\n");
        using var tools = new TestTools(_handbook.Config, () => TestCorpus.FixedNow);

        var load = TestCorpus.Data(await tools.LoadCorpusAsync(_handbook.Root, null, CancellationToken.None));

        load["sync"]!["sourcesFailed"]!.Value<int>().Should().Be(0);
        load["sync"]!["sourcesAdded"]!.Value<int>().Should().Be(9, "the handbook's four files and the five slow ones");
        tools.Store.Scalar<int>("SELECT count(*) FROM units WHERE source_id LIKE 'slow/%' AND heading_path = '' AND text LIKE '%Body %'")
            .Should().Be(5, "a heading ten thousand characters long is read as text");
    }
}
