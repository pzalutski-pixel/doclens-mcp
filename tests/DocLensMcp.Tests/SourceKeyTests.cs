using FluentAssertions;

namespace DocLensMcp.Tests;

// The readable address of source context: source-id#Heading / Sub@start-end, or source-id:first-last
// for lines of the file. Every piece a search answers carries one, and `get` has to resolve it back,
// so formatting a parsed key must give back the key, whatever its shape.
public class SourceKeyTests
{
    [Theory]
    [InlineData("docs/a.md")]
    [InlineData("docs/a.md#H1 / H2")]
    [InlineData("docs/a.md#H1@3-9")]
    [InlineData("docs/a.md@3-9")]
    [InlineData("docs/a.md:3-9")]
    [InlineData("docs/a.md:7")]
    public void Parse_Then_Format_RoundTrips(string key)
    {
        SourceKey.Parse(key).Format().Should().Be(key);
    }

    /// <summary>
    /// A source id, a colon and a line number, or two joined by a hyphen, names lines of the file; a colon after a
    /// heading is the heading's, and a key with a span or with anything but plain numbers after its colon is no line key.
    /// </summary>
    [Fact]
    public void Parse_ALineKey_AndWhatIsNoLineKey()
    {
        var range = SourceKey.Parse("docs/a.md:120-140");
        (range.SourceId, range.HeadingPath, range.Lines).Should().Be(("docs/a.md", null, new LineRange(120, 140)));
        SourceKey.Parse("docs/a.md:7").Lines.Should().Be(new LineRange(7, 7));
        SourceKey.Parse("C:/corpus/docs/a.md:2-3").SourceId.Should().Be("C:/corpus/docs/a.md", "only the last colon can open the lines");
        SourceKey.Parse("docs/a.md:9-2").Lines.Should().Be(new LineRange(9, 2), "whether the lines name any of the file is for get to say");

        var heading = SourceKey.Parse("docs/a.md#Steps: 1-2");
        (heading.HeadingPath, heading.Lines).Should().Be(("Steps: 1-2", null));
        SourceKey.Parse("docs/a.md:3-5@0-4").Lines.Should().BeNull("a span is of a text, not of lines");
        SourceKey.Parse("docs/a.md:x").Should().Be(new SourceKey("docs/a.md:x", null, null, null));
        SourceKey.Parse("docs/a.md:+3").Lines.Should().BeNull();
        SourceKey.Parse("docs/a.md:1-2-3").Lines.Should().BeNull();
        SourceKey.Parse("C:/corpus/docs/a.md").Lines.Should().BeNull("a drive's colon opens no lines");
    }

    [Fact]
    public void Parse_APlainSourceId()
    {
        var key = SourceKey.Parse("docs/a.md");

        key.SourceId.Should().Be("docs/a.md");
        key.HeadingPath.Should().BeNull();
        key.SpanStart.Should().BeNull();
        key.SpanEnd.Should().BeNull();
    }

    [Fact]
    public void Parse_AHeadingPathKeepsItsInnerSlashes()
    {
        var key = SourceKey.Parse("docs/a.md#H1 / H2");

        key.SourceId.Should().Be("docs/a.md");
        key.HeadingPath.Should().Be("H1 / H2", "the path separator is part of the fragment, not a delimiter");
        key.SpanStart.Should().BeNull();
        key.SpanEnd.Should().BeNull();
    }

    [Fact]
    public void Parse_AHeadingWithASpan()
    {
        var key = SourceKey.Parse("docs/a.md#H1@3-9");

        key.SourceId.Should().Be("docs/a.md");
        key.HeadingPath.Should().Be("H1");
        key.SpanStart.Should().Be(3);
        key.SpanEnd.Should().Be(9);
    }

    [Fact]
    public void Parse_ASpanWithoutAHeading()
    {
        var key = SourceKey.Parse("docs/a.md@3-9");

        key.SourceId.Should().Be("docs/a.md");
        key.HeadingPath.Should().BeNull();
        key.SpanStart.Should().Be(3);
        key.SpanEnd.Should().Be(9);
    }

    [Fact]
    public void Parse_TheRealFixtureKey()
    {
        var key = SourceKey.Parse("docs/scheduler.md#Job Scheduler / Retries@0-45");

        key.SourceId.Should().Be("docs/scheduler.md");
        key.HeadingPath.Should().Be("Job Scheduler / Retries");
        key.SpanStart.Should().Be(0);
        key.SpanEnd.Should().Be(45);
        key.Format().Should().Be("docs/scheduler.md#Job Scheduler / Retries@0-45");
    }

    [Fact]
    public void Parse_NormalizesBackslashesAndALeadingSlash()
    {
        SourceKey.Parse(@"docs\a.md").SourceId.Should().Be("docs/a.md");
        SourceKey.Parse("/docs/a.md").SourceId.Should().Be("docs/a.md");
        SourceKey.Parse(@"\docs\sub\a.md#H1").SourceId.Should().Be("docs/sub/a.md");
        SourceKey.Parse(@"docs\a.md").Format().Should().Be("docs/a.md");
        SourceKey.Parse(@"docs\a.md#H1@3-9").Format().Should().Be("docs/a.md#H1@3-9");
    }

