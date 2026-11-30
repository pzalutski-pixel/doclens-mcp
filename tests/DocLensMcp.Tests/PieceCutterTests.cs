using FluentAssertions;

namespace DocLensMcp.Tests;

/// <summary>
/// The one cut every document goes through: a section at a time, so no piece crosses a heading;
/// consecutive paragraphs joined while they fit; a paragraph too large cut at its sentences; a
/// sentence too large cut at the limit, at whitespace where there is any; a code block kept whole
/// unless it alone is too large, and then cut at its lines. Sizes are tokens, by whatever counts
/// them; the approximate counter's four characters a token make the limits here easy to read.
/// </summary>
public sealed class PieceCutterTests
{
    private static List<Piece> Cut(string markdown, int maxTokens, ITokenCounter? counter = null) =>
        new PieceCutter(new PieceSizing(counter ?? new ApproximateTokenCounter(), maxTokens, null, "", "test"))
            .Cut(new MarkdownFormat().Parse(markdown), "", CancellationToken.None);

    private static string[] Texts(IEnumerable<Piece> pieces) => pieces.Select(p => p.Text).ToArray();

    /// <summary>A section's pieces, each after the whitespace that separated it from the one before, read back as the section.</summary>
    private static string Joined(IEnumerable<Piece> pieces) => string.Concat(pieces.Select(p => p.Place.Joint + p.Text));

    [Fact]
    public void TheApproximateCounter_IsFourCharactersAToken_RoundedUp()
    {
        var counter = new ApproximateTokenCounter();
        counter.Count("").Should().Be(0);
        counter.Count("abcd").Should().Be(1);
        counter.Count("abcde").Should().Be(2);
        counter.Count(new string('x', 1600)).Should().Be(PieceCutter.DefaultMaxTokens, "a full piece is about 1,600 characters of prose");
    }

    [Fact]
    public void Headings_EachSectionIsCutOnItsOwn_SoNoPieceCrossesAHeading()
    {
        var pieces = Cut("# A\n\nOne.\n\n## B\n\nTwo.\n\n## C\n", PieceCutter.DefaultMaxTokens);

        pieces.Select(p => (p.HeadingPath, p.Text, p.Place.Position, p.Place.SectionOrdinal)).Should().Equal(
            ("A", "One.", 1, 0), ("A / B", "Two.", 1, 1), ("A / C", "", 1, 2));
        pieces.Select(p => p.Place.Ordinal).Should().Equal(0, 1, 2);
        pieces.Should().OnlyContain(p => p.Place.Joint.Length == 0, "each is its section's first");
    }

    [Fact]
    public void NoHeadings_TheWholeText_IsJoinedParagraphsUpToTheLimit()
    {
        var (p1, p2, p3) = (new string('a', 16), new string('b', 16), new string('c', 16));

        // p1 and p2 with their blank line are 34 characters, 9 tokens; adding p3 makes 52, 13 tokens.
        var pieces = Cut($"{p1}\n\n{p2}\n\n{p3}\n", maxTokens: 10);

        Texts(pieces).Should().Equal($"{p1}\n\n{p2}", p3);
        pieces.Select(p => (p.HeadingPath, p.Place.Position, p.Place.Joint)).Should().Equal(("", 1, ""), ("", 2, "\n\n"));
    }

    [Fact]
    public void ALongParagraph_IsCutAtItsSentenceEnds_AndJoinedAgainWhileTheyFit()
    {
        const string paragraph = "One two three. Four five six! Seven eight nine? Ten.";

        var pieces = Cut(paragraph, maxTokens: 5);

        Texts(pieces).Should().Equal("One two three.", "Four five six!", "Seven eight nine?", "Ten.");
        pieces.Skip(1).Should().OnlyContain(p => p.Place.Joint == " ", "the space between two sentences lies between their pieces");
        Joined(pieces).Should().Be(paragraph);
    }

    [Fact]
    public void ANumberOpeningALine_IsNoSentenceEnd()
    {
        var pieces = Cut("1. First item here\n2. Second item here", maxTokens: 5);

        Texts(pieces).Should().Equal(new[] { "1. First item here", "2. Second item here" },
            "an ordered list's numbers are not sentences, so the cut falls at the whitespace before the limit");
        pieces[1].Place.Joint.Should().Be("\n");
    }

    [Fact]
    public void ALongSentence_IsCutAtTheLimit_OnWhitespace()
    {
        const string sentence = "alpha beta gamma delta epsilon";

        var pieces = Cut(sentence, maxTokens: 4);

        Texts(pieces).Should().Equal(new[] { "alpha beta gamma", "delta epsilon" }, "16 characters are 4 tokens, and the 17th is a space");
        pieces[1].Place.Joint.Should().Be(" ");
    }

    [Fact]
    public void AWordLongerThanThePiece_IsCutAtTheLimitItself()
    {
        var pieces = Cut(new string('x', 50), maxTokens: 4);

        pieces.Select(p => p.Text.Length).Should().Equal(16, 16, 16, 2);
        pieces.Should().OnlyContain(p => p.Place.Joint.Length == 0);
    }

