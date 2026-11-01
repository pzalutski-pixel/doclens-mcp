using System.Text;
using FluentAssertions;

namespace DocLensMcp.Tests;

/// <summary>
/// One format per standard content type, independent of where the text came from. In Markdown the
/// heading path is the section's address, the heading line is never body text, fenced code is text,
/// and a headingless document is one section, which the cutter cuts like any other. Every span must
/// slice its section back out of the document, the one property the whole index rests on.
/// </summary>
public class FormatTests
{
    private static StructuredDocument Md(string text) => new MarkdownFormat().Parse(text);

    private static StructuredDocument Html(string text) => new HtmlFormat().Parse(text);

    private static StructuredDocument Txt(string text) => new PlainTextFormat().Parse(text);

    /// <summary>Builds already-canonical text: LF joins, no trailing spaces, no double blanks.</summary>
    private static string Doc(params string[] lines) => string.Join("\n", lines);

    /// <summary>The fixture document, normalized, read once from a throwaway temp copy so no test reads the source tree.</summary>
    private static readonly string _schedulerFixture = ReadSchedulerFixture();

    private static string ReadSchedulerFixture()
    {
        using var corpus = TestCorpus.Copy();
        return TextNormalizer.Normalize(File.ReadAllText(corpus.SourcePath("docs/scheduler.md")));
    }

    [Fact]
    public void Constants_AreTheDocumentedOnes()
    {
        Section.PathSeparator.Should().Be(" / ");
        PieceCutter.DefaultMaxTokens.Should().Be(400);
    }

    [Fact]
    public void TheRegistry_HoldsTheThreeStandardTypesAndNoVendorEncoding()
    {
        var registry = Composition.Formats();
        registry.ContentTypes.Should().Equal("text/markdown", "text/plain", "text/html");
        registry.Supports("text/markdown").Should().BeTrue();
        registry.Supports("application/octet-stream").Should().BeFalse();
        registry.For("text/html").Should().BeOfType<HtmlFormat>();
        var unknown = () => registry.For("application/pdf");
        unknown.Should().Throw<InvalidOperationException>()
            .WithMessage("No format is registered for content type 'application/pdf'");
    }

    // ---- Markdown ----------------------------------------------------------

    [Fact]
    public void Markdown_NestedHeadings_JoinWithSlashAndAPeerHeadingResetsThePath()
    {
        var doc = Md(Doc("# A", "", "a", "", "## B", "", "b", "", "### C", "", "c", "", "## D", "", "d"));

        doc.Sections.Select(u => u.HeadingPath).Should().Equal("A", "A / B", "A / B / C", "A / D");
        doc.Sections.Select(u => u.Text).Should().Equal("a", "b", "c", "d");
    }

    [Fact]
    public void Markdown_TheHeadingLine_IsNotPartOfTheSectionText()
    {
        var section = Md(Doc("# Job Scheduler", "", "The scheduler assigns jobs to workers.")).Sections.Single();

        section.HeadingPath.Should().Be("Job Scheduler");
        section.Text.Should().Be("The scheduler assigns jobs to workers.");
        section.Text.Should().NotContain("#", "renaming a heading must not change the body hash");
    }

    [Fact]
    public void Markdown_ANonEmptyPreamble_BecomesASectionWithAnEmptyHeadingPath()
    {
        var sections = Md(Doc("Intro sentence.", "", "# A", "", "body")).Sections;

        sections.Should().HaveCount(2);
        sections[0].HeadingPath.Should().Be("");
        sections[0].Text.Should().Be("Intro sentence.");
        sections[1].HeadingPath.Should().Be("A");
        sections[1].Text.Should().Be("body");
    }

    [Fact]
    public void Markdown_AnEmptyPreamble_ProducesNoSection()
    {
        var sections = Md(Doc("# A", "", "body")).Sections;

        sections.Should().HaveCount(1, "the text before the first heading is empty, so there is nothing to address");
        sections[0].HeadingPath.Should().Be("A");
        sections[0].Text.Should().Be("body");
    }