    [Fact]
    public void Parse_LeavesANonNumericAtSuffixInsideTheHeading()
    {
        var key = SourceKey.Parse("docs/a.md#Cost@budget-alpha");

        key.SourceId.Should().Be("docs/a.md");
        key.HeadingPath.Should().Be("Cost@budget-alpha");
        key.SpanStart.Should().BeNull();
        key.SpanEnd.Should().BeNull();
        key.Format().Should().Be("docs/a.md#Cost@budget-alpha");
    }

    /// <summary>A heading path ending in @ and a positive number names that piece under the path.</summary>
    [Fact]
    public void Parse_AOnePartAtSuffix_IsThePiecesPosition()
    {
        var key = SourceKey.Parse("docs/a.md#H1 / H2@3");

        key.HeadingPath.Should().Be("H1 / H2");
        key.Position.Should().Be(3);
        key.SpanStart.Should().BeNull("'3' is not a start-end pair");
        key.SpanEnd.Should().BeNull();
        key.Format().Should().Be("docs/a.md#H1 / H2@3");
    }

    /// <summary>The text before a document's first heading has the empty path, so its pieces are keyed by position alone.</summary>
    [Fact]
    public void Parse_APositionUnderTheEmptyPath()
    {
        var key = SourceKey.Parse("docs/a.md#@2");

        key.HeadingPath.Should().Be("");
        key.Position.Should().Be(2);
        new SourceKey("docs/a.md", "", null, null) { Position = 2 }.Format().Should().Be("docs/a.md#@2");
        new SourceKey("docs/a.md", null, null, null) { Position = 2 }.Format().Should().Be("docs/a.md#@2",
            "a position is always written after a fragment, so a source id ending in @ and a number stays a source id");
    }

    /// <summary>A piece key with a span names a range inside that piece; only a positive number written plainly is a position.</summary>
    [Fact]
    public void Parse_APositionAndASpan_AndWhatIsNoPosition()
    {
        var both = SourceKey.Parse("docs/a.md#H1@2@0-4");
        (both.HeadingPath, both.Position, both.SpanStart, both.SpanEnd).Should().Be(("H1", 2, 0, 4));
        both.Format().Should().Be("docs/a.md#H1@2@0-4");

        SourceKey.Parse("docs/a.md#H1@0").Position.Should().BeNull("positions count from 1");
        SourceKey.Parse("docs/a.md#H1@0").HeadingPath.Should().Be("H1@0");
        SourceKey.Parse("docs/a.md#H1@+2").HeadingPath.Should().Be("H1@+2");
        SourceKey.Parse("docs/build@2").SourceId.Should().Be("docs/build@2", "a position is read only after a #");
    }

    [Fact]
    public void Parse_TrimsTheKeyAndTheHeading()
    {
        var key = SourceKey.Parse("  docs/a.md#  H1 / H2  ");

        key.SourceId.Should().Be("docs/a.md");
        key.HeadingPath.Should().Be("H1 / H2");
        key.Format().Should().Be("docs/a.md#H1 / H2");
    }

    [Fact]
    public void Format_OmitsAHalfSpecifiedSpan()
    {
        new SourceKey("docs/a.md", "H1", 3, null).Format().Should().Be("docs/a.md#H1");
        new SourceKey("docs/a.md", "H1", null, 9).Format().Should().Be("docs/a.md#H1");
        new SourceKey("docs/a.md", null, 3, 9).Format().Should().Be("docs/a.md@3-9");
        new SourceKey("docs/a.md", "", null, null).Format().Should().Be("docs/a.md#",
            "an empty heading path is still a fragment, not a missing one");
    }

    /// <summary>
    /// A path and a heading may each hold a #, so a key is read every way it can be, in the order get tries them: lines
    /// of a file, the key whole as a source id, then cut at each #, the longest source id first.
    /// </summary>
    [Fact]
    public void Readings_CutAKeyAtEachHash_TheLongestSourceIdFirst()
    {
        var readings = SourceKey.Readings("C#/a.md#C# notes@2").ToList();

        readings.Select(r => r.SourceId).Should().Equal("C#/a.md#C# notes@2", "C#/a.md#C", "C#/a.md", "C");
        (readings[2].HeadingPath, readings[2].Position).Should().Be(("C# notes", 2));
        readings[2].Format().Should().Be("C#/a.md#C# notes@2");

        var lines = SourceKey.Readings("C#/a.md:3-4").ToList();
        (lines[0].SourceId, lines[0].Lines).Should().Be(("C#/a.md", new LineRange(3, 4)));
        lines.Skip(1).Select(r => r.SourceId).Should().Equal("C#/a.md:3-4", "C");
        SourceKey.Readings("issue #12.md@0-4").First().Should().Be(new SourceKey("issue #12.md", null, 0, 4));
        SourceKey.Readings("../x.md#H").Should().BeEmpty("no reading of a source id with a '..' segment names a document");
    }

    [Fact]
    public void NormalizeSourceId_TrimsFoldsSeparatorsAndDropsALeadingSlash()
    {
        SourceKey.NormalizeSourceId("  docs/a.md  ").Should().Be("docs/a.md");
        SourceKey.NormalizeSourceId(@" \docs\a.md ").Should().Be("docs/a.md");
        SourceKey.NormalizeSourceId("///docs/a.md").Should().Be("docs/a.md");
        SourceKey.NormalizeSourceId("docs/a.md").Should().Be("docs/a.md", "an already-canonical id is untouched");
    }
}
