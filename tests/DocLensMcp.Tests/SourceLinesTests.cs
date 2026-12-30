using FluentAssertions;

namespace DocLensMcp.Tests;

/// <summary>
/// Every piece carries the lines it occupies in its file as written, before normalization moved
/// anything: line endings of any kind, runs of blank lines collapsed, blank lines at either end
/// dropped. Each expected range here was counted by hand in the file the test writes, line 1 first.
/// </summary>
public sealed class SourceLinesTests
{
    private static List<Piece> Cut(StructuredDocument document, int maxTokens = PieceCutter.DefaultMaxTokens) =>
        new PieceCutter(new PieceSizing(new ApproximateTokenCounter(), maxTokens, null, "", "test")).Cut(document, "", CancellationToken.None);

    private static (string Text, int? First, int? Last)[] Lines(IEnumerable<Piece> pieces) =>
        pieces.Select(p => (p.Text, p.Place.Lines?.First, p.Place.Lines?.Last)).ToArray();

    [Fact]
    public void TheNormalizer_SaysWhichLineOfTheFileEachOfItsLinesIs()
    {
        var origins = new List<int>();

        var text = TextNormalizer.Normalize("\r\n\r\nOne\r\n\r\n\r\nTwo  \rThree\n\n", origins);

        text.Should().Be("One\n\nTwo\nThree");
        origins.Should().Equal(new[] { 2, 3, 5, 6 }, "CR LF, CR and LF each end a line, and a collapsed run is given its first blank line");
    }

    [Fact]
    public void Markdown_WithCrLfAndCollapsedBlankLines_IsCitedByTheFilesOwnLines()
    {
        const string file = "# Title\r\n\r\n\r\n\r\nFirst line of a paragraph.\r\nIts second line.\r\n\r\n\r\n## Sub\r\n\r\nOnly sentence.   \r\n\r\n\r\n";

        var pieces = Cut(new MarkdownFormat().Parse(file));

        Lines(pieces).Should().Equal(("First line of a paragraph.\nIts second line.", 5, 6), ("Only sentence.", 11, 11));
        pieces.Select(p => (p.Place.SectionLines!.First, p.Place.SectionLines.Last)).Should().Equal(new[] { (1, 6), (9, 11) },
            "a section runs from its heading's line to its last line");
    }

    [Fact]
    public void Markdown_AfterAFrontMatter_CountsEveryLineOfTheFile()
    {
        const string file = "---\ntitle: T\n---\n\n\nBody line one.\n\n## Next\n\nMore.\n";

        var pieces = Cut(new MarkdownFormat().Parse(file));

        Lines(pieces).Should().Equal(("---\ntitle: T\n---", 1, 3), ("Body line one.", 6, 6), ("More.", 10, 10));
        pieces[1].Place.SectionLines.Should().Be(new LineRange(1, 6), "the text before the first heading starts with the front matter");
        pieces[2].Place.SectionLines.Should().Be(new LineRange(8, 10));
    }

    [Fact]
    public void Markdown_APieceCutInsideAParagraph_HasTheLinesOfItsOwnText()
    {
        const string file = "# Notes\n\nThe first sentence runs on.\nIt ends here. The second one\nstarts mid-line and ends.\n";

        var pieces = Cut(new MarkdownFormat().Parse(file), maxTokens: 10);

        Lines(pieces).Should().Equal(
            ("The first sentence runs on.", 3, 3), ("It ends here.", 4, 4), ("The second one\nstarts mid-line and ends.", 4, 5));
    }

    [Fact]
    public void PlainText_IsCitedByItsOwnLines()
    {
        const string file = "Title line\r\n\r\n\r\n\r\nThe first sentence runs on.\rIt ends here. The second one\r\nstarts mid-line and ends.\r\n";

        var pieces = Cut(new PlainTextFormat().Parse(file), maxTokens: 10);

        Lines(pieces).Should().Equal(
            ("Title line", 1, 1), ("The first sentence runs on.", 5, 5), ("It ends here.", 6, 6),
            ("The second one\nstarts mid-line and ends.", 6, 7));
    }