    [Fact]
    public void Markdown_AHeadingWithNoBody_StillProducesASectionWithEmptyText()
    {
        var sections = Md(Doc("# A", "## B", "", "b")).Sections;

        sections.Should().HaveCount(2);
        sections[0].HeadingPath.Should().Be("A");
        sections[0].Text.Should().Be("", "a container heading holds no prose of its own");
        // "# A" is 3 chars, so line 1 begins at offset 4 and the empty body is the empty range there.
        sections[0].CharStart.Should().Be(4);
        sections[0].CharEnd.Should().Be(4);
        sections[1].HeadingPath.Should().Be("A / B");
        sections[1].Text.Should().Be("b");
    }

    [Fact]
    public void Markdown_HeadingsInsideBacktickFences_AreText()
    {
        var doc = Md(Doc("# A", "", "```", "# NotAHeading", "```", "", "## B", "", "body"));

        doc.Sections.Select(u => u.HeadingPath).Should().Equal("A", "A / B");
        doc.Sections[0].Text.Should().Be("```\n# NotAHeading\n```");
        doc.Sections[1].Text.Should().Be("body");
        doc.CodeBlocks.Single().Content.Should().Be("# NotAHeading", "the fence is still recorded as a block");
        doc.CodeBlocks.Single().Language.Should().Be("");
    }

    [Fact]
    public void Markdown_HeadingsInsideTildeFences_AreText()
    {
        var doc = Md(Doc("# A", "", "~~~", "## NotAHeading", "~~~", "", "## B", "", "body"));

        doc.Sections.Select(u => u.HeadingPath).Should().Equal("A", "A / B");
        doc.Sections[0].Text.Should().Be("~~~\n## NotAHeading\n~~~");
        doc.Sections[1].Text.Should().Be("body");
    }

    [Fact]
    public void Markdown_CharOffsets_AreExactWhenTheBodyStartsRightAfterTheHeading()
    {
        var text = Doc("# A", "body", "## B", "more");
        text.Length.Should().Be(18, "3 + 1 + 4 + 1 + 4 + 1 + 4");
        var sections = Md(text).Sections;

        // "# A" occupies 0..2 and its newline 3, so "body" runs from 4 to 8.
        sections[0].CharStart.Should().Be(4);
        sections[0].CharEnd.Should().Be(8);
        text[sections[0].CharStart..sections[0].CharEnd].Should().Be("body");
        // "## B" occupies 9..12 and its newline 13, so "more" runs from 14 to the end at 18.
        sections[1].CharStart.Should().Be(14);
        sections[1].CharEnd.Should().Be(18);
        text[sections[1].CharStart..sections[1].CharEnd].Should().Be("more");
    }

    [Fact]
    public void Markdown_CharOffsets_SliceBackToTheSectionTextExactly()
    {
        var doc = Md(_schedulerFixture);

        doc.Sections.Should().HaveCount(4);
        foreach (var section in doc.Sections)
        {
            doc.NormalizedText[section.CharStart..section.CharEnd].Should().Be(section.Text,
                $"section '{section.HeadingPath}' must slice back out of the document it came from");
        }

        // A span one character off must not slice to the text, or the check above proves nothing.
        var first = doc.Sections[0];
        doc.NormalizedText[(first.CharStart + 1)..first.CharEnd].Should().NotBe(first.Text,
            "an off-by-one span must not still pass; the spans are exact, not approximate");
    }

    [Fact]
    public void Markdown_DuplicateHeadingPaths_AreBothKeptInOrder()
    {
        var sections = Md(Doc("# A", "", "first", "", "# A", "", "second")).Sections;

        sections.Should().HaveCount(2, "a repeated heading is two sections, not one");
        sections.Select(u => u.HeadingPath).Should().Equal("A", "A");
        sections.Select(u => u.Text).Should().Equal("first", "second");
    }

    [Fact]
    public void Markdown_NoHeadings_IsOneSectionOfTheWholeText()
    {
        var p1 = new string('a', 900);
        var p2 = new string('b', 900);
        var p3 = new string('c', 900);
        var text = TextNormalizer.Normalize(p1 + "\n\n" + p2 + "\n\n" + p3);
        text.Length.Should().Be(2704, "3 * 900 plus two 2-char blank-line separators");

        var section = Md(text).Sections.Single();

        section.HeadingPath.Should().Be("");
        section.Text.Should().Be(text);
        section.CharStart.Should().Be(0);
        section.CharEnd.Should().Be(2704);
        section.HeadingStart.Should().Be(-1, "the text before any heading has no heading of its own");
    }