    [Fact]
    public void ACodeBlockThatFits_IsNeverCut_EvenAtABlankLineInsideIt()
    {
        const string fence = "```cs\nint a = 1;\n\nint b = 2;\n```";

        var pieces = Cut($"# Code\n\nIntro sentence here.\n\n{fence}\n\nOutro sentence here.\n", maxTokens: 10);

        Texts(pieces).Should().Equal("Intro sentence here.", fence, "Outro sentence here.");
    }

    [Fact]
    public void ACodeBlockTooLargeForAPiece_IsCutAtItsLineBreaks_KeepingIndentation()
    {
        var lines = Enumerable.Range(1, 6).Select(n => $"    line {n} of code").ToList();
        var fence = "```\n" + string.Join("\n", lines) + "\n```";

        var pieces = Cut($"# Code\n\n{fence}\n", maxTokens: 10);

        pieces.Should().HaveCountGreaterThan(1);
        pieces.Skip(1).Should().OnlyContain(p => p.Place.Joint == "\n", "a code block is cut at its line breaks and nowhere else");
        pieces.Skip(1).Should().OnlyContain(p => p.Text.StartsWith("    ", StringComparison.Ordinal) || p.Text == "```");
        Joined(pieces).Should().Be(fence);
        pieces.Should().OnlyContain(p => new ApproximateTokenCounter().Count(p.Text) <= 10);
    }

    [Fact]
    public void ProseAroundACodeBlock_IsCutApartFromIt()
    {
        var pieces = Cut("Text before it:\n```\nx = 1\n```\nText after it.", maxTokens: 4);

        Texts(pieces).Should().Equal("Text before it:", "```\nx = 1\n```", "Text after it.");
    }

    [Fact]
    public void Keys_AreUniqueInADocument_EvenWhereTwoSectionsShareAHeadingPath()
    {
        var pieces = Cut("# A\n\n## Notes\n\nOne.\n\nTwo.\n\n## Notes\n\nThree.\n", maxTokens: 2);

        pieces.Select(p => (p.HeadingPath, p.Place.Position, p.Place.SectionOrdinal)).Should().Equal(
            ("A", 1, 0), ("A / Notes", 1, 1), ("A / Notes", 2, 1), ("A / Notes", 3, 2));
        pieces.Select(p => (p.HeadingPath, p.Place.Position)).Should().OnlyHaveUniqueItems();
    }

    /// <summary>
    /// The cut joins from each section's start, so an edit changes the piece it falls in and at most the
    /// pieces after it in that section; the pieces before it and every other section keep their text and key.
    /// </summary>
    [Fact]
    public void AnEdit_ChangesItsOwnPiece_AndAtMostTheFollowingOnesOfItsSection()
    {
        var paragraphs = Enumerable.Range(1, 5).Select(n => $"Paragraph {n} says a short thing.").ToList();
        string Document(IEnumerable<string> body) => "# Long\n\n" + string.Join("\n\n", body) + "\n\n# Other\n\nUntouched text.\n";
        var before = Cut(Document(paragraphs), maxTokens: 18);
        // Each paragraph is 31 characters, so two and their blank line are 64, 16 tokens, and three do not fit.
        Texts(before).Should().Equal(
            paragraphs[0] + "\n\n" + paragraphs[1], paragraphs[2] + "\n\n" + paragraphs[3], paragraphs[4], "Untouched text.");

        var edited = paragraphs.ToList();
        edited[3] = "Paragraph 4 says a short thing, and now a longer one.";
        var after = Cut(Document(edited), maxTokens: 18);

        after[0].Should().Be(before[0], "the piece before the edit is untouched");
        after[^1].Text.Should().Be(before[^1].Text, "another section is untouched");
        (after[^1].HeadingPath, after[^1].Place.Position).Should().Be((before[^1].HeadingPath, before[^1].Place.Position));
        after[1].Text.Should().NotBe(before[1].Text, "the edited paragraph's piece changed");

        edited[0] = "Paragraph 1 now says rather more than it did before.";
        var shifted = Cut(Document(edited), maxTokens: 18);
        shifted[^1].Text.Should().Be("Untouched text.", "however far the change runs on, it stops at its section's end");
    }

    /// <summary>A piece is sized by whatever counts the tokens: here one token a word, so three words a piece.</summary>
    [Fact]
    public void Pieces_AreSizedByTheTokenCounterGiven()
    {
        var pieces = Cut("a b c d e f g", maxTokens: 3, new WordCounter());

        Texts(pieces).Should().Equal("a b c", "d e f", "g");
    }

    [Fact]
    public void EverySection_IsItsPiecesJoined()
    {
        var document = new MarkdownFormat().Parse(File.ReadAllText(Path.Combine(TestCorpus.FixturesDir, "scheduler", "corpus", "docs", "history.md")));
        var pieces = new PieceCutter(new PieceSizing(new ApproximateTokenCounter(), 8, null, "", "test")).Cut(document, "", CancellationToken.None);

        pieces.GroupBy(p => p.Place.SectionOrdinal).Select(g => Joined(g)).Should().Equal(document.Sections.Select(s => s.Text));
        pieces.Select(p => document.NormalizedText.Substring(p.Place.CharStart, p.Place.CharEnd - p.Place.CharStart))
            .Should().Equal(pieces.Select(p => p.Text), "a piece's offsets slice its text out of the document");
    }

    private sealed class WordCounter : ITokenCounter
    {
        public int Count(ReadOnlySpan<char> text) => text.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
    }
}
