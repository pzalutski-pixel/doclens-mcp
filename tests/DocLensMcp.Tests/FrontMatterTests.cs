using FluentAssertions;
using Newtonsoft.Json.Linq;

namespace DocLensMcp.Tests;

// Front matter is metadata and text. A Markdown document that opens with a YAML block (opened by ---
// and closed by --- or ...) or a TOML block (+++ … +++) takes its title from it, its status and date,
// and its other keys that hold a scalar or a list as its metadata; and the block, as it is written, is a
// block of its own at the start of the document's text. An unreadable block is a format warning, and the
// text is still read.
public sealed class FrontMatterTests
{
    private static StructuredDocument Read(string text) => new MarkdownFormat().Parse(text);

    private const string Leave = "---\ntitle: Leave policy\nstatus: approved\nowner: hr\n---\n\nStaff get 25 days.\n\n## Carry-over\n\nFive days carry over.\n";

    /// <summary>
    /// The block does not become a section headed
    /// "title: Leave policy status: approved" — a setext reading of the
    /// closing --- — but starts the text before the first heading, and the document keeps its status.
    /// </summary>
    [Fact]
    public void AYamlBlock_IsTheTitleTheStatusAndTheMetadata_AndStartsTheText()
    {
        var document = Read(Leave);

        document.Title.Should().Be("Leave policy");
        document.Status.Should().Be("approved");
        document.Metadata.Should().Equal(new Dictionary<string, string> { ["owner"] = "hr" });
        document.Sections.Should().Equal(
            new Section("", "---\ntitle: Leave policy\nstatus: approved\nowner: hr\n---\n\nStaff get 25 days.", 0, 74),
            new Section("Carry-over", "Five days carry over.", 91, 112) { HeadingStart = 76, Heading = "## Carry-over" });
        document.TextsOf(BlockKind.FrontMatter).Should().Equal("---\ntitle: Leave policy\nstatus: approved\nowner: hr\n---");
        document.AfterFrontMatter().Should().StartWith("Staff get 25 days.");
        document.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void AYamlBlock_MayCloseWithThreeDots_AndItsQuotesAndCommentsAreNotItsValues()
    {
        var document = Read("---\n# the page's own data\ntitle: \"Leave: the policy\"\nstatus: 'draft'\ntags:\n  - hr\n  - people\n...\n# Leave\n\nBody.\n");

        document.Title.Should().Be("Leave: the policy", "the front matter's title is the document's, over the first heading");
        document.Status.Should().Be("draft");
        document.Metadata.Should().Equal(new Dictionary<string, string> { ["tags"] = "hr, people" }, "a list keeps its values and a comment is not a key");
        document.Sections.Select(s => s.HeadingPath).Should().Equal("", "Leave");
        document.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void ATomlBlock_IsReadTheSameWay_UpToItsFirstTable()
    {
        var document = Read("+++\ntitle = \"Leave policy\"\nstatus = 'approved'\nversion = 3\n[extra]\nowner = \"hr\"\n+++\n\nBody.\n");

        document.Title.Should().Be("Leave policy");
        document.Status.Should().Be("approved");
        document.Metadata.Should().Equal(new Dictionary<string, string> { ["version"] = "3" }, "what a table holds is not the page's own");
        document.AfterFrontMatter().Should().Be("Body.");
    }

    [Fact]
    public void ABlockNeverClosed_IsAWarning_AndTheWholeTextIsRead()
    {
        var document = Read("---\ntitle: Leave policy\n\n# Leave\n\nBody.\n");

        document.Warnings.Should().Equal("front matter opened on line 1 is never closed; the document is read as text from its first line");
        document.Title.Should().Be("Leave");
        document.Status.Should().BeNull();
        document.Sections.Select(s => s.Text).Should().Equal("---\ntitle: Leave policy", "Body.");
    }

    /// <summary>
    /// A block is a mapping or it is content: a top-level line that is no key and value, no key's
    /// structure, no comment and not blank means the block is no front matter, so all of it is read
    /// as the document's text. A block that began with a key and a value says where its parser refused it.
    /// </summary>
    [Fact]
    public void ALineThatIsNoKeyAndValue_MakesTheBlockContent()
    {
        var document = Read("---\ntitle: Leave policy\njust some words\nstatus: approved\n---\nBody.\n");

        document.Warnings.Should().Equal("front matter on lines 1 to 5 is no YAML its parser reads, from line 3; it is read as text");
        document.Status.Should().BeNull();
        document.Metadata.Should().BeEmpty();
        string.Join("\n", document.Sections.Select(s => s.HeadingPath + "\n" + s.Text)).Should().Contain("just some words")
            .And.Contain("Body.");
    }

    [Fact]
    public void AValueLongerThanAnAnswerMayQuote_IsCut()
    {
        var document = Read($"---\nstatus: {new string('s', 500)}\nnote: {new string('n', 500)}\n---\nBody.\n");

        document.Status.Should().Be(new string('s', 200) + "…");
        document.Metadata["note"].Should().Be(new string('n', 200) + "…");
    }

    [Fact]
    public void ABlockOfManyFields_IsBounded()
    {
        var lines = Enumerable.Range(1, 60).Select(i => $"key{i}: {i}");
        var document = Read("---\n" + string.Join("\n", lines) + "\n---\nBody.\n");

        document.Metadata.Should().HaveCount(50);
        document.Warnings.Should().Equal("front matter holds more than 50 fields; the first 50 are kept");
    }

    // ---- front matter is a mapping or it is content ----------------------

    /// <summary>
    /// A document that opens with a thematic break, a prose line that reads as a key and a value, and
    /// a fenced code block, then another break, is not front matter that swallows the block: a fence is
    /// no line a mapping holds, so the block is content and is kept. Its first line reads as a key
    /// and a value, as front matter begins, so the refused line is a warning: doclens cannot tell this
    /// page from front matter broken by a value.
    /// </summary>
    [Fact]
    public void ABreakAProseLineAndACodeBlock_AreContent_AndTheBlockIsKept()
    {
        const string Text = "---\nNote: the block below is binding.\n```json\n{ \"id\": \"n13\", \"text\": \"Kept.\" }\n```\n---\n\nMore words.";
        var document = Read(Text + "\n");

        document.Code().Should().ContainSingle().Which.Should().Contain("n13");
        document.Metadata.Should().BeEmpty();
        document.Title.Should().BeNull();
        document.Warnings.Should().Equal("front matter on lines 1 to 6 is no YAML its parser reads, from line 3; it is read as text");
    }

    /// <summary>What a mapping holds at its top level is front matter, whatever structure its keys carry: indented lines, a list, a block scalar, comments.</summary>
    [Theory]
    [InlineData("---\ntitle: Leave\ntags:\n  - hr\n  - people\nsummary: |\n  Two lines\n  of text.\n---\nBody.\n")]
    [InlineData("---\ntitle: Leave\ntags:\n- hr\n- people\n# a comment\n\nowner: hr\n---\nBody.\n")]
    [InlineData("---\ntitle: Leave\nnested:\n  inner: value\n  deeper:\n    - x\n...\nBody.\n")]
    [InlineData("\uFEFF---\r\ntitle: Leave\r\ntags:\r\n  - hr\r\n---\r\nBody.\r\n")]
    [InlineData("+++\ntitle = \"Leave\"\ntags = [\n  \"hr\",\n  \"people\",\n]\n# a comment\n[extra]\nowner = \"hr\"\n+++\nBody.\n")]
    [InlineData("+++\ntitle = \"Leave\"\nabout = \"\"\"\nTwo lines\nof text.\n\"\"\"\n+++\nBody.\n")]
    public void AMappingWithStructure_IsFrontMatter(string text)
    {
        var document = Read(text);

        document.Title.Should().Be("Leave");
        document.AfterFrontMatter().Should().Be("Body.");
        document.Warnings.Should().BeEmpty();
    }

    /// <summary>
    /// Any other top-level line, such as prose, a fence, or a line or list indented under no key, makes
    /// the block content. A block that began with a key and a value names the line its parser refused,
    /// and one that began with a list says nothing.
    /// </summary>
    [Theory]
    [InlineData("---\ntitle: Leave\n```\ncode\n```\n---\nBody.\n", "front matter on lines 1 to 6 is no YAML its parser reads, from line 3")]
    [InlineData("---\n  indented: under nothing\ntitle: Leave\n---\nBody.\n", "front matter on lines 1 to 4 is no YAML its parser reads, from line 3")]
    [InlineData("---\n- a list under no key\ntitle: Leave\n---\nBody.\n", null)]
    [InlineData("---\ntitle: Leave\nA sentence with no colon.\n---\nBody.\n", "front matter on lines 1 to 4 is no YAML its parser reads, from line 3")]
    [InlineData("+++\ntitle = \"Leave\"\nA sentence.\n+++\nBody.\n", "front matter on lines 1 to 4 is no TOML its parser reads, from line 3")]
    [InlineData("---\ntitle: Leave\nat:10:30\n---\nBody.\n", "front matter on lines 1 to 4 is no YAML its parser reads, from line 3")]
    [InlineData("---\ntitle: Leave\n{ \"owner\": \"platform-team\" }\n---\nBody.\n", "front matter on lines 1 to 4 is no YAML its parser reads, from line 3")]
    public void AnyOtherTopLevelLine_MakesTheBlockContent(string text, string? refused)
    {
        var document = Read(text);

        document.Metadata.Should().BeEmpty();
        document.Status.Should().BeNull();
        document.Title.Should().NotBe("Leave", "the block is no front matter, so its title is not the document's");
        document.Warnings.Should().Equal(refused == null ? Array.Empty<string>() : new[] { refused + "; it is read as text" });
    }

    /// <summary>A document with no front matter is read as ordinary Markdown: a --- after its first line is a thematic break.</summary>
    [Fact]
    public void ADocumentWithoutFrontMatter_IsReadAsOrdinaryMarkdown()
    {
        var document = Read("# Leave\n\n---\n\nBody.\n");

        document.Title.Should().Be("Leave");
        document.Status.Should().BeNull();
        document.Metadata.Should().BeEmpty();
        document.Sections.Should().Equal(new Section("Leave", "---\n\nBody.", 9, 19) { HeadingStart = 0, Heading = "# Leave" });
    }

    // ---- front matter only where it is front matter ---------------------

    /// <summary>
    /// A document that opens with a thematic break keeps everything up to its next ---, the prose and a
    /// fenced code block, rather than losing it as unreadable front matter: a block with no key and
    /// value in it is content.
    /// </summary>
    [Fact]
    public void ADocumentOpeningWithAThematicBreak_KeepsEverything()
    {
        const string Text = "---\n\nSome words.\n\n```json\n{ \"id\": \"n12\", \"text\": \"Kept.\" }\n```\n\n---\n\nMore words.";
        var document = Read(Text + "\n");

        document.Code().Should().ContainSingle().Which.Should().Contain("n12");
        document.Sections.Select(s => s.Text).Should().Equal(Text);
        document.Title.Should().BeNull();
        document.Status.Should().BeNull();
        document.Warnings.Should().BeEmpty("a thematic break is not a front matter left open");
    }

    /// <summary>The raw first line of the file must be the delimiter: normalizing away a blank first line makes nothing front matter.</summary>
    [Fact]
    public void ABlankFirstLine_ThenABlock_IsNoFrontMatter()
    {
        var document = Read("\n---\nstatus: approved\n---\n\nBody.\n");

        document.Status.Should().BeNull();
        document.Metadata.Should().BeEmpty();
        document.Sections.Select(s => s.HeadingPath).Should().Equal(new[] { "", "status: approved" },
            "the first --- is a thematic break, and the one under a paragraph is its setext underline");
    }

    /// <summary>An opening --- whose next line is no key and value, never closed, is a thematic break, and says nothing.</summary>
    [Fact]
    public void AnOpeningBreakNeverClosed_IsContent_AndNoWarning()
    {
        var document = Read("---\n\nSome words.\n");

        document.Warnings.Should().BeEmpty();
        document.Sections.Select(s => s.Text).Should().Equal("---\n\nSome words.");
    }

    // ---- through get --------------------------------------------------------------

    [Fact]
    public async Task Get_AnswersTheFrontMattersTitleStatusAndMetadata_AndItsText()
    {
        using var corpus = TestCorpus.CopyExample("handbook");
        corpus.WriteSource("policies/leave.md", Leave);
        using var tools = new TestTools(corpus.Config, () => TestCorpus.FixedNow);
        TestCorpus.Data(await tools.LoadCorpusAsync(corpus.Root, null, CancellationToken.None));

        var leave = TestCorpus.Data(await tools.GetAsync("policies/leave.md", null, CancellationToken.None));

        leave["title"]!.Value<string>().Should().Be("Leave policy");
        leave["status"]!.Value<string>().Should().Be("approved");
        leave["metadata"]!.ToString(Newtonsoft.Json.Formatting.None).Should().Be("{\"owner\":\"hr\"}");
        leave["sections"]!.Select(u => u["heading"]!.Value<string>()).Should().Equal("", "Carry-over");
        leave["text"]!.Value<string>().Should().StartWith("---\ntitle: Leave policy\nstatus: approved\nowner: hr\n---\n\nStaff get 25 days.");

        corpus.WriteSource("policies/leave.md", Leave.Replace("status: approved", "status: retired", StringComparison.Ordinal));
        TestCorpus.Data(await tools.GetAsync("policies/leave.md", null, CancellationToken.None))["status"]!.Value<string>()
            .Should().Be("retired", "a status the front matter changes is read on the next call");
    }

    /// <summary>
    /// A YAML key is what YAML says it is: a plain key may hold spaces and a quoted key anything.
    /// Refusing `Last updated` would make the whole block content and cost the document its title and status.
    /// </summary>
    [Theory]
    [InlineData("---\ntitle: Leave\nstatus: approved\nLast updated: 2026-01-01\n---\nBody.\n", "Last updated", "2026-01-01")]
    [InlineData("---\ntitle: Leave\nstatus: approved\n\"Reviewed by / on\": \"ops, 2026-01-02\"\n---\nBody.\n", "Reviewed by / on", "ops, 2026-01-02")]
    [InlineData("---\ntitle: Leave\nstatus: approved\n'it''s: quoted': yes\n---\nBody.\n", "it's: quoted", "yes")]
    [InlineData("+++\ntitle = \"Leave\"\nstatus = \"approved\"\n\"owner team\" = \"hr\"\n+++\nBody.\n", "owner team", "hr")]
    // A dotted key with a quoted part, and spaces around a key's dots.
    [InlineData("+++\ntitle = \"Leave\"\nstatus = \"approved\"\nsite.\"google.com\" = true\n+++\nBody.\n", "site.\"google.com\"", "true")]
    [InlineData("+++\ntitle = \"Leave\"\nstatus = \"approved\"\nfruit . color = \"red\"\n+++\nBody.\n", "fruit.color", "red")]
    [InlineData("+++\ntitle = \"Leave\"\nstatus = \"approved\"\n'a=b' . \"c d\".e = 1\n+++\nBody.\n", "\"a=b\".\"c d\".e", "1")]
    public void AKeyWithSpacesOrQuoted_IsAKey_AndTheBlockKeepsItsTitleAndStatus(string text, string key, string value)
    {
        var document = Read(text);

        document.Title.Should().Be("Leave");
        document.Status.Should().Be("approved");
        document.Metadata.Should().Equal(new Dictionary<string, string> { [key] = value });
        document.AfterFrontMatter().Should().Be("Body.");
        document.Warnings.Should().BeEmpty();
    }

    // ---- an indented line belongs to a key that opens a structure ----

    /// <summary>
    /// A fence indented under <c>Summary: see below</c> is not the key's value, which would make the
    /// block front matter and lose it. A key with a value opens no structure, so the indented lines
    /// make the block content and it is kept; since the block began with a
    /// key and a value, the refused line is a warning.
    /// </summary>
    [Fact]
    public void AFenceIndentedUnderAKeyWithAValue_IsContent_AndTheBlockIsKept()
    {
        var document = Read("---\nSummary: see below\n  ```json\n  { \"id\": \"n01\", \"text\": \"Kept.\" }\n  ```\n---\n\nMore.\n");

        document.Code().Should().ContainSingle().Which.Should().Contain("n01");
        document.Metadata.Should().BeEmpty();
        document.Title.Should().BeNull();
        document.Warnings.Should().Equal("front matter on lines 1 to 6 is no YAML its parser reads, from line 4; it is read as text");
    }

    /// <summary>
    /// An indented line is held under a key whose value is empty, a block
    /// scalar's indicator with or without its modifiers, or a flow collection
    /// its line leaves open; an indented comment is a comment; a TOML comment's
    /// brackets open nothing. A block scalar and a TOML multi-line string are
    /// the one scalar each holds, a list the scalars in it, and a map is none.
    /// </summary>
    [Theory]
    [InlineData("---\n  # note\ntitle: Leave\n---\nBody.\n")]
    [InlineData("---\ntitle: Leave\nsummary: >-\n  folded\n  text\nnotes: |2+\n    kept\n---\nBody.\n")]
    [InlineData("---\ntitle: Leave\ntags: [hr,\n  people]\nowners: { a: 1,\n  b: 2 }\n---\nBody.\n")]
    [InlineData("---\ntitle: Leave\nowner: hr\n  # a comment under a value\n---\nBody.\n")]
    [InlineData("+++\ntags = [ # see [docs\n  \"a\",\n]\ntitle = \"Leave\"\n+++\nBody.\n")]
    [InlineData("+++\ntitle = \"Leave\"\nabout = '''\nTwo lines\nof text.\n'''\n+++\nBody.\n")]
    [InlineData("+++\ntitle = \"Leave\"\nabout = \"\"\"\nTwo lines\n\"\"\"\n+++\nBody.\n")]
    public void AnIndentedLineUnderAKeyThatOpensAStructure_IsHeld_AndACommentIsAComment(string text)
    {
        var document = Read(text);

        document.Title.Should().Be("Leave");
        document.Metadata.Keys.Should().NotContain("owners", "a map is no value an answer quotes");
        document.Metadata.GetValueOrDefault("tags").Should().BeOneOf(null, "a", "hr, people");
        document.AfterFrontMatter().Should().Be("Body.");
        document.Warnings.Should().BeEmpty();
    }

    /// <summary>
    /// A line indented under a key with a value that YAML reads as no part of it, under a closed flow
    /// collection or under a quoted value and its comment, makes the block content, and since the block
    /// began with a key and a value the refused line is a warning. A plain value continued on an
    /// indented line is instead one value, as YAML reads a plain scalar (FrontMatterByItsFormatTests).
    /// </summary>
    [Theory]
    [InlineData("---\ntitle: Leave\ntags: [hr, people]\n  - more\n---\nBody.\n")]
    [InlineData("---\ntitle: Leave\nowner: \"hr\" # the team\n  inner: value\n---\nBody.\n")]
    public void AnIndentedLineUnderAKeyWithAValue_MakesTheBlockContent(string text)
    {
        var document = Read(text);

        document.Metadata.Should().BeEmpty();
        document.Title.Should().NotBe("Leave", "the block is no front matter, so its title is not the document's");
        document.Warnings.Should().Equal("front matter on lines 1 to 5 is no YAML its parser reads, from line 4; it is read as text");
    }

    /// <summary>A TOML multi-line string closed on its own line is the one scalar it holds.</summary>
    [Fact]
    public void ATomlMultiLineStringClosedOnItsLine_IsItsValue()
    {
        var document = Read("+++\ntitle = \"Leave\"\nabout = '''one line'''\n+++\nBody.\n");

        document.Metadata.Should().Equal(new Dictionary<string, string> { ["about"] = "one line" });
    }
}