    [Fact]
    public void Markdown_NoHeadings_ASingleParagraphIsASingleSection()
    {
        const string text = "Just one paragraph.";
        var sections = Md(text).Sections;

        sections.Should().HaveCount(1);
        sections[0].HeadingPath.Should().Be("");
        sections[0].Text.Should().Be("Just one paragraph.");
        sections[0].CharStart.Should().Be(0);
        sections[0].CharEnd.Should().Be(19, "'Just one paragraph.' is 19 chars");
    }

    [Fact]
    public void Markdown_AnEmptyDocument_HasNoSections()
    {
        var doc = Md("");
        doc.Sections.Should().BeEmpty();
        doc.CodeBlocks.Should().BeEmpty();
        doc.Title.Should().BeNull();
        doc.NormalizedText.Should().BeEmpty();
    }

    [Fact]
    public void Markdown_Title_IsTheFirstLevelOneHeading()
    {
        Md(Doc("# Job Scheduler", "", "body", "", "# Second")).Title.Should().Be("Job Scheduler");
        Md(Doc("## Only H2", "", "body")).Title.Should().BeNull();
        Md(Doc("Prose only.", "", "More prose.")).Title.Should().BeNull();
        Md("").Title.Should().BeNull();
        // A trailing run of '#' is closing punctuation, not part of the title.
        Md("# Job Scheduler #").Title.Should().Be("Job Scheduler");
        // An H2 before the first H1 does not win.
        Md(Doc("## Sub", "", "# Real")).Title.Should().Be("Real");
    }

    [Fact]
    public void Markdown_Title_IgnoresAHeadingInsideAFence()
    {
        Md(Doc("```", "# Fenced", "```", "", "# Real")).Title.Should().Be("Real");
        Md(Doc("```", "# Fenced", "```")).Title.Should().BeNull();
    }

    /// <summary>A fence may be indented up to three spaces, as CommonMark allows, and closes indented or not; four spaces is no fence.</summary>
    [Fact]
    public void Markdown_AFenceIndentedUpToThreeSpaces_IsAFence()
    {
        Md(Doc("   ```doclens", "   { \"declare\": \"x\" }", " ```", "", "# Real")).CodeBlocks.Should().ContainSingle()
            .Which.Language.Should().Be("doclens");
        Md(Doc("  ~~~", "# Fenced", "~~~", "", "# Real")).Title.Should().Be("Real");
        Md(Doc("    ```", "# Outside", "    ```")).CodeBlocks.Should().BeEmpty();
    }

    [Fact]
    public void Markdown_SchedulerFixture_SplitsIntoTheFourDocumentedSections()
    {
        var doc = Md(_schedulerFixture);

        doc.Sections.Select(u => u.HeadingPath).Should().Equal(
            "Job Scheduler",
            "Job Scheduler / Reordering",
            "Job Scheduler / Priorities",
            "Job Scheduler / Retries");
        doc.Sections[0].Text.Should().Be("The scheduler assigns jobs to workers.");
        doc.Sections[1].Text.Should().Be(
            "A re-ordered job finishes its current step before rerouting.\nReordering never cancels a running step.");
        doc.Sections[2].Text.Should().Be("Jobs are scheduled strictly by priority; ties break by submission time.");
        doc.Sections[3].Text.Should().Be("A failed step is retried at most three times.");
        doc.Sections[3].Text.Length.Should().Be(45, "the @0-45 span the pipeline tests lock covers the whole sentence");
        doc.Title.Should().Be("Job Scheduler");
    }

    [Fact]
    public void Markdown_ACodeBlock_CarriesItsLanguageAndTheSectionItSitsIn()
    {
        var doc = Md(Doc("# A", "", "## B", "", "```doclens", "{ }", "```", "", "after"));

        var block = doc.CodeBlocks.Single();
        block.Language.Should().Be("doclens");
        block.HeadingPath.Should().Be("A / B");
        block.Content.Should().Be("{ }");
        block.Closed.Should().BeTrue();
        doc.NormalizedText[block.CharStart..block.CharEnd].Should().Be(block.Content);
    }