    /// <summary>
    /// The page's text is traced to the lines its characters stand on, whatever markup stands between:
    /// a tag split over two lines, a character reference, a list, a pre's code, a script passed over.
    /// The fence the format writes around a pre is its own and holds no line of the file.
    /// </summary>
    [Fact]
    public void Html_EachPieceIsCitedByTheLinesItsTextStandsOn()
    {
        var file = string.Join("\n",
            "<!DOCTYPE html>",                                     // 1
            "<html>",                                              // 2
            "<head><title>Guide</title></head>",                   // 3
            "<body>",                                              // 4
            "<h1>Guide</h1>",                                      // 5
            "<p>The first paragraph",                              // 6
            "spans two lines &amp; has an entity.</p>",            // 7
            "",                                                    // 8
            "<h2",                                                 // 9
            "  id=\"setup\">Setup</h2>",                           // 10
            "<ul>",                                                // 11
            "  <li>One item</li>",                                 // 12
            "  <li>Two <b>bold</b> item</li>",                     // 13
            "</ul>",                                               // 14
            "<pre><code class=\"language-sh\">make",               // 15
            "make test</code></pre>",                              // 16
            "<script>var x = \"<p>not text</p>\";</script>",       // 17
            "<p>After the script.</p>",                            // 18
            "</body>",                                             // 19
            "</html>") + "\r\n";                                   // 20

        var pieces = Cut(new HtmlFormat().Parse(file), maxTokens: 6);

        Lines(pieces).Should().Equal(
            ("Guide", 3, 3),
            ("The first paragraph", 6, 6), ("spans two lines & has an", 7, 7), ("entity.", 7, 7),
            ("- One item", 12, 12), ("- Two bold item", 13, 13), ("```sh\nmake\nmake test\n```", 15, 16), ("After the script.", 18, 18));
        pieces.Select(p => (p.HeadingPath, p.Place.SectionLines!.First, p.Place.SectionLines.Last)).Distinct().Should().Equal(
            ("", 3, 3), ("Guide", 5, 7), ("Guide / Setup", 10, 18));
    }

    /// <summary>
    /// Text a table cannot hold is put in front of it, out of the order the file has it in. Its line is
    /// never guessed: the piece that holds it has none, and the text around it keeps its own.
    /// </summary>
    [Fact]
    public void Html_TextTheParserMovedOutOfOrder_HasNoLines()
    {
        var file = string.Join("\n",
            "<p>Before.</p>",            // 1
            "<table>",                   // 2
            "<tr><td>cell</td></tr>",    // 3
            "stray text",                // 4
            "</table>",                  // 5
            "<p>After.</p>");            // 6

        var pieces = Cut(new HtmlFormat().Parse(file), maxTokens: 3);

        Lines(pieces).Should().Equal(("Before.", 1, 1), ("stray text", null, null), ("cell\n\nAfter.", 3, 6));
    }

    /// <summary>
    /// A character reference for a CR ends a line of the page's text as the normalizer ends it, so the
    /// lines after it keep their own; one for a line feed puts a line in the text the file does not have,
    /// so the text around it cannot be traced line for line, and has no lines.
    /// </summary>
    [Fact]
    public void Html_ALineBreakWrittenAsACharacterReference_IsNeverMiscounted()
    {
        Lines(Cut(new HtmlFormat().Parse("<p>One&#13;two\nthree</p>\n<p>Four.</p>")))
            .Should().Equal(("One\ntwo\nthree\n\nFour.", 1, 3));
        Lines(Cut(new HtmlFormat().Parse("<p>One&#10;two</p>\n<p>Four.</p>")))
            .Should().Equal(("One\ntwo\n\nFour.", null, null));
    }

    /// <summary>
    /// The index keeps, beside a piece's range, which line each line of its text came from, unless each is the one after the
    /// last: a run of blank lines collapsed, a paragraph that spans lines, a line the format wrote itself (a fence, the bullet
    /// of an empty item) and text that cannot be traced all come back as they were.
    /// </summary>
    [Theory]
    [InlineData("One.\nTwo.\n\nThree.\n", null, "1 2 3 4")]
    [InlineData("One.\n\n\n\nTwo.\nThree.\n", "1 0 5 6", "1 0 5 6")]
    [InlineData("<p>One <b>two\nthree</b></p>\n<ul><li>Four</li>\n<li></li></ul>", "1 2 0 3 0 0", "1 2 0 3 0 0")]
    [InlineData("<p>One.</p>\n\n\n<pre>two\nthree</pre>", null, "1 2 3 4 5 0")]
    [InlineData("<p>One.</p>\n<p>Two&#10;three.</p>\n<p>Four.</p>", "1 0 ? ? 0 3", "1 0 -1 -1 0 3")]
    public void WhichLineEachLineCameFrom_IsReadBackAsItWasWritten(string file, string? map, string lines)
    {
        var document = file[0] == '<' ? new HtmlFormat().Parse(file) : new MarkdownFormat().Parse(file);
        var piece = Cut(document).Should().ContainSingle().Which;

        piece.Place.LineMap.Should().Be(map);
        SourceLines.Read(piece.Place.Lines, piece.Place.LineMap, piece.Text.Split('\n').Length).Select(l => l.First)
            .Should().Equal(lines.Split(' ').Select(n => int.Parse(n, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void Html_APageNotParsed_IsItsOwnTextLineForLine()
    {
        var file = "<p>a</p>\r\n\r\n\r\n<!--" + string.Concat(Enumerable.Repeat("--!", HtmlTree.MaxBangs + 1)) + "-->\r\n";

        var document = new HtmlFormat().Parse(file);
        var pieces = Cut(document);

        document.Warnings.Should().ContainSingle();
        Lines(pieces).Select(l => (l.First, l.Last)).Should().Equal((1, 4));
    }
}