    [Fact]
    public void Markdown_AFenceTheDocumentNeverCloses_IsRecordedAsUnclosed()
    {
        var doc = Md(Doc("# A", "", "```doclens", "{ }"));

        doc.CodeBlocks.Single().Closed.Should().BeFalse();
        doc.CodeBlocks.Single().Content.Should().Be("{ }");
    }

    // ---- plain text --------------------------------------------------------

    [Fact]
    public void PlainText_IsOneSection()
    {
        var p1 = new string('a', 900);
        var p2 = new string('b', 900);
        var p3 = new string('c', 900);
        var doc = Txt(p1 + "\n\n" + p2 + "\n\n" + p3);

        doc.Sections.Should().ContainSingle("plain text has no headings, exactly as a Markdown file with none");
        doc.Sections[0].Text.Should().Be(p1 + "\n\n" + p2 + "\n\n" + p3);
        doc.CodeBlocks.Should().BeEmpty("plain text holds no code blocks");
        doc.NormalizedText[doc.Sections[0].CharStart..doc.Sections[0].CharEnd].Should().Be(doc.Sections[0].Text);
    }

    [Fact]
    public void PlainText_TheTitle_IsAFirstLineStandingAlone()
    {
        Txt("Release notes\n\nWe shipped the thing.").Title.Should().Be("Release notes");
        Txt("Two lines\nin one paragraph.\n\nMore.").Title.Should().BeNull("the first paragraph is not one line");
        Txt("Only one paragraph, one line.").Title.Should().Be("Only one paragraph, one line.");
        Txt("").Title.Should().BeNull();
        Txt("").Sections.Should().BeEmpty();
    }

    /// <summary>
    /// A text file that does not wrap its lines holds each paragraph on one line, so a first line standing alone is a
    /// title only when it is as short as a title: at most 120 characters.
    /// </summary>
    [Fact]
    public void PlainText_AFirstLineLongerThanATitle_IsText()
    {
        var title = new string('t', PlainTextFormat.MaxTitleChars);
        Txt(title + "\n\nBody.").Title.Should().Be(title);
        Txt(title + "x\n\nBody.").Title.Should().BeNull("a line of 121 characters is a paragraph, not a title");
        var paragraph = string.Join(' ', Enumerable.Repeat("contractor sponsor policy", 2000));
        Txt(paragraph).Title.Should().BeNull("a whole unwrapped paragraph is never a title");
        Txt(paragraph).Sections.Should().ContainSingle().Which.Text.Should().Be(paragraph, "the line stays in the body");
    }

    // ---- HTML --------------------------------------------------------------

    [Fact]
    public void Html_HeadingsAndPreBlocks_BecomeSectionsAndCodeBlocks()
    {
        var doc = Html("""
            <html><head><style>h1 { color: red }</style><script>alert("no")</script></head>
            <body><h1>Scheduler</h1><p>The scheduler assigns jobs.</p>
            <h2>Retries</h2><p>A failed step is retried at most three times.</p>
            <ul><li>First</li><li>Second &amp; last</li></ul>
            <pre><code class="language-doclens">{ "declare": "queue" }</code></pre></body></html>
            """);

        doc.Title.Should().Be("Scheduler");
        doc.Sections.Select(s => s.HeadingPath).Should().Equal("Scheduler", "Scheduler / Retries");
        doc.Sections[0].Text.Should().Be("The scheduler assigns jobs.");
        doc.Sections[1].Text.Should().Be(
            "A failed step is retried at most three times.\n\n- First\n- Second & last\n\n```doclens\n{ \"declare\": \"queue\" }\n```");
        doc.NormalizedText.Should().NotContain("alert", "script is dropped, not read as text");
        doc.NormalizedText.Should().NotContain("color: red", "style is dropped too");

        var block = doc.CodeBlocks.Single();
        block.Language.Should().Be("doclens");
        block.Content.Should().Be("{ \"declare\": \"queue\" }");
        block.HeadingPath.Should().Be("Scheduler / Retries");
        doc.NormalizedText[block.CharStart..block.CharEnd].Should().Be(block.Content);

        foreach (var section in doc.Sections)
            doc.NormalizedText[section.CharStart..section.CharEnd].Should().Be(section.Text);
    }

    [Fact]
    public void Html_WithNoHeadings_FallsBackToParagraphGroups()
    {
        var doc = Html("<p>One.</p><p>Two.</p>");

        doc.Title.Should().BeNull();
        doc.Sections.Should().ContainSingle();
        doc.Sections[0].HeadingPath.Should().Be("");
        doc.Sections[0].Text.Should().Be("One.\n\nTwo.");
    }

    [Fact]
    public void Html_MalformedMarkup_IsReadAsFarAsItGoes_AndNeverThrows()
    {
        var doc = Html("<h1>Title</h1><p>body <b>bold<br>next <!-- never closed");

        doc.Title.Should().Be("Title");
        doc.Sections.Single().Text.Should().Be("body bold\nnext",
            "a paragraph the document never closes still ends at the end of it, "
            + "and a comment that never ends is stepped over rather than read as text");
        doc.NormalizedText[doc.Sections[0].CharStart..doc.Sections[0].CharEnd].Should().Be(doc.Sections[0].Text);
    }

    /// <summary>
    /// HTML from disk need not be well formed, and the scanner must never throw on it, so it is fed
    /// two hundred and twenty random strings from a markup-heavy alphabet and every one must come back as a document.
    /// </summary>
    [Fact]
    public void Html_NeverThrows_OnRandomInput()
    {
        var random = new Random(20260919);
        var alphabet = "<>/\"'=&; \n\tabcABC!-[]pre code h1 h6 script style?!".ToCharArray();
        var format = new HtmlFormat();
        var withHeading = 0;

        for (var i = 0; i < 220; i++)
        {
            var length = random.Next(0, 400);
            var sb = new StringBuilder(length);
            // Twenty of the inputs open with a heading the scanner must find:
            // "it never threw" is satisfied by a reader that returns nothing at
            // all, so the fuzz has to prove structure survives the noise too.
            var seeded = i >= 200;
            if (seeded)
                sb.Append("<h1>x</h1>");
            for (var c = 0; c < length; c++)
                sb.Append(alphabet[random.Next(alphabet.Length)]);
            var input = sb.ToString();

            var parse = () => format.Parse(input);
            var doc = parse.Should().NotThrow($"input {i} must not throw: {input}").Subject;
            if (seeded)
            {
                withHeading++;
                doc.Sections.Select(section => section.HeadingPath).Should().Contain("x",
                    $"input {i} opens with <h1>x</h1>, so the document has a section addressed 'x': {input}");
            }
            foreach (var section in doc.Sections)
            {
                doc.NormalizedText[section.CharStart..section.CharEnd].Should().Be(section.Text,
                    $"input {i} produced a span that does not slice back");
            }
        }

        withHeading.Should().Be(20, "the seeded cases must actually have been checked");
    }

    // ---- what a format could not read --------------------------------------

    /// <summary>
    /// A comment the document never closes swallows the rest of the file. A
    /// format never throws on content, so the only honest thing left is to say
    /// what was lost and where.
    /// </summary>
    [Fact]
    public void Html_AnUnterminatedComment_IsStatedAsAWarning()
    {
        var doc = Html("<h1>Title</h1><p>Kept.</p><!-- from here on, nothing");

        doc.Sections.Single().Text.Should().Be("Kept.");
        doc.Warnings.Should().Equal(
            "unterminated comment at offset 26; the rest of the document was ignored");

        Html("<h1>Title</h1><!-- closed --><p>Kept.</p>").Warnings.Should().BeEmpty(
            "a comment the document closes costs nothing");
        Md("# A\n\nbody").Warnings.Should().BeEmpty("Markdown has nothing it cannot read");
        Txt("body").Warnings.Should().BeEmpty();
    }

    // ---- a heading is a label ----------------------------------------------

    /// <summary>
    /// A heading is an address, so a heading over 200 characters is text: the line is read as text of
    /// the section above it, with a warning, rather than cut to an address no caller wrote.
    /// </summary>
    [Fact]
    public void Headings_LongerThanTwoHundredCharacters_AreText_InBothFormats()
    {
        Section.MaxHeadingChars.Should().Be(200);
        var shouted = new string('h', 260);

        var markdown = Md("# " + shouted + "\n\nbody\n\n## Child\n\nmore");
        markdown.Sections.Select(s => (s.HeadingPath, s.Text)).Should().Equal(("", "# " + shouted + "\n\nbody"), ("Child", "more"));
        markdown.Title.Should().BeNull("a line that is no heading names no document");
        markdown.Warnings.Should().Equal("the heading on line 1 is 260 characters long; a heading may be at most 200, so it is read as text");

        var html = Html("<h1>" + shouted + "</h1><p>body</p><h2>Child</h2><p>more</p>");
        html.Sections.Select(s => (s.HeadingPath, s.Text)).Should().Equal(("", shouted + "\n\nbody"), ("Child", "more"));
        html.Warnings.Should().Equal("a heading is 260 characters long; a heading may be at most 200, so it is read as text");

        var atTheLimit = new string('h', 200);
        Md("# " + atTheLimit + "\n\nbody").Sections[0].HeadingPath.Should().Be(atTheLimit,
            "the rule is over the limit, not at it");
    }

    // ---- one cut for every format -----------------------------------------

    /// <summary>
    /// A document with no addresses of its own is one section in every format, and one piece of code
    /// cuts it: Markdown without headings, plain text and HTML without headings come out as the same
    /// pieces, and a second copy is how they would stop agreeing.
    /// </summary>
    [Fact]
    public void EveryFormatWithoutHeadings_IsCutIntoTheSamePieces()
    {
        var text = new string('a', 900) + "\n\n" + new string('b', 900) + "\n\n" + new string('c', 900);
        var cutter = new PieceCutter(PieceSizing.Approximate);
        string[] Pieces(StructuredDocument document) =>
            cutter.Cut(document, "", CancellationToken.None).Select(p => p.Text).ToArray();

        var markdown = Pieces(Md(text));

        markdown.Should().Equal(new[] { new string('a', 900), new string('b', 900), new string('c', 900) },
            "900 characters are 225 tokens, so no two paragraphs fit in one 400-token piece");
        Pieces(Txt(text)).Should().Equal(markdown);
        Pieces(Html("<p>" + new string('a', 900) + "</p><p>" + new string('b', 900) + "</p><p>"
            + new string('c', 900) + "</p>")).Should().Equal(markdown);
    }

    // ---- ordered lists ------------------------------------------------------

    /// <summary>
    /// An ordered list is numbered. A reader who is told "do these three things
    /// in order" and shown three identical bullets has been told something
    /// else, and a section quoted out of step two would lose which step it was.
    /// </summary>
    [Fact]
    public void Html_AnOrderedList_IsNumbered_AndABulletListIsNot()
    {
        Html("<h1>A</h1><ol><li>First</li><li>Second</li><li>Third</li></ol>")
            .Sections.Single().Text.Should().Be("1. First\n2. Second\n3. Third");

        Html("<h1>A</h1><ul><li>First</li><li>Second</li></ul>")
            .Sections.Single().Text.Should().Be("- First\n- Second");

        // A second list starts its own numbering.
        Html("<h1>A</h1><ol><li>One</li></ol><p>Then</p><ol><li>One again</li></ol>")
            .Sections.Single().Text.Should().Be("1. One\n\nThen\n\n1. One again");
    }

    // ---- ordinals ------------------------------------------------------------

    /// <summary>
    /// Sections come back in document order, so a section's position in the list
    /// is its ordinal: the index the store writes and every answer that lists a
    /// document's units is ordered by. Nothing sorts them afterwards.
    /// </summary>
    [Fact]
    public void Ordinals_AreZeroBasedAndInDocumentOrder()
    {
        var doc = Md(Doc("# A", "", "a", "", "## B", "", "b", "", "### C", "", "c", "", "## D", "", "d"));

        doc.Sections.Select(section => section.CharStart).Should().BeInAscendingOrder(
            "the ordinal a section is stored under is its index here, so the list is the document's own order");
        doc.Sections.Select(section => section.CharStart).Should().OnlyHaveUniqueItems();
        doc.Sections[0].CharStart.Should().Be(5, "'# A' and the blank line after it come first, so the body starts at 5");
        doc.Sections.Select(section => section.HeadingPath).Should().Equal("A", "A / B", "A / B / C", "A / D");

        var fixture = Md(_schedulerFixture);
        fixture.Sections.Select(section => section.CharStart).Should().BeInAscendingOrder();
    }
}
